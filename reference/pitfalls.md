# Pitfalls: crashes, silent failures, hangs

Everything here happened in real runs of an out-of-process C# client against SOLIDWORKS 2026/2027.
Read the section that matches your symptom; read all of it before the first surface or fillet job.

## Contents
1. [Crashes and dead sessions](#1-crashes-and-dead-sessions)
2. [Calls that lie (null / false although it worked, or the other way round)](#2-calls-that-lie)
3. [Hangs and dialogs](#3-hangs-and-dialogs)
4. [Memory](#4-memory)
5. [CommandInProgress](#5-commandinprogress)
6. [Selection traps](#6-selection-traps)
7. [View-dependent results](#7-view-dependent-results)
8. [Localized names](#8-localized-names)
9. [Units and directions](#9-units-and-directions)
10. [Export](#10-export)
11. [Known not to work by script](#11-known-not-to-work-by-script)
12. [Start, licence, launcher](#12-start-licence-launcher)
13. [Modelling habits that avoid trouble](#13-modelling-habits-that-avoid-trouble)

## 1. Crashes and dead sessions

- **After the first `COMException` make no further call.** `RPC_E_SERVERFAULT` (0x80010105) means an exception
  inside SOLIDWORKS; its state is unknown. In one case the next harmless call (`EnableFeatureTree = true`) failed
  with "RPC failed" and then "server unavailable" - SOLIDWORKS was gone. `Sw.Tm` sets `Sw.Dead` and refuses all
  further calls; do not catch and continue.
- `0x800706BE` / `0x800706BA` = the SOLIDWORKS process died or is unreachable. `run.ps1` notices and prints the last
  logged call (exit 20).
- **Boundary surface with single sketch segments selected crashed** (`InsertNetBlend2` after
  `ISketchSegment.Select4` on segments of closed 3D sketches, with the feature tree disabled). Selecting the whole
  sketch features worked. Never select individual segments of non-active sketches for features.
- **`IIntersectFeatureData.GetIntersections`**: first call returned nothing, the second (after a rebuild) threw a
  server fault and left the document unusable (it could not be closed any more). Do not use it; decide the regions
  at `PreIntersect2` time.
- A crash happened while a plane sketch was open after document units had been changed and a macro recording had
  been cancelled. Since then: never change units by API, never run while the macro recorder is or was active in
  the session, never start while a sketch is open (`swauto` refuses).
- **Never kill SOLIDWORKS** (unsaved user work, damaged settings). After a crash, ask the user before starting it again.
- A crash is not a reason to retry the same step: change something (order, radius, selection) or report it.

## 2. Calls that lie

| Call | What happens | Do this |
|---|---|---|
| `InsertNetBlend2`, `CreateFeature`, `FeatureCut4`, `InsertCombineFeature` ... | may return null although the feature exists | diff the feature tree (`Cad.Finish`) |
| `InsertLoftRefSurface2`, `InsertOffsetSurface`, `FeatureExtruRefSurface2`, `InsertFeatureReplaceFace`, `InsertFeatureShell` | return void | same |
| `CreateFeature(fillet)` on a tangent edge | null, no feature, **no error code** | measure edge angles first; tangent edges cannot take a fillet |
| `InsertFeatureChamfer` on an open concave edge chain | null, nothing else | use the closed loop or a drafted cut/boss |
| `SelectByID2("", "SURFACEBODY", x, y, z)` after `PreTrimSurface` | returns **false** but registers the pick | count the kept pieces afterwards (`SurfaceTrimFeatureData.GetPiecesToKeepCount`) |
| `InsertSewRefSurface(..., tryToFormSolid, ...)` | arguments ignored, definition shows defaults | set the flags on the feature data + `ModifyDefinition` |
| `InsertOffsetSurface` on a surface with small radii | feature without error, but faces folded / trimmed | compare face count with the source and measure distances |
| Feature with error code 0 | can still be geometrically wrong (wrong side, nothing removed) | check volume change, box, solid count |
| `ISketchPoint.SetCoords` | true in one sketch, false in another | delete and redraw the segments instead |
| `ForceRebuild3` | not bit-identical: volumes moved by up to a few mm3 on a large freeform part | compare with tolerances, compare rebuilt with rebuilt |

## 3. Hangs and dialogs

- A modal dialog (error message, "save changes?", rebuild error, licence notice) blocks the COM call that caused
  it - forever. The client's watchdog ends the run after `--watchdog` seconds (default 300, exit 3) and logs the
  hung call.
- Then run `scripts\dialogs.ps1` (read-only) and tell the user what the dialog says. **Do not click it by script.**
- Prevent dialogs: open files with `swOpenDocOptions_Silent`, save with `swSaveAsOptions_Silent`, close with
  `CloseDoc` only after saving what you need (no "save changes?" for copies saved with Copy), avoid rebuild error
  dialogs (`ShowFeatureErrorDialog`, untested here).
- A long call is not always hung: a big Intersect took over 5 minutes. Raise `--watchdog` for heavy jobs.

## 4. Memory

- SOLIDWORKS does **not** give memory back when a document closes. Only `ExitApp` returns it.
- One Intersect over about a dozen heavy loft surfaces once took 337 s and pushed sldworks to 34 GB private memory;
  system free commit fell to 2.5 GB. The machine was close to failing.
- Hence the gate: no build under 12 GB free commit (`memcheck.ps1`, enforced by `swauto` for modifying commands,
  and watched every second during the run; exit 4). `--maxswgb` additionally caps sldworks private bytes.
- After heavy runs: close own documents, then `exitidle` (only when no document is open) and let the user restart.
- Keep surfaces light (few profiles, few points). Build in small steps on a valid solid.
- Your own check scripts (mesh tools, point-in-solid tests) can eat memory too; run them under the same watch.

## 5. CommandInProgress

- `CommandInProgress = true` speeds up an out-of-process batch a lot. Restore the old value at the end
  (`Sw.Quiet`).
- When a run is ended by the watchdog, the restore never happens. Observed: after several such exits the flag
  behaved like a counter and SOLIDWORKS stayed in "command in progress" mode (UI sluggish, later runs odd).
  Fix: `swauto cipreset` (sets it to false).

## 6. Selection traps

- Re-selecting an item with append: `SelectByID2` toggles it off; `Select2`/`Select4` keep its old mark.
  Always clear first and select each input once.
- `SelectByID2(name, "SKETCH", 0,0,0, ...)` records a pick point; a **loft** with profiles selected that way was
  silently not created. `Feature.Select2(true, 1)` worked.
- `SelectByID2(name, "BODYFEATURE")` returned false for a loft surface feature; select its body (`"SURFACEBODY"`)
  or use `Feature.Select2`.
- `Feature.GetFaces()` of a sheet feature can return faces of a solid once a boss was built from that sheet:
  select the sheet body by name.
- Entities must come from the **active** document for `Select4`.
- Objects' own select methods are less reliable while a PropertyManager is open - another reason to refuse runs
  while a command is active.
- Sketch segments of a sketch under edit: select them by bare name (`"Line1"`, type `"SKETCHSEGMENT"`), not
  `"Line1@Sketch3"`. (Segment names are localized too - read them with `GetName()`.)

## 7. View-dependent results

- `SelectByID2` with coordinates for faces/edges is a screen pick: depends on view and zoom. Use geometric lookup
  instead (`Cad.FaceAt`, `Cad.EdgesBetween`) or `SelectByRay`.
- Trim surface: piece picks were ignored until the document had a current view: `ShowNamedView2("", 7)` +
  `ViewZoomtofit2()` on your own document before the picks. In a big job the `*Top` view registered all picks and
  isometric only one of three. Prefer **Intersect** (no picks, and it rebuilds more reliably than mutual trims or
  knit-after-trim).
- Do not turn graphics updates off when a step needs view picks or a snapshot.

## 8. Localized names

- Default planes, features and sketch segments carry translated names in non-English UIs. Never select by
  `"Front Plane"`, `"Sketch1"`, `"Line1"` as literals. Find planes by type and normal, name your own features,
  read segment names from the handles.
- Named views: use the view id (`swStandardViews_e`) with an empty name.
- Rebuild/what's-wrong texts and dialog texts are localized as well; rely on codes.

## 9. Units and directions

- API = metres and radians. A forgotten `/ 1000` makes a 40 m cube; SOLIDWORKS may accept it and take long.
- Extrude direction follows the sketch normal (boss) or its opposite (cut); a face sketch's normal points out of
  the body. Check volume/box after the feature and flip once.
- Offset surfaces: the side depends on the face normals; check a point and flip (`SurfaceOffsetFeatureData.Flip`).
- Cut with surface: check which side stayed (volume) and flip if needed.

## 10. Export

- STEP/STL write **only the selection** if something is selected. `ClearSelection2(true)` first (or select one body on
  purpose).
- The document must be active for neutral exports.
- With sheet bodies in the part the solid may come out as a shell entity: select the solid before export.
- Export options are system-wide and persistent: if you change them, restore them.
- Files saved by a newer major version (e.g. 2027) cannot be opened by an older one (2026). Exchange STEP when in doubt.
- Makers / education licences may watermark native files; neutral formats are not affected.

## 11. Known not to work by script

- End-tangent angles of 3D spline ends via spline handles: requested angles were not reproduced.
- Boundary surface tangency/curvature to neighbour faces via `SetNetBlendCurveData` or
  `IBoundaryBossFeatureData` + `ModifyDefinition`: no effect or a broken feature. Use a fill surface (edge mark 513)
  or a loft with an edge profile and start matching "tangent to faces".
- Combine **add** (`SWBODYADD`): no feature created, even for two boxes. Subtract works.
- Variable fillet through `CreateDefinition(swFmVarFillet)`: null. Use `FeatureFillet3`.
- Chamfer through `CreateDefinition(swFmChamfer)`: null. Use `InsertFeatureChamfer`.
- Ruled surface "tapered to vector": feature with error.
- `ISketchManager.IntersectCurves`: did nothing; `IModelDoc2.Sketch3DIntersections` (with an open 3D sketch and both
  faces selected) worked.
- Freeform feature: not scriptable by design.

## 12. Start, licence, launcher

- 3DEXPERIENCE-connected installs (e.g. Makers, "SOLIDWORKS Design"): the app shortcut starts a launcher first.
  After an update the shortcut sometimes opened only the 3DEXPERIENCE launcher; a platform login may be requested
  after a restart. **The user logs in.** `run.ps1 -Start` waits up to 180 s and lists the launcher/SOLIDWORKS
  windows so you can tell the user what is waiting.
- The Start-menu folder name contains the release (e.g. "... R2026x", "... R2027x"): find shortcuts by search, never
  hard-code the path.
- `ExitApp` on a connected install ends the session; the next start may ask for the login again - ask before exiting.

## 13. Modelling habits that avoid trouble

- **Build in small steps on a valid solid.** After every feature: one solid? volume change as expected? error code 0?
- **Fillets and chamfers last**, and in a sensible order (a fillet should end on a plain face, not on another
  fillet next to a tangent edge).
- **Find edges via their two faces**, faces via points. Log edge length and dihedral angle before filleting.
- **Simple geometry beats complex lofts**: plane sketches from lines and arcs with extrude/cut up to a surface give
  clean faces; spline lofts through many profiles give many faces, slivers and seams that later block fillets.
- The seam of a closed loft should sit where no fillet will run.
- Lofts through more than about 10 open profiles need guide curves through the profile ends; solid lofts need guide
  curves through corresponding vertices or the faces twist.
- Keep-points for Intersect regions must lie well inside the intended body, or a wrong cell is kept.
- One failing step: stop the build, fix, rebuild from scratch in a new document. Do not try parameter after
  parameter inside one document.
- After every run, **look at the snapshot**. A silhouette check (area where only one of old/new has material) finds
  notches and webs that deviation numbers miss.
