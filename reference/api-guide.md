# SOLIDWORKS API guide for script-built parts

Condensed working notes for an **out-of-process C# client** (this skill's `swauto.exe`). Written from experience
with SOLIDWORKS 2026/2027 and the public API help; method and enum names are the real ones, everything else is
in our own words. Marked **[tested]** = used successfully from an external client; **[untested]** = known from the
help only - look it up with `scripts\helpdoc.py` and try it on a throw-away part first.

Before you use a call that is not in this file or not marked tested: read its help page
(`python scripts\helpdoc.py IInterface~Member`) and check the signature of the installed interop
(`scripts\signature.ps1 Member`).

## Contents
1. [Clients and attaching](#1-clients-and-attaching)
2. [Units and coordinates](#2-units-and-coordinates)
3. [Session switches](#3-session-switches)
4. [Selection and marks](#4-selection-and-marks)
5. [Identifying entities](#5-identifying-entities)
6. [Sketches](#6-sketches)
7. [Reference planes](#7-reference-planes)
8. [Extrude boss / cut](#8-extrude-boss--cut)
9. [Revolve](#9-revolve)
10. [Fillets and chamfers](#10-fillets-and-chamfers)
11. [Shell and thicken](#11-shell-and-thicken)
12. [Surfaces](#12-surfaces)
13. [Bodies: combine, insert, move, delete](#13-bodies-combine-insert-move-delete)
14. [Changing features afterwards](#14-changing-features-afterwards)
15. [Rebuild and errors](#15-rebuild-and-errors)
16. [Measuring and checking](#16-measuring-and-checking)
17. [Export and import](#17-export-and-import)

---

## 1. Clients and attaching

- Three ways to program SOLIDWORKS: macros (VBA, or VSTA .NET compiled to a DLL), add-ins (DLL loaded in the
  process, needs registration), and standalone programs that talk COM from another process. This skill uses the
  last kind: nothing is installed, and a crash of SOLIDWORKS does not take the client's log with it.
- Attach to the running session [tested]:
  ```csharp
  SldWorks app = (SldWorks)Marshal.GetActiveObject("SldWorks.Application");
  ```
  The ProgID without version number resolves to the installed release (2026 registers `SldWorks.Application.34`,
  2027 `SldWorks.Application.35`). Do **not** use `new SldWorks()` / `Activator.CreateInstance` to "attach": it
  may start a second, invisible session without add-ins, and `ExitApp` on that object ends whatever you got.
- Attaching fails when the client and SOLIDWORKS run with different elevation (one "as administrator").
- Mark `Main` with `[STAThread]` and make every call from that one thread. Register an OLE message filter so that
  "call rejected by callee" (SOLIDWORKS busy) is retried instead of thrown - `Main.cs` does this.
- `ISldWorks.StartupProcessCompleted` (property) tells whether start-up incl. add-ins is finished; check it before
  the first modelling call after a start.
- `ISldWorks.GetRunningCommandInfo(out id, out pmTitle, out uiActive)`: a non-zero id or `uiActive` means a command
  or PropertyManager is open - do not start a build then.
- Use the newest numbered variant of a method (`Select4`, not `Select`), and the non-`I` variants from .NET
  (`GetFaces()` returns `object[]`; `IGetFaces` is meant for C++).
- PowerShell late binding (`$app.RevisionNumber()`) failed against 2027 with `TYPE_E_ELEMENTNOTFOUND`; compiled C#
  against the interop assemblies works. Python is not needed.

## 2. Units and coordinates

- The API always uses **metres, radians, kilograms** - independent of the document's unit settings. Convert in one
  place (`Sw.M(mm)`, `Sw.ToMm`). Do not change document units by API (it appeared in a crash path and is not needed).
- Volumes from `IBody2.GetMassProperties(1.0)` are m^3 (index 3), areas m^2 (index 4); multiply by 1e9 / 1e6 for mm.
- 2D sketch entities take **sketch coordinates**. Convert a model point with the sketch's
  `ModelToSketchTransform` [tested]:
  ```csharp
  MathUtility mu = (MathUtility)app.GetMathUtility();
  MathTransform toSketch = sketch.ModelToSketchTransform;
  double[] s = (double[])((MathPoint)((MathPoint)mu.CreatePoint(new double[]{x, y, z})).MultiplyTransform(toSketch)).ArrayData;
  // s[0], s[1] = sketch x/y; s[2] = distance from the sketch plane (should be ~0)
  ```
  The sketch normal in model space is `(0,0,1)` pushed through `toSketch.Inverse()` as a `MathVector`.
- Default template planes: Front (normal Z), Top (normal Y), Right (normal X). Their names are translated in
  localized UIs; find them by type `RefPlane` and normal (`Cad.StandardPlane`).

## 3. Session switches

| Switch | Use | Notes |
|---|---|---|
| `ISldWorks.CommandInProgress = true` | big speed-up for out-of-process batches | restore in `finally`; after a watchdog exit it can stay set - `cipreset` |
| `ISketchManager.AddToDB = true` | entities go straight into the sketch: no snapping, exact coordinates | restore afterwards |
| `ISketchManager.DisplayWhenAdded = false` | no redraw per entity | persists after the program ends - restore |
| `IModelView.EnableGraphicsUpdate = false` | fewer redraws | optional; restore; leave it on when you need view-dependent picks or a snapshot |
| `IModelDoc2.ShowFeatureErrorDialog` | rebuild error dialogs off for unattended runs | [untested] restore |
| `IFeatureManager.EnableFeatureTree` | - | **do not touch** (crash path) |

`Sw.Quiet` handles `CommandInProgress`, `AddToDB` and `DisplayWhenAdded`.

## 4. Selection and marks

Most feature calls read their inputs from the **selection list**. Each selected item carries an integer
**mark**; the feature's help page says which mark means what (profile, guide, start face, end face ...).

Selection methods:

| Method | Use |
|---|---|
| `IEntity.Select4(append, SelectData)` | a face / edge / vertex handle; mark via `SelectData.Mark` [tested] |
| `IFeature.Select2(append, mark)` | a whole feature: sketch, plane, surface feature [tested] |
| `IBody2.Select2(append, SelectData)` | a body (combine, single-body export) [tested] |
| `IModelDocExtension.SelectByID2(name, type, x, y, z, append, mark, null, 0)` | by name and type string (`"PLANE"`, `"SKETCH"`, `"SURFACEBODY"`, `"SOLIDBODY"`, `"SKETCHSEGMENT"` ...) [tested]. With coordinates it becomes a screen pick - view dependent |
| `IModelDocExtension.SelectByRay(...)` | first face/edge hit by a ray; view independent [untested] |
| `IModelDocExtension.MultiSelect2(objects, append, SelectData)` | many objects, one mark; returns the count - compare it |

```csharp
SelectionMgr sm = (SelectionMgr)m.SelectionManager;
SelectData sd = (SelectData)sm.CreateSelectData();
sd.Mark = 1;
bool ok = ((Entity)edge).Select4(true, sd);
```

Rules [tested]:
- `ClearSelection2(true)` before you build a feature's selection; select each item exactly once.
  `SelectByID2` with append toggles an item that is already selected; re-selecting with `Select2/Select4`
  keeps the old mark.
- Read back what is selected before the call (`GetSelectedObjectCount2(-1)`, `GetSelectedObjectType3(i, -1)`,
  `GetSelectedObjectMark(i)`; 1-based) - `Sw.ShowSelection` logs it.
- Clear the selection after the call too; a leftover selection changes the next export.

Marks used in this guide (from the feature pages, confirmed where tested):

| Feature | Marks |
|---|---|
| Extrude / cut | sketch 0; end reference ("up to") 1; start reference ("from surface") 32; direction reference 16 |
| Loft (solid or surface) | profiles 1 (in order), guide curves 2, centerline 4 |
| Constant fillet | edges / faces / features 1 |
| Face fillet | face set 1 -> 2, face set 2 -> 4, hold lines 8 |
| Full-round fillet | side set 1 -> 2, centre set 512, side set 2 -> 4 |
| Variable fillet (`FeatureFillet3`) | edges 1, control points (sketch points) 256 |
| Fill surface | boundary 1, boundary with contact 257, with tangency 513, constraint curves 4 |
| Boundary surface (`InsertNetBlend2`) | direction 1: 8193, 16385, 24577 ...; direction 2: 8194, 16386 ... (pattern 8192*k + dir) |
| Combine | main body 1, tool bodies 2 |
| Mirror | features 1, mirror plane 2, faces 128, bodies 256 |
| Replace face | faces to replace 1, new surface 2 |
| Ruled surface | edge 4 (or 6 for the other side) |

## 5. Identifying entities

- **Keep the handles you create.** Sketch calls return `SketchSegment`; `segment.GetSketch()` cast to `Feature`
  gives the sketch feature [tested]. Name every feature right away (`feature.Name = "CUT_HOLE"`) and find it later
  with `IPartDoc.FeatureByName(name)`.
- **New features by diffing the tree:** record all names (`FirstFeature` / `GetNextFeature`) before the call,
  compare after. Many feature calls return `null` or are `void` although they created the feature (`Cad.Finish`).
- **Faces by a point:** loop over `body.GetFaces()`, `face.GetClosestPointOn(x, y, z)` (returns x, y, z, u, v),
  keep the nearest; accept only within a small tolerance (`Cad.FaceAt`).
- **Edges by their two faces:** `edge.GetTwoAdjacentFaces2()`; compare with `Face2.IsSame` (`Cad.EdgesBetween`).
  This works after any rebuild and in every view.
- **Bodies:** `IPartDoc.GetBodies2(0 solid | 1 sheet, visibleOnly)`. A body takes the name of the feature that
  made or last changed it; look it up again after each feature.
- Names for faces/edges stored in the part: `IPartDoc.SetEntityName(entity, name)` / `GetEntityByName(name, type)`
  [tested]. Persistent IDs across sessions: `IModelDocExtension.GetPersistReference3` /
  `GetObjectByPersistReference3` [untested].
- Face/edge pointers may become invalid after a rebuild or a later feature: find them again instead of keeping them.

## 6. Sketches

### 2D sketch on a plane or planar face [tested]
```csharp
m.ClearSelection2(true);
planeFeature.Select2(false, 0);                 // or ((Entity)planarFace).Select4(false, sd)
m.SketchManager.InsertSketch(true);             // opens the sketch
Sketch sk = m.SketchManager.ActiveSketch;       // null -> it did not open
// CreateLine / CreateCircleByRadius / CreateArc / CreateCenterRectangle / CreateSpline2 in sketch coordinates, z = 0
m.SketchManager.InsertSketch(true);             // closes it
Feature f = (Feature)lastSegment.GetSketch();
```
- `CreateArc(xc, yc, 0, x1, y1, 0, x2, y2, 0, dir)`: dir +1 counter-clockwise, -1 clockwise in sketch coordinates.
  Decide it from a point on the wanted side (`Cad.Pen.Arc`).
- One sketch can hold several closed loops; nested loops extrude as rings [tested].
- With `AddToDB = true` lines with coincident end points are merged into closed contours.
- Check `ActiveSketch` before (must be null) and after each sketch block.

### 3D sketch and splines [tested]
```csharp
m.SketchManager.Insert3DSketch(true);                          // open
SketchSegment s = m.SketchManager.CreateSpline2(xyzFlat, true); // double[] x0,y0,z0,x1,... in metres; natural ends
m.SketchManager.Insert3DSketch(true);                          // close
```
- `CreateSpline2` is marked obsolete in favour of `CreateSpline3` (on-surface splines) but works for free 3D splines.
- One spline per 3D sketch keeps later selection simple (select the whole sketch feature).
- `CreatePoint(x, y, z)` in a 3D sketch gives `SketchPoint` handles, e.g. for a plane through 3 points.
- Setting exact end tangent directions of a 3D spline through spline handles did **not** reproduce the requested
  angles; add fit points near the ends or use a tangency condition of the surface feature instead.

### Editing a sketch in place [tested]
`sketchFeature.Select2(false, 0)`, `m.EditSketch()`, change entities, close with `Insert3DSketch(true)` /
`InsertSketch(true)`, then `ForceRebuild3`. `ISketchPoint.SetCoords` worked only sometimes; the reliable way
was: select every segment by its name (`SelectByID2(seg.GetName(), "SKETCHSEGMENT", 0,0,0, true, 0, null, 0)`),
`EditDelete()`, draw the new geometry. Dependent features keep their references to the sketch feature.

## 7. Reference planes

- Offset from a plane or planar face [tested]: select it (mark 0), `fm.InsertRefPlane(8 /*distance*/, d, 0, 0, 0, 0)`.
- Through three points [tested]: three sketch points selected with marks 0, 1, 2,
  `fm.InsertRefPlane(4, 0, 4, 0, 4, 0)` (coincident x3). Reference-free alternative: `m.CreatePlaneFixed2(p1, p2, p3, true)`.
- Constraint values come from `swRefPlaneReferenceConstraints_e` (look them up; the numbers above are coincident = 4,
  distance = 8).
- `IRefPlane.CornerPoints` returns 12 numbers (four corners) as `object[]`; normal = cross(c1 - c0, c3 - c0).
- Change the distance later: `RefPlaneFeatureData` -> `AccessSelections` -> `Distance` -> `ModifyDefinition`;
  everything built on the plane follows on rebuild [tested].

## 8. Extrude boss / cut

Signatures (interop of 2026/2027):
```
Feature IFeatureManager.FeatureExtrusion3(sd, flip, dir, t1, t2, d1, d2, dchk1, dchk2, ddir1, ddir2, dang1, dang2,
        offsetReverse1, offsetReverse2, translateSurface1, translateSurface2, merge, useFeatScope, useAutoSelect,
        t0, startOffset, flipStartOffset)
Feature IFeatureManager.FeatureCut4(sd, flip, dir, t1, t2, d1, d2, dchk1, dchk2, ddir1, ddir2, dang1, dang2,
        offsetReverse1, offsetReverse2, translateSurface1, translateSurface2, normalCut, useFeatScope, useAutoSelect,
        assemblyFeatureScope, autoSelectComponents, propagateFeatureToParts, t0, startOffset, flipStartOffset, optimizeGeometry)
```
- `sd = true` single direction; `dir` flips direction 1. A boss goes along the sketch normal by default, a cut
  against it. Because that depends on how the plane/face is oriented, **check the result and flip once**
  (`Cad.FlipExtrude`: `ExtrudeFeatureData2.ReverseDirection` + `ModifyDefinition`) [tested].
- End conditions `swEndConditions_e`: blind 0, through all 1, up to next 2, up to vertex 3, up to surface 4, offset
  from surface 5, mid plane 6, up to body 7, through all both 9.
- **Up to surface** [tested]: select the target face, a reference plane or a sheet body's face with **mark 1**,
  `t1 = 4`. With a sheet body of several faces use "up to body" (7) and select the body.
- **From surface** [tested]: start reference with **mark 32**, `t0 = swStartSurface` (`swStartConditions_e`).
  The start face must cover the **whole** sketch profile when projected, otherwise the feature is refused.
- Draft: `dchk1 = true`, `dang1` in radians; `ddir1 = false` narrows the profile along the extrusion direction [tested].
- The first extrusion of a part reports type `Extrusion`, later ones `ICE` (boss) / `Cut` - do not rely on the type name.
- Expected volume change of a blind extrusion: area x depth. Check it.

```csharp
Cad.ExtrudeSpec s = new Cad.ExtrudeSpec();
s.Cut = true; s.EndCondition = (int)swEndConditions_e.swEndCondUpToSurface; s.UpTo = targetFace;
Feature f = Cad.Extrude(m, sketch, s, "CUT_POCKET");
```

## 9. Revolve

`IFeatureManager.FeatureRevolve2(singleDir, isSolid, isThin, isCut, reverseDir, bothDirUpToSame, dir1Type,
dir2Type, angle1, angle2, offsetReverse1, offsetReverse2, offsetDist1, offsetDist2, thinType, thin1, thin2,
merge, useFeatScope, useAutoSelect)` with the sketch selected; the axis is a centerline in the sketch or a selected
axis (see the help page for the axis mark). [untested by the author] - read the help page first; angles in radians.

## 10. Fillets and chamfers

**Constant radius, face fillet, full round: feature-data route** (`FeatureFillet3` is obsolete for these) [tested]:
```csharp
// edges selected with mark 1 (constant) - or face sets with marks 2 / 4 (face fillet)
SimpleFilletFeatureData2 d = (SimpleFilletFeatureData2)fm.CreateDefinition((int)swFeatureNameID_e.swFmFillet);
d.Initialize((int)swSimpleFilletType_e.swConstRadiusFillet);   // swFaceFillet, swFullRoundFillet
d.ConicTypeForCrossSectionProfile = (int)swFeatureFilletProfileType_e.swFeatureFilletCircular;
d.DefaultRadius = 0.001;                                          // metres
d.OverflowType = (int)swFilletOverFlowType_e.swFilletOverFlowType_Default;
d.PropagateToTangentFaces = true;
Feature f = fm.CreateFeature(d);                                  // may be null on failure - diff the tree
```
- Find the edges as the shared edge of two faces; log each edge's length and dihedral angle before the call.
- **Edges between tangent faces cannot be filleted and are refused silently** (null, no feature, no error).
- A fillet that ends on an earlier fillet face next to a tangent edge may be refused; fillet such edges first,
  or order the fillets so that each ends on a plain wall.
- Change a radius: `GetDefinition` -> `AccessSelections(m, null)` -> `DefaultRadius` -> `ModifyDefinition(d, m, null)` [tested].
  Between `AccessSelections` and `ModifyDefinition` the model is rolled back to before the feature.
- **Variable radius** [tested]: `CreateDefinition(swFmVarFillet)` returned null out of process; `FeatureFillet3` works:
  edges mark 1, `FeatureFillet3(0, r1, r2, 0, swFeatureFilletType_VariableRadius, 0, 0, radiiPerVertex, dist2,
  rhoZeros, setBacks, pointRadii, pointDist2, pointRho)`. The vertex arrays need exactly one value per **distinct**
  vertex of the selected edges (a closed loop of two edges has two vertices); a wrong count fails instantly.
  Control-point radii (one array entry per point, equally spaced along each edge) were sometimes ignored on create;
  set them afterwards through `VariableFilletFeatureData2.SetControlPointRadiusAtIndex` + `ModifyDefinition`.
- **Chamfer**: `fm.InsertFeatureChamfer(options, swChamferType_e, width, angle, otherDist, 0, 0, 0)` with edges
  selected. A concave chamfer on an *open* chain of edges was refused silently while the closed loop worked; a
  45-degree drafted cut or boss from a sketch is a dependable replacement.

## 11. Shell and thicken

- Shell [tested, simple case]: select the faces to remove, `m.InsertFeatureShell(thickness, outward)`
  (void - find the feature in the tree). Multi-thickness shells use the feature-data route [untested].
- Thicken a surface [tested]: select the surface feature with `Feature.Select2(false, 1)`,
  `fm.FeatureBossThicken(thickness, 0 side1 | 1 side2 | 2 both, 0, fillVolume, merge, useFeatScope, useAutoSelect)`.
  With `fillVolume = true` a closed surface becomes a solid (other arguments ignored).
  `FeatureCutThicken` is the cutting variant. Selecting the body by `SelectByID2(..., "SURFACEBODY")` gave null here.

## 12. Surfaces

All [tested] unless noted. Surface features often return `void` -> find them in the tree; type names seen:
`BlendRefSurface` (loft), `ExtruRefSurface`, `TrimRefSurface`, `ExtendRefSurface`, `OffsetRefSurface`,
`RuledSrfFromEdge`, `PlanarSurface`, `SewRefSurface` (knit), `Sculpt` (intersect), `SurfCut`, `DelFace`,
`ReplaceFace`, `NetBlend` (boundary) - confirm with `GetTypeName2()` for anything else.

| Feature | Call | Notes |
|---|---|---|
| Loft surface | `m.InsertLoftRefSurface2(closed, keepTangency, forceNonRational, 1.0, startMatch, endMatch)` | profiles **`Feature.Select2(true, 1)`** in order, guides mark 2. Start/end match 3 = tangent to faces adjacent to an edge profile |
| Solid loft | `fm.InsertProtrusionBlend2(...18 args...)`, cut: `fm.InsertCutBlend(...)` | without guides the vertex correspondence between profiles can twist; guide curves through corresponding vertices fix it |
| Boundary surface | `fm.InsertNetBlend2(...)` after `SetNetBlendCurveData` per curve and `SetNetBlendDirectionData` per direction | select whole sketch features (marks 8192*k+dir); tangency to neighbour faces could not be set by script |
| Fill surface | `fm.InsertFillSurface2(resolution, options, boundaries, contactTypes, faces, constraints)` | boundary edges of real faces give tangency (mark 513); options bit 2 tries to form a solid |
| Extruded surface | `fm.FeatureExtruRefSurface2(...)` | from a 2D or 3D sketch; for a 3D sketch select a plane with mark 16 as direction |
| Planar surface | `m.InsertPlanarRefSurface()` | closed planar sketch or closed planar edge loop with mark 1; returns bool |
| Offset surface | `m.InsertOffsetSurface(distance, reverse)` | faces mark 0; 0 = copy. No error when the offset folds: compare face count and distances |
| Ruled surface | `fm.InsertRuledSurfaceFromEdge2(type, ...)` | tangent/normal work; "tapered to vector" failed |
| Trim | `fm.PreTrimSurface(mutual, true, false, removePicked)` -> picks -> optional `fm.SolidForTrim = true` -> `fm.PostTrimSurface(true)` | see pitfalls: tools by name, picks as `SelectByID2("", "SURFACEBODY", x, y, z, ...)` that return false but register; needs a current view |
| Intersect | `object[] regions = fm.PreIntersect2(false, 0)`; `fm.PostIntersect(excludeFlags, merge, consume)` | select solids, sheets and planes (mark 0) first; decide per region with test points; **more robust than mutual trims** |
| Knit | `fm.InsertSewRefSurface(gapFilter, tryToFormSolid, merge, tol, maxGap)` | sheets mark 1. The flags were ignored on create: set `SurfaceKnitFeatureData.UseTryToFormSolid` / `KnitTolerance` and `ModifyDefinition`. Tolerance 1e-7..1e-4 m |
| Cut with surface | `fm.InsertCutSurface(flip, -1, false, true, null, out err)` | surface or plane mark 0; the sheet must pass through the whole body; flip if the wrong side stays |
| Delete face | `m.Extension.InsertDeleteFace(0 delete | 1 patch | 2 fill | 3 fill tangent)` | faces mark 0 |
| Replace face | `m.InsertFeatureReplaceFace()` | faces mark 1, new surface mark 2 |
| Extend | `m.InsertExtendSurface(linear, endCond, distance)` | edges/faces selected |
| Face fillet between two sheets | feature-data fillet, `swFaceFillet`, sets 2 / 4 | trims and joins both sheets in one feature |

Surface evaluation without UI: `ISurface.EvaluateAtPoint(x, y, z)` returns normal, principal directions and
curvatures; the face normal is the surface normal unless `IFace2.FaceInSurfaceSense()` is true.

## 13. Bodies: combine, insert, move, delete

- Combine [tested for subtract]: select main body (`Body2.Select2`, mark 1) and tools (mark 2),
  `fm.InsertCombineFeature((int)swBodyOperationType_e.SWBODYCUT, null, new object[0])`. Add (`SWBODYADD`) created
  no feature in tests; merge bodies with `merge = true` on the creating feature instead.
- Keep a tool body separate: create it with `merge = false`.
- Insert another part as a body: `IPartDoc.InsertPart3(file, swInsertPartImportSolids | swInsertPartDontZoomAll, "")`
  [tested]. The inserted body follows changes of the source only if the source part is open when the target
  is opened and rebuilt.
- Move/copy: `fm.InsertMoveCopyBody2(...)` (body mark 1) [untested]. Delete/keep bodies: `fm.InsertDeleteBody2(keep)`
  with the bodies selected [tested].
- Mirror: `fm.InsertMirrorFeature2(mirrorBody, geometryPattern, merge, knit, scope)` [untested].

## 14. Changing features afterwards

Pattern for every feature type [tested for extrude, fillet, plane, offset, knit, surface cut]:
```csharp
ExtrudeFeatureData2 d = (ExtrudeFeatureData2)feature.GetDefinition();
d.AccessSelections(m, null);          // needed before changing; rolls the model back to before the feature
d.ReverseDirection = !d.ReverseDirection;
bool ok = feature.ModifyDefinition(d, m, null);   // releases the access; then check error code and geometry
```
If you only read a definition, call `ReleaseSelectionAccess()` (or do not call `AccessSelections` at all).
Suppress / unsuppress: `feature.SetSuppression2(0 suppress | 1 unsuppress, 2 all configurations, null)` + rebuild.

## 15. Rebuild and errors

- `m.EditRebuild3()` rebuilds what needs it; `m.ForceRebuild3(false)` rebuilds everything (use it before final
  checks and exports). Both return bool.
- Per feature: `feature.GetErrorCode2(out bool isWarning)` -> `swFeatureError_e` (0 = fine).
- Whole document: `m.Extension.GetWhatsWrongCount()`, `GetWhatsWrong(out features, out codes, out warnings)`.
- A null return is not an error report and a non-null return is not success. Check the tree, the error code and
  the geometry.
- File calls report through `ref int errors, ref int warnings` bit masks (`swFileLoadError_e`,
  `swFileSaveError_e`, `swFileSaveWarning_e`).

## 16. Measuring and checking

- Per body [tested]: `double[] mp = (double[])body.GetMassProperties(1.0)` -> solid: centre x/y/z, volume, area, ...;
  sheet bodies: area = sum of `face.GetArea()`.
- Tight box: `body.GetExtremePoint(dx, dy, dz, out x, out y, out z)` for the six axis directions (`Cad.TightBoxMm`);
  `GetBodyBox()` may be larger than the body.
- Validity: `body.Check3` -> `IFaultEntity` (`Count` = faults); `body.Diagnose()` for gaps.
- Counts: `body.GetFaceCount()`, `GetEdgeCount()`; per feature `feature.GetFaces()`.
- Edge angle (tangent or sharp): sample a point of the edge, `GetClosestPointOn` on both adjacent faces,
  normals from `EvaluateAtPoint`, sign by `FaceInSurfaceSense`.
- Point inside a solid: nearest face and its outward normal (see `Inside` patterns); keep test points away from edges.
- Document-wide mass properties: `m.Extension.CreateMassProperty2()` [untested here].

## 17. Export and import

- Export a copy [tested]: make the document active (`ActivateDoc3`), `ClearSelection2(true)`, then
  ```csharp
  int err = 0, warn = 0;
  bool ok = m.Extension.SaveAs3(@"...\part.step", (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
      (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy), null, null, ref err, ref warn);
  ```
  The extension decides the format: `.step/.stp`, `.stl`, `.x_t/.x_b`, `.igs`, `.sldprt` (copy). Overwrites
  silently. Check that the file exists and has a size.
- **If anything is selected, STEP/STL contain only the selection.** Use that on purpose to export one body:
  select it with `Body2.Select2(false, mark 0)` [tested].
- A part that also holds sheet bodies may export its solid as a plain shell: select the solid before exporting.
- Export options (STEP AP203/214, STL resolution, Parasolid version) are **system** options
  (`SetUserPreferenceIntegerValue`) and persist across sessions - read and restore them if you change them.
- `SaveAs3` with Silent+Copy writes local files even on 3DEXPERIENCE-connected installs; the document stays
  unsaved under its old name.
- Open a SOLIDWORKS file: `app.OpenDoc6(path, swDocPART, swOpenDocOptions_Silent | swOpenDocOptions_ReadOnly, "", ref err, ref warn)`.
  Read-only + silent for anything that is not yours.
- Import a neutral file into a new document: `app.LoadFile4(path, "r", importData, ref err)` (`GetImportFileData`
  first) [tested with STEP]. To get the body into an existing part: `Body2.Copy()` from the imported document and
  `IPartDoc.CreateFeatureFromBody3(copy, false, 0)`, or save the import and `InsertPart3` it.
- Images: `m.SaveBMP(path.bmp, width, height)` saves the current view (size <= 0 = window size); set the view with
  `ShowNamedView2("", (int)swStandardViews_e.swIsometricView)` (by id, not by localized name) and `ViewZoomtofit2()`.
