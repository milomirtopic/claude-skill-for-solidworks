// Commands.cs - the built-in commands: selftest, docs, inspect, snapshot, export, closeown, exitidle, cipreset.
// Read-only commands never change, save, close or rebuild a document.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

public static class Commands
{
    // ------------------------------------------------------------------ small argument helpers
    /// <summary>Value of "--key value" or null.</summary>
    public static string Opt(string[] a, string key)
    {
        for (int i = 0; i < a.Length - 1; i++) if (a[i] == key) return a[i + 1];
        return null;
    }
    public static bool Flag(string[] a, string key) { return Array.IndexOf(a, key) >= 0; }
    public static int OptInt(string[] a, string key, int def) { string s = Opt(a, key); return s == null ? def : int.Parse(s, Sw.IC); }

    // ================================================================== selftest
    [SwCommand("selftest", "READ-ONLY check: attach, versions, open documents, template, memory gate. Changes nothing.")]
    static int SelfTest(string[] a)
    {
        Sw.L("---- SOLIDWORKS");
        string rev = Sw.Tm("RevisionNumber", delegate { return Sw.App.RevisionNumber(); });
        Sw.L("  revision number: " + rev + "  (major 34 = 2026, 35 = 2027; see reference/versions.md)");
        string bv = null, cv = null, hf = null;
        Sw.Tv("GetBuildNumbers2", delegate { Sw.App.GetBuildNumbers2(out bv, out cv, out hf); });
        Sw.L("  build: base '" + bv + "' current '" + cv + "' hotfixes '" + hf + "'");
        object at = Sw.TryProp(Sw.App, typeof(ISldWorks), "ApplicationType");
        Sw.L("  application type: " + (at == null ? "(not in this interop)" : at + " (0 desktop, 1 3DEXPERIENCE, 2 desktop with connector)"));
        object done = Sw.TryProp(Sw.App, typeof(ISldWorks), "StartupProcessCompleted");
        Sw.L("  start-up completed: " + (done == null ? "(not in this interop)" : done.ToString()));
        Sw.L("  executable: " + Sw.Tm("GetExecutablePath", delegate { return Sw.App.GetExecutablePath(); }));
        Sw.L("  process id: " + Sw.Tm("GetProcessID", delegate { return Sw.App.GetProcessID(); }) + ", sldworks processes running: " + Process.GetProcessesByName("sldworks").Length);
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"SldWorks.Application\CurVer"))
                Sw.L("  registered ProgID: SldWorks.Application -> " + (k == null ? "(no CurVer key)" : k.GetValue("")));
        }
        catch (Exception e) { Sw.L("  registered ProgID: (" + e.Message + ")"); }
        int cid = 0; string pm = null; bool ui = false;
        Sw.Tv("GetRunningCommandInfo", delegate { Sw.App.GetRunningCommandInfo(out cid, out pm, out ui); });
        Sw.L("  running command: " + (cid > 0 || ui ? "id " + cid + " '" + pm + "' (busy - builds will be refused)" : "none"));
        Sw.L("  CommandInProgress: " + Sw.Tm("get CommandInProgress", delegate { return Sw.App.CommandInProgress; }) + " (should be False when idle; 'cipreset' fixes it)");

        Sw.L("---- this tool");
        System.Reflection.Assembly ia = typeof(SldWorks).Assembly;
        string fv = "";
        try { fv = FileVersionInfo.GetVersionInfo(ia.Location).FileVersion; } catch { }
        Sw.L("  interop assembly: " + ia.GetName().Version + " (file " + fv + ")");
        bool admin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        Sw.L("  this process elevated: " + admin + " (must match SOLIDWORKS, else attaching fails)");
        Sw.L("  64-bit process: " + System.Environment.Is64BitProcess);

        Sw.L("---- documents (open documents are the user's and are never touched)");
        int n = 0;
        foreach (ModelDoc2 d in Sw.OpenDocs()) { Sw.L("  " + Sw.DocLine(d)); n++; }
        if (n == 0) Sw.L("  none");

        Sw.L("---- default part template");
        string tpl = Sw.PartTemplate();
        Sw.L("  " + (string.IsNullOrEmpty(tpl) ? "(none set!)" : tpl) + (string.IsNullOrEmpty(tpl) ? "" : "  exists=" + File.Exists(tpl)));

        Sw.L("---- memory");
        Sw.L("  " + Sw.MemNow());
        string verdict; bool ok = Sw.MemoryGateOk(out verdict);
        Sw.L("  memory gate for builds: " + verdict);

        bool tplOk = !string.IsNullOrEmpty(tpl) && File.Exists(tpl);
        Sw.L("SELFTEST " + (tplOk && ok && cid == 0 && !ui ? "PASS" : "PASS WITH WARNINGS") + " (attached and read; nothing was changed)");
        return 0;
    }

    // ================================================================== docs
    [SwCommand("docs", "READ-ONLY list of the open documents")]
    static int Docs(string[] a)
    {
        int n = 0;
        foreach (ModelDoc2 d in Sw.OpenDocs()) { Sw.L((++n) + ". " + Sw.DocLine(d) + (Sw.IsOwn(d) ? "  [file in work folder]" : "")); }
        ModelDoc2 act = (ModelDoc2)Sw.Tm("ActiveDoc", delegate { return Sw.App.ActiveDoc; });
        Sw.L(n + " document(s) open; active: " + (act == null ? "none" : "'" + act.GetTitle() + "'"));
        return 0;
    }

    // ================================================================== inspect
    [SwCommand("inspect", "READ-ONLY: feature tree, errors, bodies, box, volume. [--doc title] [--json file]")]
    static int InspectCmd(string[] a)
    {
        ModelDoc2 d = Sw.FindDoc(Opt(a, "--doc"));
        Dictionary<string, object> r = Inspect(d);
        string js = Opt(a, "--json");
        if (js != null) WriteJson(js, r);
        return 0;
    }

    public static void WriteJson(string path, object data)
    {
        string p = Path.IsPathRooted(path) ? path : Path.Combine(Sw.WorkDir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(p)));
        JavaScriptSerializer js = new JavaScriptSerializer(); js.MaxJsonLength = int.MaxValue; js.RecursionLimit = 100;
        File.WriteAllText(p, js.Serialize(data));
        Sw.L("json -> " + Path.GetFullPath(p));
    }

    static double R4(double v) { return Math.Round(v, 4); }

    /// <summary>Read-only report of a document. Uses only queries: no rebuild, no AccessSelections, no selection.</summary>
    public static Dictionary<string, object> Inspect(ModelDoc2 d)
    {
        Dictionary<string, object> r = new Dictionary<string, object>();
        r["title"] = d.GetTitle(); r["path"] = d.GetPathName(); r["type"] = Sw.DocTypeName(d.GetType());
        r["unsaved_changes"] = d.GetSaveFlag();
        Sw.L("---- document " + Sw.DocLine(d));

        // feature tree (top level, plus sub-features such as absorbed sketches)
        List<object> feats = new List<object>();
        Sw.Tv("walk feature tree", delegate
        {
            Feature f = (Feature)d.FirstFeature(); int i = 0;
            while (f != null)
            {
                bool warn; int ec = f.GetErrorCode2(out warn);
                Dictionary<string, object> e = new Dictionary<string, object>();
                e["i"] = i; e["name"] = f.Name; e["type"] = f.GetTypeName2(); e["suppressed"] = f.IsSuppressed();
                e["error"] = ec; e["warning"] = warn;
                List<string> subs = new List<string>();
                Feature s = (Feature)f.GetFirstSubFeature();
                while (s != null) { subs.Add(s.Name + ":" + s.GetTypeName2()); s = (Feature)s.GetNextSubFeature(); }
                if (subs.Count > 0) e["subs"] = subs;
                feats.Add(e);
                Sw.Lf("  {0,3} {1,-32} {2,-20}{3}{4}{5}", i, f.Name, f.GetTypeName2(), e["suppressed"].Equals(true) ? " SUPPRESSED" : "",
                    ec != 0 ? " ERROR " + ec + (warn ? " (warning)" : "") : "", subs.Count > 0 ? "  <- " + string.Join(", ", subs.ToArray()) : "");
                f = (Feature)f.GetNextFeature(); i++;
            }
        });
        r["features"] = feats;
        List<string> ww = Cad.WhatsWrong(d);
        r["whats_wrong"] = ww;
        Sw.L("  what's wrong: " + (ww.Count == 0 ? "nothing" : string.Join("; ", ww.ToArray())));

        if (d.GetType() != (int)swDocumentTypes_e.swDocPART) { Sw.L("  (bodies are reported for parts only)"); return r; }

        List<object> bl = new List<object>();
        double[] box = null; double vol = 0, area = 0;
        foreach (int ty in new int[] { 0, 1 })
            foreach (Body2 b in Cad.Bodies(d, ty))
            {
                Body2 bb = b;
                Sw.Tv("body info " + b.Name, delegate
                {
                    Dictionary<string, object> e = new Dictionary<string, object>();
                    e["name"] = bb.Name; e["kind"] = ty == 0 ? "solid" : "sheet";
                    e["faces"] = bb.GetFaceCount(); e["edges"] = bb.GetEdgeCount();
                    double[] tb = Cad.TightBoxMm(bb);
                    e["box_mm"] = new double[] { R4(tb[0]), R4(tb[1]), R4(tb[2]), R4(tb[3]), R4(tb[4]), R4(tb[5]) };
                    if (box == null) box = (double[])tb.Clone();
                    else for (int k = 0; k < 3; k++) { box[k] = Math.Min(box[k], tb[k]); box[k + 3] = Math.Max(box[k + 3], tb[k + 3]); }
                    double[] mp = (double[])bb.GetMassProperties(1.0);
                    if (ty == 0)
                    {
                        e["volume_mm3"] = R4(mp[3] * 1e9); e["area_mm2"] = R4(mp[4] * 1e6);
                        e["centre_mm"] = new double[] { R4(mp[0] * 1000), R4(mp[1] * 1000), R4(mp[2] * 1000) };
                        vol += mp[3] * 1e9; area += mp[4] * 1e6;
                    }
                    else
                    {
                        double sa = 0; foreach (object o in (object[])bb.GetFaces()) sa += ((Face2)o).GetArea();
                        e["area_mm2"] = R4(sa * 1e6);
                    }
                    FaultEntity fe = bb.Check3; e["check_faults"] = fe == null ? 0 : fe.Count;
                    bl.Add(e);
                    Sw.Lf("  {0} body '{1}': faces {2}, edges {3}, {4}, box [{5:F3} {6:F3} {7:F3}]..[{8:F3} {9:F3} {10:F3}] mm, check faults {11}",
                        e["kind"], bb.Name, e["faces"], e["edges"],
                        ty == 0 ? string.Format(Sw.IC, "volume {0:F4} mm3, area {1:F4} mm2", mp[3] * 1e9, mp[4] * 1e6) : "area " + e["area_mm2"] + " mm2",
                        tb[0], tb[1], tb[2], tb[3], tb[4], tb[5], e["check_faults"]);
                });
            }
        r["bodies"] = bl;
        r["solid_volume_mm3"] = R4(vol); r["solid_area_mm2"] = R4(area);
        if (box != null)
        {
            r["box_mm"] = new double[] { R4(box[0]), R4(box[1]), R4(box[2]), R4(box[3]), R4(box[4]), R4(box[5]) };
            Sw.Lf("  part box {0:F3} x {1:F3} x {2:F3} mm, solid volume {3:F4} mm3", box[3] - box[0], box[4] - box[1], box[5] - box[2], vol);
        }
        else Sw.L("  no bodies");
        return r;
    }

    // ================================================================== snapshot
    static int ViewId(string v)
    {
        switch ((v ?? "").ToLowerInvariant())
        {
            case "current": return -1;
            case "front": return (int)swStandardViews_e.swFrontView;
            case "back": return (int)swStandardViews_e.swBackView;
            case "left": return (int)swStandardViews_e.swLeftView;
            case "right": return (int)swStandardViews_e.swRightView;
            case "top": return (int)swStandardViews_e.swTopView;
            case "bottom": return (int)swStandardViews_e.swBottomView;
            case "trimetric": return (int)swStandardViews_e.swTrimetricView;
            case "dimetric": return (int)swStandardViews_e.swDimetricView;
            case "iso": case "isometric": return (int)swStandardViews_e.swIsometricView;
            default: throw new SwFail("unknown view '" + v + "' (iso, front, back, left, right, top, bottom, trimetric, dimetric, current)");
        }
    }

    [SwCommand("snapshot", "PNG of a document's view. [--doc title] [--view iso|front|...|current] [--out file.png] [--width N --height N]", Tag = "view")]
    static int SnapshotCmd(string[] a)
    {
        ModelDoc2 d = Sw.FindDoc(Opt(a, "--doc"));
        bool own = Sw.IsOwn(d);
        string view = Opt(a, "--view");
        if (!own)
        {
            // A user document: only the active one (no switching of the user's window), and by default its view stays as it is.
            ModelDoc2 act = (ModelDoc2)Sw.Tm("ActiveDoc", delegate { return Sw.App.ActiveDoc; });
            if (act == null || act.GetTitle() != d.GetTitle())
                throw new SwFail("'" + d.GetTitle() + "' is a user document and not the active one; ask the user to bring it to the front");
            if (view == null) view = "current";
            if (view != "current") Sw.L("  note: --view changes the view orientation of the user's document (not its geometry)");
        }
        string png = Snapshot(d, view ?? "iso", Opt(a, "--out"), OptInt(a, "--width", 1600), OptInt(a, "--height", 1200), own);
        Sw.L("snapshot: " + png);
        return 0;
    }

    /// <summary>Render the document's view to a PNG. Does not modify or save the document.
    /// Only call with own=true for documents of this tool (they may be activated).</summary>
    public static string Snapshot(ModelDoc2 d, string view, string outPng, int width, int height, bool own)
    {
        int vid = ViewId(view);
        string title = d.GetTitle();
        string png = Sw.SavePath(outPng ?? Path.Combine(Sw.WorkDir, "snapshots",
            System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(title), "[^A-Za-z0-9_-]", "_") + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png"));
        if (!png.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) png += ".png";
        bool dirty0 = d.GetSaveFlag();
        if (own) Sw.Activate(d);
        if (vid >= 0)
        {
            Sw.Tv("ShowNamedView2('', " + vid + ")", delegate { d.ShowNamedView2("", vid); });   // by id: independent of the UI language
            Sw.Tv("ViewZoomtofit2", delegate { d.ViewZoomtofit2(); });
        }
        Sw.Tv("GraphicsRedraw2", delegate { d.GraphicsRedraw2(); });
        string bmp = Path.ChangeExtension(png, ".bmp");
        bool ok = Sw.Tm("SaveBMP(" + Path.GetFileName(bmp) + ", " + width + "x" + height + ")", delegate { return d.SaveBMP(bmp, width, height); });
        if (!ok || !File.Exists(bmp)) throw new SwFail("SaveBMP did not write " + bmp + " (is the document window visible / not minimized?)");
        using (Bitmap b = new Bitmap(bmp)) b.Save(png, ImageFormat.Png);
        File.Delete(bmp);
        if (d.GetSaveFlag() != dirty0) Sw.L("  WARNING: the document's unsaved-changes flag changed during the snapshot");
        return png;
    }

    // ================================================================== export
    [SwCommand("export", "copy to STEP/STL/X_T/SLDPRT. --doc title | --file path.sldprt  --format step[,stl,x_t,igs,sldprt] [--name base] [--out dir] [--foreign-ok]", Modifies = true)]
    static int ExportCmd(string[] a)
    {
        string fmt = Opt(a, "--format") ?? "step";
        string file = Opt(a, "--file"), title = Opt(a, "--doc");
        ModelDoc2 d;
        bool opened = false;
        if (file != null)
        {
            d = Sw.OpenFile(file, true);   // read-only; refuses a file the user has open
            opened = true;
        }
        else
        {
            d = Sw.FindDoc(title);
            if (!Sw.IsOwn(d) && !Flag(a, "--foreign-ok"))
                throw new SwFail("'" + d.GetTitle() + "' is a user document. Use --file <path> (opens a read-only copy) or, with the user's " +
                    "consent, --foreign-ok (activates it and clears its selection; the document itself is not saved or changed).");
        }
        int fails = 0;
        try
        {
            string bn = Opt(a, "--name") ?? Path.GetFileNameWithoutExtension(d.GetTitle());
            string dir = Sw.OutDir ?? Path.Combine(Sw.WorkDir, "export");
            foreach (string f in fmt.Split(','))
            {
                string ext = f.Trim().ToLowerInvariant().TrimStart('.');
                if (ext == "stp") ext = "step";
                if (ext != "step" && ext != "stl" && ext != "x_t" && ext != "sldprt" && ext != "igs")
                    throw new SwFail("unsupported format '" + f + "' (step, stl, x_t, igs, sldprt)");
                if (!ExportOne(d, Path.Combine(dir, bn + "." + ext))) fails++;
            }
        }
        finally { if (opened) Sw.CloseOwn(d); }
        return fails == 0 ? 0 : 1;
    }

    /// <summary>Save a copy in the format given by the extension. Activates the document and clears the selection first:
    /// with something selected, neutral formats contain only the selection.</summary>
    public static bool ExportOne(ModelDoc2 d, string path)
    {
        Sw.Activate(d);
        Sw.Clear(d);
        bool ok = Sw.SaveCopy(d, path);
        if (!ok) Sw.L("  export FAILED: " + path);
        return ok;
    }

    // ================================================================== housekeeping
    [SwCommand("closeown", "close WITHOUT saving every document whose file lies in the work folder", NeedsIdle = true)]
    static int CloseOwnCmd(string[] a)
    {
        int n = 0;
        foreach (ModelDoc2 d in Sw.OpenDocs())
        {
            if (Sw.IsInside(d.GetPathName(), Sw.WorkDir)) { Sw.CloseOwn(d); n++; }
            else Sw.L("  left open (not in the work folder): '" + d.GetTitle() + "'");
        }
        Sw.L("closed " + n + "; documents open now: " + Sw.Tm("GetDocumentCount", delegate { return Sw.App.GetDocumentCount(); }));
        return 0;
    }

    [SwCommand("exitidle", "end SOLIDWORKS gracefully (frees its memory) - only if NO document is open", NeedsIdle = true)]
    static int ExitIdle(string[] a)
    {
        int nd = Sw.Tm("GetDocumentCount", delegate { return Sw.App.GetDocumentCount(); });
        if (nd != 0) { Sw.L(nd + " document(s) open - NOT exiting. The user decides about their documents."); return 3; }
        Sw.Tv("ExitApp", delegate { Sw.App.ExitApp(); });
        Sw.L("SOLIDWORKS asked to exit. Start it again by hand (or run.ps1 -Start); a login may be requested.");
        return 0;
    }

    [SwCommand("cipreset", "set CommandInProgress back to false (after a watchdog exit left it on)", Tag = "session")]
    static int CipReset(string[] a)
    {
        Sw.L("CommandInProgress was " + Sw.Tm("get CommandInProgress", delegate { return Sw.App.CommandInProgress; }));
        Sw.Tv("set CommandInProgress=false", delegate { Sw.App.CommandInProgress = false; });
        return 0;
    }
}
