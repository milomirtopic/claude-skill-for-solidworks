// ExampleCube.cs - end-to-end example and smoke test of the whole chain:
// new part -> sketch on the Top plane (found by its normal, not by its localized name) -> boss 40 mm ->
// sketch on the top FACE of the body -> cut through all (hole D10) -> fillet R1 on the four outer top edges,
// each found as the edge between the top face and one side face -> checks after every step ->
// inspect, snapshot, save SLDPRT + STEP into <WorkDir>\example\ -> close only its own document.
//
// It is also the model for writing task files: one small step, then verify it (volume, box, error code),
// flip once if the direction was wrong, stop at the first real failure.
using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

public static class ExampleCube
{
    const double A = 40.0, HoleR = 5.0, FilletR = 1.0;   // mm

    [SwCommand("example-cube", "builds a 40 mm cube with a D10 hole and R1 fillets, checks volume, saves to <workdir>\\example [--keep-open]", Modifies = true)]
    static int Run(string[] args)
    {
        bool keepOpen = Commands.Flag(args, "--keep-open");
        ModelDoc2 m = Sw.NewPart();
        bool ok = false;
        try
        {
            using (Sw.Quiet q = new Sw.Quiet())
            {
                q.Doc(m);
                Build(m);
            }
            List<string> ww = Cad.Rebuild(m);
            if (ww.Count > 0) throw new SwFail("rebuild reports problems: " + string.Join("; ", ww.ToArray()));

            // expected volume: cube - hole - material removed by the four fillets.
            // A fillet removes the area (1 - pi/4) r^2 swept along the line of its centroid; the four mitred fillets
            // around the top form a square whose side is shortened by twice the centroid distance from the side face.
            double spandrel = (1 - Math.PI / 4) * FilletR * FilletR;
            double xc = FilletR * (5.0 / 6.0 - Math.PI / 4) / (1 - Math.PI / 4);
            double expected = A * A * A - Math.PI * HoleR * HoleR * A - spandrel * 4 * (A - 2 * xc);
            double actual = Cad.SolidVolumeMm3(m);
            Sw.Lf("volume: expected {0:F4} mm3, SOLIDWORKS {1:F4} mm3, difference {2:F4} mm3", expected, actual, actual - expected);
            if (Math.Abs(actual - expected) > 0.05) throw new SwFail("volume differs from the expected value");

            Dictionary<string, object> info = Commands.Inspect(m);
            Commands.WriteJson(Path.Combine(Sw.WorkDir, "example", "example_cube_inspect.json"), info);
            string png = Commands.Snapshot(m, "iso", Path.Combine(Sw.WorkDir, "example", "example_cube.png"), 1200, 900, true);
            Sw.L("snapshot: " + png + "  <- look at it");

            Sw.Clear(m);
            if (!Sw.SaveCopy(m, Path.Combine(Sw.WorkDir, "example", "example_cube.SLDPRT"))) throw new SwFail("SLDPRT not saved");
            if (!Commands.ExportOne(m, Path.Combine(Sw.WorkDir, "example", "example_cube.step"))) throw new SwFail("STEP not saved");
            ok = true;
        }
        finally
        {
            if (!Sw.Dead && !keepOpen) Sw.CloseOwn(m);
            else if (keepOpen) Sw.L("document '" + m.GetTitle() + "' left open (--keep-open); close it with the 'closeown' command only after saving into the work folder, or by hand");
        }
        Sw.L("EXAMPLE-CUBE " + (ok ? "PASS" : "FAIL"));
        return ok ? 0 : 1;
    }

    static void Build(ModelDoc2 m)
    {
        double h = A / 2;

        // 1) base sketch on the plane whose normal is Y (the "Top" plane in the standard templates)
        Feature top = Cad.StandardPlane(m, 'Y');
        double[] n;
        Feature sk1 = Cad.SketchOn(m, top, "SK_BASE", delegate (Cad.Pen p)
        {
            p.Polygon(new double[][] { Cad.V(-h, 0, -h), Cad.V(h, 0, -h), Cad.V(h, 0, h), Cad.V(-h, 0, h) });
        }, out n);

        // 2) boss, 40 mm; check that it went to +Y, flip once otherwise
        Cad.ExtrudeSpec boss = new Cad.ExtrudeSpec();
        boss.DepthMm = A;
        Feature f1 = Cad.Extrude(m, sk1, boss, "BOSS_CUBE");
        double[] bx = Cad.TightBoxMm(Cad.OneSolid(m));
        if (bx[1] < -0.001) { Sw.L("  boss went to -Y: flipping"); Cad.FlipExtrude(m, f1); bx = Cad.TightBoxMm(Cad.OneSolid(m)); }
        Expect("cube volume", Cad.SolidVolumeMm3(m), A * A * A, 0.01);
        Expect("cube top at Y", bx[4], A, 0.001);

        // 3) hole: sketch on the top FACE (found by a point on it), cut through all against the face normal
        Face2 topFace = Cad.FaceAt(Cad.OneSolid(m), Cad.V(h / 2, A, h / 2), 0.001, "top face");
        Feature sk2 = Cad.SketchOn(m, topFace, "SK_HOLE", delegate (Cad.Pen p) { p.Circle(Cad.V(0, A, 0), HoleR); }, out n);
        double v0 = Cad.SolidVolumeMm3(m);
        Cad.ExtrudeSpec cut = new Cad.ExtrudeSpec();
        cut.Cut = true;
        cut.EndCondition = (int)swEndConditions_e.swEndCondThroughAll;
        Feature f2 = Cad.Extrude(m, sk2, cut, "CUT_HOLE");
        double removed = v0 - Cad.SolidVolumeMm3(m);
        if (removed < 1.0) { Sw.L("  cut removed nothing: flipping"); Cad.FlipExtrude(m, f2); removed = v0 - Cad.SolidVolumeMm3(m); }
        Expect("hole volume", removed, Math.PI * HoleR * HoleR * A, 0.01);

        // 4) fillets last: the four outer top edges = edges between the top face and each side face
        Body2 b = Cad.OneSolid(m);
        Face2 tf = Cad.FaceAt(b, Cad.V(h - 2, A, h - 2), 0.001, "top face");
        List<Edge> edges = new List<Edge>();
        foreach (double[] sp in new double[][] { Cad.V(h, A / 2, 0), Cad.V(-h, A / 2, 0), Cad.V(0, A / 2, h), Cad.V(0, A / 2, -h) })
        {
            Face2 side = Cad.FaceAt(b, sp, 0.001, "side face");
            List<Edge> e = Cad.EdgesBetween(tf, side);
            if (e.Count != 1) throw new SwFail("expected one edge between the top face and the side face at " + Sw.P(sp) + ", found " + e.Count);
            edges.Add(e[0]);
        }
        Cad.FilletEdges(m, edges, FilletR, "FILLET_TOP");
        Sw.Lf("  faces after the fillet: {0}", Cad.OneSolid(m).GetFaceCount());
    }

    static void Expect(string what, double actual, double expected, double tol)
    {
        Sw.Lf("  check {0}: {1:F4} (expected {2:F4}, tolerance {3})", what, actual, expected, tol);
        if (Math.Abs(actual - expected) > tol) throw new SwFail(what + " is " + actual.ToString("F4", Sw.IC) + ", expected " + expected.ToString("F4", Sw.IC));
    }
}
