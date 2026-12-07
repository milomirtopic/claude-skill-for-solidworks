// Common.cs - connection, logging, timed calls, watchdog, memory gate, document protection, saving.
//
// Everything that talks to SOLIDWORKS should go through Sw.Tm / Sw.Tv. They write a breadcrumb line to the
// log BEFORE the call (so a crash of SOLIDWORKS always leaves the last call on disk), time the call, log the
// result and turn the process "dead" after the first COMException (no further calls are made after that).
//
// C# 5 (the in-box .NET Framework 4 compiler): no string interpolation, no ?. operator, no nameof.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

/// <summary>A planned failure of a step (wrong result, missing feature). Not a crash.</summary>
public class SwFail : Exception
{
    public SwFail(string msg) : base(msg) { }
}

public static class Sw
{
    public static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------ settings (set by Main from options)
    public static SldWorks App;
    /// <summary>All files of the tool go here: logs, snapshots, exports, saved parts.</summary>
    public static string WorkDir;
    /// <summary>Optional second folder where saving is allowed (option --out).</summary>
    public static string OutDir;
    /// <summary>Seconds a single API call may take before the watchdog ends the process (modal dialog?).</summary>
    public static int WatchdogSec = 300;
    /// <summary>Memory gate: minimum free system commit (GB) before and during a build.</summary>
    public static double MinFreeCommitGB = 12.0;
    /// <summary>Optional upper limit for the private bytes of sldworks.exe (GB); 0 = no limit.</summary>
    public static double MaxSwPrivateGB = 0.0;
    /// <summary>True while a modifying command runs: the watchdog then also enforces the memory limits.</summary>
    public static bool GuardMemory = false;
    /// <summary>Set after the first COMException. No SOLIDWORKS call is made after that in this process.</summary>
    public static bool Dead = false;

    public static string LogPath;
    static StreamWriter logW;
    static readonly object lk = new object();
    static string curCall;
    static DateTime curStart;

    // ------------------------------------------------------------------ logging
    public static void OpenLog(string command)
    {
        string dir = Path.Combine(WorkDir, "log");
        Directory.CreateDirectory(dir);
        string safe = System.Text.RegularExpressions.Regex.Replace(command, "[^A-Za-z0-9_-]", "-");
        LogPath = Path.Combine(dir, safe + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
        logW = new StreamWriter(LogPath, false);
        logW.AutoFlush = true;
        // run.ps1 reads this file to find the log of the last run after a crash
        File.WriteAllText(Path.Combine(dir, "last_log.txt"), LogPath);
        L("log " + LogPath + "  started " + DateTime.Now.ToString("s"));
    }

    public static void CloseLog()
    {
        lock (lk) { if (logW != null) { logW.Flush(); logW.Dispose(); logW = null; } }
    }

    public static void L(string s)
    {
        Console.WriteLine(s);
        lock (lk) { if (logW != null) logW.WriteLine(s); }
    }

    public static void Lf(string fmt, params object[] a) { L(string.Format(IC, fmt, a)); }

    // ------------------------------------------------------------------ timed calls
    /// <summary>Run one SOLIDWORKS call: breadcrumb, watchdog, timing, result in the log.</summary>
    public static T Tm<T>(string name, Func<T> f)
    {
        if (Dead) throw new InvalidOperationException("no calls after a COMException (refused: " + name + ")");
        lock (lk) { if (logW != null) { logW.WriteLine("CALL " + name + "  @" + DateTime.Now.ToString("HH:mm:ss.fff")); logW.Flush(); } }
        lock (lk) { curCall = name; curStart = DateTime.Now; }
        Stopwatch sw = Stopwatch.StartNew();
        T r;
        try { r = f(); }
        catch (Exception e)
        {
            sw.Stop();
            lock (lk) { curCall = null; }
            Lf("{0,-60} {1,8:F3} s  EXCEPTION {2}: {3}", name, sw.Elapsed.TotalSeconds, e.GetType().Name, e.Message);
            if (e is COMException)
            {
                Dead = true;
                L("FATAL: COMException from SOLIDWORKS. No further calls in this process (no restore, no close).");
            }
            throw;
        }
        sw.Stop();
        lock (lk) { curCall = null; }
        string d = r == null ? "null" : (r is bool || r is int || r is string || r is double ? Convert.ToString(r, IC) : r.GetType().Name);
        Lf("{0,-60} {1,8:F3} s  -> {2}", name, sw.Elapsed.TotalSeconds, d);
        return r;
    }

    public static void Tv(string name, Action f) { Tm<object>(name, delegate { f(); return "ok"; }); }

    // ------------------------------------------------------------------ watchdog + memory guard
    public static void StartWatchdog()
    {
        Thread t = new Thread(Watchdog);
        t.IsBackground = true;
        t.Start();
    }

    static void Watchdog()
    {
        // This thread never touches a SOLIDWORKS object; it only watches the clock and the memory.
        while (true)
        {
            Thread.Sleep(1000);
            if (GuardMemory)
            {
                double fc = FreeCommitGB();
                if (fc < MinFreeCommitGB) MemExit("free system commit " + fc.ToString("F1", IC) + " GB is below " + MinFreeCommitGB + " GB");
                if (MaxSwPrivateGB > 0)
                {
                    double pg = SwPrivateGB();
                    if (pg > MaxSwPrivateGB) MemExit("sldworks private bytes " + pg.ToString("F1", IC) + " GB above " + MaxSwPrivateGB + " GB");
                }
            }
            string hung = null;
            lock (lk)
            {
                if (curCall != null && (DateTime.Now - curStart).TotalSeconds > WatchdogSec) hung = curCall;
            }
            if (hung != null)
            {
                L("WATCHDOG: call '" + hung + "' did not return within " + WatchdogSec + " s. Most likely a modal dialog is open " +
                  "in SOLIDWORKS (run scripts\\dialogs.ps1). Exiting; SOLIDWORKS is left running. If later runs behave oddly, run 'cipreset'.");
                CloseLog();
                System.Environment.Exit(3);
            }
        }
    }

    static void MemExit(string why)
    {
        L("MEMORY GUARD: " + why + " during '" + curCall + "'. Exiting; SOLIDWORKS is left running. " +
          "Close documents you do not need or restart SOLIDWORKS by hand (memory is only returned when it exits).");
        CloseLog();
        System.Environment.Exit(4);
    }

    [StructLayout(LayoutKind.Sequential)]
    class MemStatus
    {
        public uint Length = 64;
        public uint Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx([In, Out] MemStatus m);

    /// <summary>Free commit (what can still be committed, RAM + page file) in GB.</summary>
    public static double FreeCommitGB() { MemStatus s = new MemStatus(); GlobalMemoryStatusEx(s); return s.AvailPageFile / 1073741824.0; }
    public static double FreePhysGB() { MemStatus s = new MemStatus(); GlobalMemoryStatusEx(s); return s.AvailPhys / 1073741824.0; }
    public static double TotalPhysGB() { MemStatus s = new MemStatus(); GlobalMemoryStatusEx(s); return s.TotalPhys / 1073741824.0; }

    /// <summary>Largest private-bytes value of any sldworks.exe process in GB (0 if none).</summary>
    public static double SwPrivateGB()
    {
        double g = 0;
        foreach (Process p in Process.GetProcessesByName("sldworks"))
        {
            try { p.Refresh(); g = Math.Max(g, p.PrivateMemorySize64 / 1073741824.0); } catch { }
        }
        return g;
    }

    public static string MemNow()
    {
        return string.Format(IC, "free commit {0:F1} GB, free RAM {1:F1} of {2:F1} GB, sldworks private {3:F2} GB",
            FreeCommitGB(), FreePhysGB(), TotalPhysGB(), SwPrivateGB());
    }

    /// <summary>True when there is enough free commit for a build.</summary>
    public static bool MemoryGateOk(out string verdict)
    {
        double fc = FreeCommitGB();
        bool ok = fc >= MinFreeCommitGB;
        if (ok && MaxSwPrivateGB > 0 && SwPrivateGB() > MaxSwPrivateGB) ok = false;
        verdict = (ok ? "PASS" : "FAIL") + string.Format(IC, " (free commit {0:F1} GB, gate {1:F1} GB{2})", fc, MinFreeCommitGB,
            MaxSwPrivateGB > 0 ? string.Format(IC, ", sldworks max {0:F1} GB", MaxSwPrivateGB) : "");
        return ok;
    }

    // ------------------------------------------------------------------ connection
    /// <summary>Attach to the running SOLIDWORKS. Never starts one (that would be an invisible session).</summary>
    public static SldWorks Connect()
    {
        if (Process.GetProcessesByName("sldworks").Length == 0)
            throw new SwFail("SOLIDWORKS is not running. Start it by hand (or scripts\\run.ps1 -Start) and wait until it is idle.");
        try
        {
            App = Tm("GetActiveObject(SldWorks.Application)", delegate { return (SldWorks)Marshal.GetActiveObject("SldWorks.Application"); });
        }
        catch (COMException e)
        {
            // Failing to attach is not a SOLIDWORKS fault: allow later diagnostics
            Dead = false;
            throw new SwFail("could not attach to SOLIDWORKS (" + e.Message + "). It may still be starting, waiting at a login " +
                "or launcher window, or run with different elevation (one as administrator, the other not).");
        }
        return App;
    }

    /// <summary>Read a property by name if this interop version has it (null otherwise). Keeps the code compiling
    /// against older interop assemblies.</summary>
    public static object TryProp(object com, Type iface, string prop)
    {
        System.Reflection.PropertyInfo pi = iface.GetProperty(prop);
        if (pi == null) return null;
        return Tm("get " + prop, delegate { return pi.GetValue(com, null); });
    }

    // ------------------------------------------------------------------ documents
    /// <summary>Titles of the documents that were open when this run started: they belong to the user.</summary>
    public static HashSet<string> ForeignTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    /// <summary>Documents created or opened by this run.</summary>
    public static List<ModelDoc2> Own = new List<ModelDoc2>();

    public static List<ModelDoc2> OpenDocs()
    {
        List<ModelDoc2> l = new List<ModelDoc2>();
        object[] docs = (object[])Tm("GetDocuments", delegate { return App.GetDocuments(); });
        if (docs != null) foreach (object o in docs) l.Add((ModelDoc2)o);
        return l;
    }

    public static string DocTypeName(int t)
    {
        switch (t)
        {
            case (int)swDocumentTypes_e.swDocPART: return "part";
            case (int)swDocumentTypes_e.swDocASSEMBLY: return "assembly";
            case (int)swDocumentTypes_e.swDocDRAWING: return "drawing";
            default: return "type " + t;
        }
    }

    public static string DocLine(ModelDoc2 d)
    {
        string p = d.GetPathName();
        return "title='" + d.GetTitle() + "' type=" + DocTypeName(d.GetType()) + " path='" + (string.IsNullOrEmpty(p) ? "(never saved)" : p) +
               "' unsaved changes=" + d.GetSaveFlag() + " visible=" + d.Visible;
    }

    public static void RecordForeignDocs()
    {
        List<ModelDoc2> docs = OpenDocs();
        foreach (ModelDoc2 d in docs)
        {
            ForeignTitles.Add(d.GetTitle());
            L("  open document (user's, left alone): " + DocLine(d));
        }
        if (docs.Count == 0) L("  no documents open");
    }

    public static bool IsInside(string path, string dir)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(dir)) return false;
        string p = Path.GetFullPath(path), d = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A document is "own" if this run created/opened it, or its file lies in the work folder
    /// (saved there by an earlier run of the tool).</summary>
    public static bool IsOwn(ModelDoc2 d)
    {
        string t = d.GetTitle();
        if (OwnTitles.Contains(t) && !ForeignTitles.Contains(t)) return true;
        return IsInside(d.GetPathName(), WorkDir);
    }
    static HashSet<string> OwnTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static void AddOwn(ModelDoc2 m) { Own.Add(m); OwnTitles.Add(m.GetTitle()); }

    /// <summary>Find an open document by title (with or without extension); null = the active document.</summary>
    public static ModelDoc2 FindDoc(string title)
    {
        if (string.IsNullOrEmpty(title))
        {
            ModelDoc2 a = (ModelDoc2)Tm("ActiveDoc", delegate { return App.ActiveDoc; });
            if (a == null) throw new SwFail("no active document");
            return a;
        }
        foreach (ModelDoc2 d in OpenDocs())
        {
            string t = d.GetTitle();
            if (string.Equals(t, title, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileNameWithoutExtension(t), Path.GetFileNameWithoutExtension(title), StringComparison.OrdinalIgnoreCase))
                return d;
        }
        throw new SwFail("no open document with title '" + title + "' (see the 'docs' command)");
    }

    public static string PartTemplate()
    {
        return Tm("GetUserPreferenceStringValue(swDefaultTemplatePart)",
            delegate { return App.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart); });
    }

    /// <summary>New part from the default part template. Units of the template do not matter: the API is metric.</summary>
    public static ModelDoc2 NewPart()
    {
        string tpl = PartTemplate();
        if (string.IsNullOrEmpty(tpl))
            throw new SwFail("no default part template is set (SOLIDWORKS: Tools > Options > System Options > Default Templates)");
        if (!File.Exists(tpl)) throw new SwFail("default part template not found: " + tpl);
        ModelDoc2 m = Tm("NewDocument(part template)", delegate { return (ModelDoc2)App.NewDocument(tpl, 0, 0, 0); });
        if (m == null) throw new SwFail("NewDocument returned null for template " + tpl);
        if (ForeignTitles.Contains(m.GetTitle())) throw new SwFail("new document title collides with a user document: " + m.GetTitle());
        AddOwn(m);
        L("  new part '" + m.GetTitle() + "'");
        return m;
    }

    /// <summary>Open a file silently. readOnly=true for anything that is not ours. Refuses files already open.</summary>
    public static ModelDoc2 OpenFile(string path, bool readOnly)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new SwFail("file not found: " + path);
        foreach (ModelDoc2 d in OpenDocs())
            if (string.Equals(d.GetPathName(), path, StringComparison.OrdinalIgnoreCase))
                throw new SwFail("file is already open in SOLIDWORKS (user's document): " + path);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        int type = ext == ".sldprt" ? (int)swDocumentTypes_e.swDocPART : ext == ".sldasm" ? (int)swDocumentTypes_e.swDocASSEMBLY :
                   ext == ".slddrw" ? (int)swDocumentTypes_e.swDocDRAWING : -1;
        if (type < 0) throw new SwFail("only .sldprt / .sldasm / .slddrw can be opened this way: " + path);
        int opt = (int)swOpenDocOptions_e.swOpenDocOptions_Silent | (readOnly ? (int)swOpenDocOptions_e.swOpenDocOptions_ReadOnly : 0);
        int err = 0, warn = 0;
        ModelDoc2 m = Tm("OpenDoc6(" + Path.GetFileName(path) + (readOnly ? ", read-only" : "") + ")",
            delegate { return App.OpenDoc6(path, type, opt, "", ref err, ref warn); });
        L("  open errors " + err + " warnings " + warn);
        if (m == null) throw new SwFail("OpenDoc6 failed for " + path + " (error bits " + err + ", see swFileLoadError_e)");
        AddOwn(m);
        return m;
    }

    public static void Activate(ModelDoc2 d)
    {
        int e = 0; string t = d.GetTitle();
        Tm("ActivateDoc3(" + t + ")", delegate { return App.ActivateDoc3(t, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref e); });
    }

    /// <summary>Close a document without saving - only if it is ours. Never closes a user document.</summary>
    public static void CloseOwn(ModelDoc2 d)
    {
        if (Dead || d == null) return;
        string t = d.GetTitle();
        if (!IsOwn(d))
        {
            L("  REFUSED to close '" + t + "': it is not a document of this tool");
            return;
        }
        Tv("CloseDoc(" + t + ")", delegate { App.CloseDoc(t); });
        Own.Remove(d);
    }

    // ------------------------------------------------------------------ saving
    /// <summary>Full path for a file of ours: relative paths go into WorkDir; absolute paths must lie in WorkDir or OutDir.</summary>
    public static string SavePath(string path)
    {
        string p = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(OutDir ?? WorkDir, path));
        if (!IsInside(p, WorkDir) && !IsInside(p, OutDir))
            throw new SwFail("refusing to write outside the work folder" + (OutDir != null ? " and --out folder" : "") + ": " + p);
        Directory.CreateDirectory(Path.GetDirectoryName(p));
        return p;
    }

    /// <summary>Save a copy (Silent | Copy) of a document; the format follows the extension (.sldprt .step .stl .x_t ...).
    /// For neutral formats the document must be active and NOTHING may be selected (else only the selection is exported).</summary>
    public static bool SaveCopy(ModelDoc2 m, string path)
    {
        string p = SavePath(path);
        int err = 0, warn = 0;
        int opts = (int)swSaveAsOptions_e.swSaveAsOptions_Silent | (int)swSaveAsOptions_e.swSaveAsOptions_Copy;
        bool ok = Tm("Extension.SaveAs3(" + Path.GetFileName(p) + ", silent|copy)",
            delegate { return m.Extension.SaveAs3(p, (int)swSaveAsVersion_e.swSaveAsCurrentVersion, opts, null, null, ref err, ref warn); });
        long sz = File.Exists(p) ? new FileInfo(p).Length : -1;
        Lf("  saved={0} errors={1} warnings={2} size={3} B  {4}", ok, err, warn, sz, p);
        return ok && sz > 0;
    }

    // ------------------------------------------------------------------ runtime switches
    /// <summary>Speeds up an out-of-process batch (CommandInProgress) and makes sketch entities exact (AddToDB).
    /// Restores everything in Dispose, except after a COMException (then no call is made at all).</summary>
    public class Quiet : IDisposable
    {
        bool oldCip; ModelDoc2 m; bool oldDb, oldDisp, docSet;
        public Quiet()
        {
            oldCip = Tm("get CommandInProgress", delegate { return App.CommandInProgress; });
            Tv("set CommandInProgress=true", delegate { App.CommandInProgress = true; });
        }
        /// <summary>AddToDB=true (no snapping), DisplayWhenAdded=false for this document; restored at the end.</summary>
        public void Doc(ModelDoc2 doc)
        {
            m = doc;
            oldDb = m.SketchManager.AddToDB; oldDisp = m.SketchManager.DisplayWhenAdded;
            Tv("set AddToDB=true, DisplayWhenAdded=false", delegate { m.SketchManager.AddToDB = true; m.SketchManager.DisplayWhenAdded = false; });
            docSet = true;
        }
        public void RestoreDoc()
        {
            if (!docSet || Dead) return;
            docSet = false;
            try { Tv("restore AddToDB/DisplayWhenAdded", delegate { m.SketchManager.AddToDB = oldDb; m.SketchManager.DisplayWhenAdded = oldDisp; }); }
            catch (Exception e) { L("  restore of sketch switches failed: " + e.Message); }
        }
        public void Dispose()
        {
            if (Dead) { L("  (dead: CommandInProgress not restored; run 'cipreset' later)"); return; }
            RestoreDoc();
            try { Tv("restore CommandInProgress=" + oldCip, delegate { App.CommandInProgress = oldCip; }); }
            catch (Exception e) { L("  restore of CommandInProgress failed: " + e.Message); }
        }
    }

    // ------------------------------------------------------------------ selection
    public static SelectData Sd(ModelDoc2 m, int mark)
    {
        SelectionMgr sm = (SelectionMgr)m.SelectionManager;
        SelectData sd = (SelectData)sm.CreateSelectData();
        sd.Mark = mark;
        return sd;
    }

    public static void Clear(ModelDoc2 m) { Tv("ClearSelection2", delegate { m.ClearSelection2(true); }); }

    /// <summary>Log what is selected (count, type, mark of each item). Call it right before a feature call.</summary>
    public static int ShowSelection(ModelDoc2 m, string what)
    {
        SelectionMgr sm = (SelectionMgr)m.SelectionManager;
        int n = Tm("GetSelectedObjectCount2(-1)", delegate { return sm.GetSelectedObjectCount2(-1); });
        System.Text.StringBuilder b = new System.Text.StringBuilder("  selection for " + what + ": " + n + " item(s)");
        Tv("read back selection", delegate
        {
            for (int i = 1; i <= n && i <= 50; i++)
                b.Append(" [" + i + ": type " + sm.GetSelectedObjectType3(i, -1) + " mark " + sm.GetSelectedObjectMark(i) + "]");
        });
        L(b.ToString());
        return n;
    }

    // ------------------------------------------------------------------ units (the API works in metres and radians)
    public static double M(double mm) { return mm / 1000.0; }
    public static double[] M(params double[] mm)
    {
        double[] r = new double[mm.Length];
        for (int i = 0; i < mm.Length; i++) r[i] = mm[i] / 1000.0;
        return r;
    }
    public static double[] ToMm(double[] m)
    {
        double[] r = new double[m.Length];
        for (int i = 0; i < m.Length; i++) r[i] = m[i] * 1000.0;
        return r;
    }
    public static double Rad(double deg) { return deg * Math.PI / 180.0; }
    public static string P(double[] v)
    {
        System.Text.StringBuilder b = new System.Text.StringBuilder("(");
        for (int i = 0; i < v.Length; i++) b.Append((i > 0 ? " " : "") + v[i].ToString("F3", IC));
        return b.Append(")").ToString();
    }
}
