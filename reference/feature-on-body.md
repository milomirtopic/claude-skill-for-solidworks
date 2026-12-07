# Modifying an existing solid with plain features

How to add pockets, bosses, channels, holes and fillets to a finished body (for example a freeform shell or an
imported part) by script, the way an experienced CAD user would do it by hand.

## Why this approach

Building every detail as its own spline loft or surface patch produces many small faces, slivers and seams; those
later block fillets, make rebuilds slow and need endless fixing. Plain features on top of a valid body are faster
(one example: 37 s instead of 6 minutes for the same channel system, rebuild 0.5 s instead of 10 s, half the faces,
a fraction of the sliver faces) and they rebuild when the base changes. Splines are still fine for a few defining
curves; keep their number and their role small.

## The method

1. **Start from a valid solid.** Open a *copy* of the part (`Sw.OpenFile` on a file in the work folder) or build the
   base first. Check: one solid, `Check3` without faults, volume known.
2. **Reference geometry first.**
   - A reference plane where the feature's profile is simple (offset from a default plane, through three points,
     or offset from a planar face).
   - Helper surfaces when the feature must start or stop on a freeform face: an offset of the body's faces, or a
     light loft / extruded surface that covers the whole profile.
3. **Sketch of lines and arcs on that plane**, points given in model coordinates and converted with the sketch
   transform (`Cad.SketchOn` + `Cad.Pen`). Several islands in one sketch are fine.
4. **Extrude or cut** with the right end condition:
   - through all (holes), blind (pockets of known depth),
   - **up to surface** (mark 1, end condition 4) - stop on a face of the body, a helper surface or a plane,
   - **from surface** (mark 32, start condition "surface") - start on a helper surface instead of the sketch plane,
   - up to body (7) when the end reference is a sheet body of several faces,
   - with draft if walls must lean (`dchk1`, `dang1`, `ddir1 = false` narrows).
5. **Check after every feature** (below). Flip direction once if the check says so; otherwise stop.
6. **Fillets and chamfers last**, edges found via their two faces; small radii first where fillets meet.
7. **Rebuild** (`ForceRebuild3`) and check the what's-wrong list; snapshot; save a copy.

## Finding faces and edges

- **Face by a point**: `Cad.FaceAt(body, point, tol)` - nearest face via `GetClosestPointOn`. Use a point well inside
  the face (not near an edge). Compute such points from your design data, not from the screen.
- **Edge by two faces**: `Cad.EdgesBetween(faceA, faceB)`. If more than one edge comes back (a face split by a hole),
  filter by edge midpoint or length.
- **Edges of one face inside a box**: loop over `face.GetEdges()`, keep those whose midpoint lies in the box.
- Before filleting, log each edge's length and the angle between its faces at a few points; edges with ~0 degrees
  (tangent faces) cannot be filleted and are refused without any error.
- Re-find faces and edges after every feature; handles from before may be stale.

## Selection marks for extrude / cut

| Input | Mark | How |
|---|---|---|
| profile sketch | 0 | `sketchFeature.Select2(false, 0)` |
| end reference ("up to") | 1 | face: `Entity.Select4`; plane: `Feature.Select2`; sheet body: `Body2.Select2` |
| start reference ("from") | 32 | same; start condition `swStartSurface` |
| direction reference | 16 | edge / plane / axis (not needed for a normal extrusion) |

`Cad.Extrude` with `ExtrudeSpec.UpTo` / `From` does this.

## Checks after each feature

| Check | How | Typical failure it catches |
|---|---|---|
| a feature exists, error 0 | `Cad.Finish` (tree diff, `GetErrorCode2`) | feature refused silently |
| still exactly one solid | `Cad.Bodies(m, 0).Length` | cut split the body; boss did not merge |
| volume change sign and size | before/after `Cad.SolidVolumeMm3` | wrong direction, cut removed nothing, boss outside the body |
| box | `Cad.TightBoxMm` | feature went through the outside |
| specific points | `Cad.FaceAt` distance, inside/outside tests | wall broken through, opening closed |
| wall thickness | distance from points of the new faces to the outer faces | thin spots |
| look | snapshot PNG (and a section view if needed) | everything numbers do not show |

## Failure modes seen

- **"From surface" refused** when the start surface did not cover the whole profile. Make the helper surface larger
  than the profile (one face that covers it all); an offset of several body faces did not work as a start.
- **"Up to body" with an offset of many faces ran through to the outside** at the creases between the offset faces.
  Use one smooth helper surface instead.
- **Cut through a freeform wall breaks out** where the wall is thinner than expected: check wall thickness points.
- **Fillet refused** at edges that end on tangent faces or earlier fillets; reorder, reduce the radius locally,
  or leave the edge out.
- **Inserted body (InsertPart3) does not update** after the source changed unless the source part is open when the
  target is opened and rebuilt.
- **Helper sheet bodies in the export**: delete them (`InsertDeleteBody2`) or select the solid before STEP export.

## Alternative: tool body + subtract

Build the volume to remove as its own body (bosses with `merge = false`, or a separate part inserted with
`InsertPart3`), then `InsertCombineFeature(SWBODYCUT)` with main body mark 1 and tools mark 2. Useful when the same
tool body is also needed elsewhere (e.g. as a flow or clearance volume). The subtraction itself is fast and exact;
combine **add** did not work by script.

## Iterating

- Keep a saved copy after each stable stage in the work folder; continue experiments from that copy instead of
  rebuilding everything (a fillet try then costs seconds, not minutes).
- Two passes are normal for fillets: build, find the real edges, write their points, build again with the fillets.
- Judge deviations from a reference model by function (fit, strength, printability, flow), not by equality for its
  own sake.
