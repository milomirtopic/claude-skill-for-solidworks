// TaskTemplate.cs - copy this file into the work folder, rename the class and the command, fill in the steps.
// Build:  powershell -File scripts\build.ps1 -Extra <path>\MyTask.cs
// Run:    powershell -File scripts\run.ps1 my-task [args]
//
// Rules that keep a run safe and debuggable:
//   * one small step per helper call, then CHECK the result (volume change, box, face count, error code)
//   * every SOLIDWORKS call goes through Sw.Tm / Sw.Tv (or a Cad helper, which does that)
//   * lengths in mm in your code; Cad helpers convert to metres (the API unit)
//   * find faces/edges by points or by their two adjacent faces - never by screen picks or localized names
//   * fillets and chamfers last
//   * work only in documents you created (Sw.NewPart) or opened from your own copies (Sw.OpenFile)
//   * save only into Sw.WorkDir (or the --out folder), close only your own documents (Sw.CloseOwn)
using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

public static class TaskTemplate
{
    [SwCommand("task-template", "template: a 30 x 20 x 10 mm block with a 5 mm deep pocket [--keep-open]", Modifies = true)]
    static int Run(string[] args)
    {
        ModelDoc2 m = Sw.NewPart();
        bool ok = false;
        try
        {
            using (Sw.Quiet q = new Sw.Quiet())
            {
                q.Doc(m);

                // step 1: block on the plane with normal Z ("Front" in standard templates)
                double[] n;
                Feature sk = Cad.SketchOn(m, Cad.StandardPlane(m, 'Z'), "SK_BLOCK", delegate (Cad.Pen p)
                {
                    p.Polygon(new double[][] { Cad.V(0, 0, 0), Cad.V(30, 0, 0), Cad.V(30, 20, 0), Cad.V(0, 20, 0) });
                }, out n);
                Cad.ExtrudeSpec s = new Cad.ExtrudeSpec();
                s.DepthMm = 10;
                Cad.Extrude(m, sk, s, "BOSS_BLOCK");
                Check("block volume", Cad.SolidVolumeMm3(m), 30 * 20 * 10, 0.01);

                // step 2: pocket from the face that lies at the block's far side (found by a point on it)
                Body2 b = Cad.OneSolid(m);
                double[] box = Cad.TightBoxMm(b);
                double zTop = Math.Abs(box[5]) > Math.Abs(box[2]) ? box[5] : box[2];
                Face2 face = Cad.FaceAt(b, Cad.V(15, 10, zTop), 0.001, "pocket face");
                Feature sk2 = Cad.SketchOn(m, face, "SK_POCKET", delegate (Cad.Pen p)
                {
                    p.Polygon(new double[][] { Cad.V(5, 5, zTop), Cad.V(25, 5, zTop), Cad.V(25, 15, zTop), Cad.V(5, 15, zTop) });
                }, out n);
                double v0 = Cad.SolidVolumeMm3(m);
                Cad.ExtrudeSpec c = new Cad.ExtrudeSpec();
                c.Cut = true; c.DepthMm = 5;
                Feature cut = Cad.Extrude(m, sk2, c, "CUT_POCKET");
                if (v0 - Cad.SolidVolumeMm3(m) < 1) { Sw.L("  cut removed nothing - flipping once"); Cad.FlipExtrude(m, cut); }
                Check("pocket volume", v0 - Cad.SolidVolumeMm3(m), 20 * 10 * 5, 0.01);
            }
            if (Cad.Rebuild(m).Count > 0) throw new SwFail("rebuild reports problems");

            // look at the result: snapshot + inspect, then save copies
            Commands.Inspect(m);
            Sw.L("snapshot: " + Commands.Snapshot(m, "iso", Path.Combine(Sw.WorkDir, "task-template", "block.png"), 1200, 900, true));
            Sw.Clear(m);
            if (!Sw.SaveCopy(m, Path.Combine(Sw.WorkDir, "task-template", "block.SLDPRT"))) throw new SwFail("save failed");
            if (!Commands.ExportOne(m, Path.Combine(Sw.WorkDir, "task-template", "block.step"))) throw new SwFail("STEP failed");
            ok = true;
        }
        finally
        {
            if (!Sw.Dead && !Commands.Flag(args, "--keep-open")) Sw.CloseOwn(m);
        }
        Sw.L("TASK " + (ok ? "PASS" : "FAIL"));
        return ok ? 0 : 1;
    }

    static void Check(string what, double actual, double expected, double tol)
    {
        Sw.Lf("  check {0}: {1:F4} (expected {2:F4})", what, actual, expected);
        if (Math.Abs(actual - expected) > tol) throw new SwFail(what + " is off: " + actual.ToString("F4", Sw.IC));
    }
}
