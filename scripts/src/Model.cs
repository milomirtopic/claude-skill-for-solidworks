// Model.cs - reusable modelling helpers for task files: feature tree, planes, sketches, extrude / cut,
// fillets, bodies, faces and edges found by geometry. All lengths in the helper signatures are MILLIMETRES;
// the conversion to metres happens here. Every SOLIDWORKS call goes through Sw.Tm / Sw.Tv (logged, timed).
//
// The pattern of every feature helper:
//   remember feature names -> clear selection -> select inputs with marks -> log the selection -> call ->
//   find the new feature by diffing the tree (many calls return null although they worked) ->
//   check its error code -> rename it -> clear selection.
using System;
using System.Collections;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

public static class Cad
{
    // ================================================================== feature tree
    public static List<Feature> Features(ModelDoc2 m)
    {
        List<Feature> l = new List<Feature>();
        Feature f = (Feature)m.FirstFeature();
        while (f != null) { l.Add(f); f = (Feature)f.GetNextFeature(); }
        return l;
    }

    public static HashSet<string> Names(ModelDoc2 m)
    {
        HashSet<string> h = new HashSet<string>();
        Sw.Tv("walk feature tree", delegate { foreach (Feature f in Features(m)) h.Add(f.Name); });
        return h;
    }

    /// <summary>The last feature that is not in 'before' (null if none). Logs all new ones.</summary>
    public static Feature NewFeature(ModelDoc2 m, HashSet<string> before, string what)
    {
        Feature last = null; System.Text.StringBuilder b = new System.Text.StringBuilder();
        Sw.Tv("walk feature tree (after " + what + ")", delegate
        {
            foreach (Feature f in Features(m))
                if (!before.Contains(f.Name)) { b.Append(" [" + f.Name + " : " + f.GetTypeName2() + "]"); last = f; }
        });
        Sw.L("  new features after " + what + ":" + (b.Length == 0 ? " none" : b.ToString()));
        return last;
    }

    /// <summary>Accept the result of a feature call: take the returned feature or the one found in the tree,
    /// check type and error code, rename it. Throws SwFail if there is no feature or it has an error.</summary>
    public static Feature Finish(ModelDoc2 m, Feature returned, HashSet<string> before, string name, string wantType)
    {
        Feature g = NewFeature(m, before, name);
        Feature f = returned != null ? returned : g;
        if (f == null) throw new SwFail(name + ": no feature was created (the call returned null and the tree did not change)");
        bool warn; int ec = f.GetErrorCode2(out warn); string ty = f.GetTypeName2();
        Sw.L("  " + name + ": feature '" + f.Name + "' type " + ty + " error=" + ec + " warning=" + warn);
        if (!string.IsNullOrEmpty(name) && f.Name != name) { Feature ff = f; Sw.Tv("rename " + f.Name + " -> " + name, delegate { ff.Name = name; }); }
        if (wantType != null && ty != wantType) throw new SwFail(name + ": unexpected feature type " + ty + " (wanted " + wantType + ")");
        if (ec != 0 && !warn) throw new SwFail(name + ": feature error code " + ec + " (swFeatureError_e)");
        return f;
    }

    public static Feature Feat(ModelDoc2 m, string name)
    {
        Feature f = (Feature)((PartDoc)m).FeatureByName(name);
        if (f == null) throw new SwFail("feature '" + name + "' not found");
        return f;
    }

    /// <summary>What's-wrong list of the document (feature name, code, warning).</summary>
    public static List<string> WhatsWrong(ModelDoc2 m)
    {
        List<string> ww = new List<string>();
        int n = Sw.Tm("GetWhatsWrongCount", delegate { return m.Extension.GetWhatsWrongCount(); });
        if (n > 0)
            Sw.Tv("GetWhatsWrong", delegate
            {
                object fo, eo, wo;
                m.Extension.GetWhatsWrong(out fo, out eo, out wo);
                object[] fs = (object[])fo; int[] es = (int[])eo; bool[] ws = (bool[])wo;
                for (int i = 0; fs != null && i < fs.Length; i++) ww.Add(((Feature)fs[i]).Name + " code " + es[i] + (ws[i] ? " (warning)" : " (error)"));
            });
        return ww;
    }

    /// <summary>Full rebuild; returns the what's-wrong list afterwards.</summary>
    public static List<string> Rebuild(ModelDoc2 m)
    {
        Sw.Tm("ForceRebuild3(false)", delegate { return m.ForceRebuild3(false); });
        List<string> ww = WhatsWrong(m);
        foreach (string s in ww) Sw.L("  what's wrong: " + s);
        return ww;
    }

    // ================================================================== reference planes
    /// <summary>Unit normal (model coordinates) of a reference plane, from its corner points.</summary>
    public static double[] PlaneNormal(Feature plane)
    {
        RefPlane rp = (RefPlane)plane.GetSpecificFeature2();
        List<double> c = new List<double>();
        foreach (object x in (IEnumerable)rp.CornerPoints)
        {
            if (x is double) c.Add((double)x);
            else if (x is MathPoint) c.AddRange((double[])((MathPoint)x).ArrayData);
            else c.Add(Convert.ToDouble(x, Sw.IC));
        }
        double[] a = { c[3] - c[0], c[4] - c[1], c[5] - c[2] }, b = { c[9] - c[0], c[10] - c[1], c[11] - c[2] };
        return Unit(Cross(a, b));
    }

    /// <summary>One of the three default planes, found by its normal axis ('X' = Right, 'Y' = Top, 'Z' = Front in the
    /// standard templates). Works for every UI language - never select planes by their (localized) names.</summary>
    public static Feature StandardPlane(ModelDoc2 m, char axis)
    {
        int k = char.ToUpperInvariant(axis) - 'X';
        int seen = 0;
        foreach (Feature f in Features(m))
        {
            if (f.GetTypeName2() != "RefPlane") continue;
            if (++seen > 3) break;
            double[] n = PlaneNormal(f);
            if (Math.Abs(Math.Abs(n[k]) - 1.0) < 1e-9) return f;
        }
        throw new SwFail("no default plane with normal along " + axis + " among the first three planes");
    }

    // ================================================================== sketches
    /// <summary>Draws into an open 2D sketch with MODEL coordinates in mm (converted through the sketch transform).</summary>
    public class Pen
    {
        public ModelDoc2 Doc; public SketchSegment Last; public double MaxOffPlaneMm;
        internal MathTransform ToSketch; internal MathUtility Mu;

        /// <summary>Model point (mm) -> sketch coordinates (m); z of the result is the distance from the sketch plane.</summary>
        public double[] S(double[] pmm)
        {
            double[] q = (double[])((MathPoint)((MathPoint)Mu.CreatePoint(Sw.M(pmm[0], pmm[1], pmm[2]))).MultiplyTransform(ToSketch)).ArrayData;
            MaxOffPlaneMm = Math.Max(MaxOffPlaneMm, Math.Abs(q[2]) * 1000);
            return q;
        }
        SketchSegment Keep(SketchSegment s, string what)
        {
            if (s == null) throw new SwFail(what + " returned null");
            Last = s; return s;
        }
        public SketchSegment Line(double[] a, double[] b)
        {
            double[] p = S(a), q = S(b);
            return Keep(Doc.SketchManager.CreateLine(p[0], p[1], 0, q[0], q[1], 0), "CreateLine");
        }
        /// <summary>Closed polygon through model points (mm).</summary>
        public void Polygon(IList<double[]> pts)
        {
            for (int i = 0; i < pts.Count; i++) Line(pts[i], pts[(i + 1) % pts.Count]);
        }
        public SketchSegment Circle(double[] centre, double rMm)
        {
            double[] c = S(centre);
            return Keep(Doc.SketchManager.CreateCircleByRadius(c[0], c[1], 0, rMm / 1000.0), "CreateCircleByRadius");
        }
        /// <summary>Arc from p0 to p1 around centre; 'mid' is any point on the wanted side (decides the direction).</summary>
        public SketchSegment Arc(double[] centre, double[] p0, double[] p1, double[] mid)
        {
            double[] c = S(centre), a = S(p0), b = S(p1), md = S(mid);
            double cr = (a[0] - c[0]) * (md[1] - c[1]) - (a[1] - c[1]) * (md[0] - c[0]);
            short dir = (short)(cr > 0 ? 1 : -1);   // +1 counter-clockwise in sketch coordinates
            return Keep(Doc.SketchManager.CreateArc(c[0], c[1], 0, a[0], a[1], 0, b[0], b[1], 0, dir), "CreateArc");
        }
        /// <summary>Spline through model points (mm), projected into the sketch plane.</summary>
        public SketchSegment Spline(IList<double[]> pts)
        {
            double[] flat = new double[pts.Count * 3];
            for (int i = 0; i < pts.Count; i++) { double[] q = S(pts[i]); flat[3 * i] = q[0]; flat[3 * i + 1] = q[1]; flat[3 * i + 2] = 0; }
            return Keep(Doc.SketchManager.CreateSpline2(flat, true), "CreateSpline2");
        }
    }

    /// <summary>2D sketch on a reference plane (Feature) or a planar face (Face2). 'draw' adds the entities with
    /// model coordinates in mm. Returns the sketch feature (renamed) and its normal in model coordinates.</summary>
    public static Feature SketchOn(ModelDoc2 m, object planeOrFace, string name, Action<Pen> draw, out double[] normal)
    {
        if (Sw.Tm("ActiveSketch?", delegate { return m.SketchManager.ActiveSketch; }) != null) throw new SwFail("a sketch is already open before " + name);
        Sw.Clear(m);
        bool sel;
        if (planeOrFace is Feature) { Feature pf = (Feature)planeOrFace; sel = Sw.Tm("Feature.Select2 " + pf.Name, delegate { return pf.Select2(false, 0); }); }
        else sel = Sw.Tm("Entity.Select4 (face)", delegate { return ((Entity)planeOrFace).Select4(false, Sw.Sd(m, 0)); });
        if (!sel) throw new SwFail("sketch plane/face for " + name + " could not be selected");
        Sw.Tv("InsertSketch(open) " + name, delegate { m.SketchManager.InsertSketch(true); });
        Sketch sk = Sw.Tm("ActiveSketch?", delegate { return m.SketchManager.ActiveSketch; });
        if (sk == null) throw new SwFail("sketch did not open: " + name);
        Pen pen = new Pen();
        pen.Doc = m;
        pen.Mu = (MathUtility)Sw.App.GetMathUtility();
        pen.ToSketch = sk.ModelToSketchTransform;
        MathTransform toModel = (MathTransform)pen.ToSketch.Inverse();
        normal = Unit((double[])((MathVector)((MathVector)pen.Mu.CreateVector(new double[] { 0, 0, 1 })).MultiplyTransform(toModel)).ArrayData);
        try { Sw.Tv("draw " + name, delegate { draw(pen); }); }
        finally { if (!Sw.Dead) Sw.Tv("InsertSketch(close) " + name, delegate { m.SketchManager.InsertSketch(true); }); }
        if (pen.Last == null) throw new SwFail("nothing was drawn in " + name);
        Sw.Lf("  {0}: points up to {1:E2} mm off the sketch plane, sketch normal {2}", name, pen.MaxOffPlaneMm, Sw.P(normal));
        Feature f = Sw.Tm("SketchSegment.GetSketch -> Feature", delegate { return (Feature)pen.Last.GetSketch(); });
        Sw.Tv("rename " + f.Name + " -> " + name, delegate { f.Name = name; });
        return f;
    }

    // ================================================================== extrude / cut
    /// <summary>Settings of a boss or cut extrusion (lengths in mm, angles in degrees).</summary>
    public class ExtrudeSpec
    {
        public bool Cut;
        /// <summary>swEndConditions_e: 0 blind, 1 through all, 4 up to surface, 7 up to body, 6 mid plane, 9 through all both.</summary>
        public int EndCondition = (int)swEndConditions_e.swEndCondBlind;
        public double DepthMm = 10;
        /// <summary>Flip direction 1. Boss goes along the sketch normal by default, cut goes against it.</summary>
        public bool Reverse;
        public bool Merge = true;
        public double DraftDeg;
        /// <summary>false = the profile narrows along the extrusion direction.</summary>
        public bool DraftOutward;
        /// <summary>End reference for "up to surface/body": Face2, reference plane Feature or sheet Body2 (selected with mark 1).</summary>
        public object UpTo;
        /// <summary>Start reference for "from surface": Face2 or reference plane Feature (mark 32, start condition = surface).</summary>
        public object From;
    }

    static bool SelectRef(ModelDoc2 m, object r, int mark)
    {
        if (r is Feature) { Feature f = (Feature)r; return Sw.Tm("Feature.Select2 " + f.Name + " mark " + mark, delegate { return f.Select2(true, mark); }); }
        if (r is Body2) { Body2 b = (Body2)r; return Sw.Tm("Body2.Select2 " + b.Name + " mark " + mark, delegate { return b.Select2(true, Sw.Sd(m, mark)); }); }
        return Sw.Tm("Entity.Select4 mark " + mark, delegate { return ((Entity)r).Select4(true, Sw.Sd(m, mark)); });
    }

    /// <summary>Boss or cut extrusion of a sketch feature. Check the result (volume change, box) afterwards and call
    /// FlipExtrude if it went the wrong way - the default direction depends on the sketch normal.</summary>
    public static Feature Extrude(ModelDoc2 m, Feature sketch, ExtrudeSpec s, string name)
    {
        FeatureManager fm = m.FeatureManager;
        HashSet<string> before = Names(m);
        Sw.Clear(m);
        if (!Sw.Tm("Feature.Select2 " + sketch.Name + " mark 0", delegate { return sketch.Select2(false, 0); })) throw new SwFail("sketch not selected: " + sketch.Name);
        int t0 = 0;
        if (s.From != null)
        {
            if (!SelectRef(m, s.From, 32)) throw new SwFail("start reference not selected for " + name);
            t0 = (int)swStartConditions_e.swStartSurface;
        }
        if (s.UpTo != null && !SelectRef(m, s.UpTo, 1)) throw new SwFail("end reference not selected for " + name);
        Sw.ShowSelection(m, name);
        double d = s.DepthMm / 1000.0, ang = Sw.Rad(s.DraftDeg); bool dchk = s.DraftDeg > 0;
        string desc = string.Format(Sw.IC, "{0}(end {1}, {2} mm, reverse {3}, draft {4} deg, start {5}) {6}",
            s.Cut ? "FeatureCut4" : "FeatureExtrusion3", s.EndCondition, s.DepthMm, s.Reverse, s.DraftDeg, t0, name);
        Feature f = s.Cut
            ? Sw.Tm(desc, delegate
            {
                return fm.FeatureCut4(true, false, s.Reverse, s.EndCondition, 0, d, 0, dchk, false, s.DraftOutward, false, ang, 0,
                    false, false, false, false, false, false, true, false, false, false, t0, 0, false, false);
            })
            : Sw.Tm(desc, delegate
            {
                return fm.FeatureExtrusion3(true, false, s.Reverse, s.EndCondition, 0, d, 0, dchk, false, s.DraftOutward, false, ang, 0,
                    false, false, false, false, s.Merge, true, true, t0, 0, false);
            });
        Sw.Clear(m);
        return Finish(m, f, before, name, null);
    }

    /// <summary>Flip direction 1 of an existing extrusion / cut through its feature data.</summary>
    public static bool FlipExtrude(ModelDoc2 m, Feature f)
    {
        ExtrudeFeatureData2 d = (ExtrudeFeatureData2)f.GetDefinition();
        Sw.Tm("ExtrudeFeatureData2.AccessSelections", delegate { return d.AccessSelections(m, null); });
        Sw.Tv("ReverseDirection = " + !d.ReverseDirection, delegate { d.ReverseDirection = !d.ReverseDirection; });
        return Sw.Tm("ModifyDefinition (flip) " + f.Name, delegate { return f.ModifyDefinition(d, m, null); });
    }

    // ================================================================== fillets
    /// <summary>Constant-radius fillet on edges (feature-data route; FeatureFillet3 is obsolete for this).</summary>
    public static Feature FilletEdges(ModelDoc2 m, List<Edge> edges, double rMm, string name)
    {
        if (edges.Count == 0) throw new SwFail(name + ": no edges");
        FeatureManager fm = m.FeatureManager;
        HashSet<string> before = Names(m);
        Sw.Clear(m);
        foreach (Edge e in edges) { Edge ee = e; if (!Sw.Tm("Entity.Select4 edge mark 1", delegate { return ((Entity)ee).Select4(true, Sw.Sd(m, 1)); })) throw new SwFail("edge not selected for " + name); }
        Sw.ShowSelection(m, name);
        SimpleFilletFeatureData2 d = Sw.Tm("CreateDefinition(swFmFillet)", delegate { return (SimpleFilletFeatureData2)fm.CreateDefinition((int)swFeatureNameID_e.swFmFillet); });
        Sw.Tm("Initialize(swConstRadiusFillet)", delegate { return d.Initialize((int)swSimpleFilletType_e.swConstRadiusFillet); });
        Sw.Tv("radius " + rMm.ToString(Sw.IC) + " mm, circular, default overflow, propagate", delegate
        {
            d.ConicTypeForCrossSectionProfile = (int)swFeatureFilletProfileType_e.swFeatureFilletCircular;
            d.OverflowType = (int)swFilletOverFlowType_e.swFilletOverFlowType_Default;
            d.DefaultRadius = rMm / 1000.0;
            d.PropagateToTangentFaces = true;
        });
        Feature f = Sw.Tm("CreateFeature(fillet) " + name, delegate { return fm.CreateFeature(d); });
        Sw.Clear(m);
        return Finish(m, f, before, name, "Fillet");
    }

    // ================================================================== bodies, faces, edges
    /// <summary>type 0 = solid bodies, 1 = sheet (surface) bodies.</summary>
    public static Body2[] Bodies(ModelDoc2 m, int type)
    {
        object[] o = (object[])Sw.Tm("GetBodies2(" + type + ")", delegate { return ((PartDoc)m).GetBodies2(type, false); });
        if (o == null) return new Body2[0];
        Body2[] b = new Body2[o.Length];
        for (int i = 0; i < o.Length; i++) b[i] = (Body2)o[i];
        return b;
    }

    /// <summary>Volume of a solid body in mm3.</summary>
    public static double VolumeMm3(Body2 b) { return ((double[])b.GetMassProperties(1.0))[3] * 1e9; }

    public static double SolidVolumeMm3(ModelDoc2 m)
    {
        double v = 0;
        foreach (Body2 b in Bodies(m, 0)) v += VolumeMm3(b);
        return v;
    }

    public static Body2 OneSolid(ModelDoc2 m)
    {
        Body2[] b = Bodies(m, 0);
        if (b.Length != 1) throw new SwFail("expected exactly one solid body, found " + b.Length);
        return b[0];
    }

    /// <summary>Tight box (mm) from extreme points: x0 y0 z0 x1 y1 z1. (GetBodyBox may be loose.)</summary>
    public static double[] TightBoxMm(Body2 b)
    {
        double[] r = new double[6]; double x, y, z;
        b.GetExtremePoint(-1, 0, 0, out x, out y, out z); r[0] = x * 1000;
        b.GetExtremePoint(0, -1, 0, out x, out y, out z); r[1] = y * 1000;
        b.GetExtremePoint(0, 0, -1, out x, out y, out z); r[2] = z * 1000;
        b.GetExtremePoint(1, 0, 0, out x, out y, out z); r[3] = x * 1000;
        b.GetExtremePoint(0, 1, 0, out x, out y, out z); r[4] = y * 1000;
        b.GetExtremePoint(0, 0, 1, out x, out y, out z); r[5] = z * 1000;
        return r;
    }

    /// <summary>The face of a body nearest to a point (mm); dmm = distance. View-independent, unlike picking.</summary>
    public static Face2 FaceNear(Body2 b, double[] pmm, out double dmm)
    {
        double[] p = Sw.M(pmm[0], pmm[1], pmm[2]); Face2 best = null; double bd = 1e9;
        foreach (object o in (object[])b.GetFaces())
        {
            Face2 f = (Face2)o; double[] c = (double[])f.GetClosestPointOn(p[0], p[1], p[2]);
            if (c == null) continue;
            double dx = c[0] - p[0], dy = c[1] - p[1], dz = c[2] - p[2], d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (d < bd) { bd = d; best = f; }
        }
        dmm = bd * 1000;
        return best;
    }

    /// <summary>FaceNear with a tolerance; throws if the point is not on the body.</summary>
    public static Face2 FaceAt(Body2 b, double[] pmm, double tolMm, string what)
    {
        double d; Face2 f = FaceNear(b, pmm, out d);
        if (f == null || d > tolMm) throw new SwFail(what + ": no face within " + tolMm + " mm of " + Sw.P(pmm) + " (nearest " + d.ToString("F4", Sw.IC) + " mm)");
        return f;
    }

    /// <summary>Edges shared by two faces - the reliable way to find an edge for a fillet.</summary>
    public static List<Edge> EdgesBetween(Face2 a, Face2 b)
    {
        List<Edge> l = new List<Edge>();
        foreach (object eo in (object[])a.GetEdges())
        {
            Edge e = (Edge)eo; object[] af = (object[])e.GetTwoAdjacentFaces2();
            if (af == null || af.Length < 2 || af[0] == null || af[1] == null) continue;
            Face2 f0 = (Face2)af[0], f1 = (Face2)af[1];
            if ((f0.IsSame(a) && f1.IsSame(b)) || (f0.IsSame(b) && f1.IsSame(a))) l.Add(e);
        }
        return l;
    }

    // ================================================================== small vector maths
    public static double Dot(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
    public static double[] Cross(double[] a, double[] b) { return new double[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] }; }
    public static double[] Unit(double[] a) { double n = Math.Sqrt(Dot(a, a)); return new double[] { a[0] / n, a[1] / n, a[2] / n }; }
    public static double[] V(double x, double y, double z) { return new double[] { x, y, z }; }
}
