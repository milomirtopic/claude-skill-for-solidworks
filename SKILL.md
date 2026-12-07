---
name: solidworks-api-automation
description: Drive a running SOLIDWORKS on Windows through its COM API from compiled C# (out-of-process client with logging, watchdog, memory gate and protection of the user's open documents). Use this skill whenever the user mentions SolidWorks / SOLIDWORKS, SLDPRT / SLDASM files, the SW API or a SolidWorks macro, wants a part built or modified by script, wants features (sketch, extrude, cut, fillet, loft, surfaces, knit, shell) created programmatically, wants STEP / STL / Parasolid exported from SolidWorks, wants a SolidWorks model measured or inspected (volume, bounding box, feature tree, rebuild errors), or wants a screenshot of a model - even if they do not say "API" or "automation".
---

# SOLIDWORKS API automation

This skill lets you build, change, measure and export SOLIDWORKS parts by writing small C# task files that run
**outside** SOLIDWORKS and talk to it through COM. A compiled client (`swauto.exe`) supplies the plumbing:
attach, a breadcrumb log line before every API call, timing, a watchdog for hung calls, a memory gate, and a
guard that keeps the user's own documents untouched. You add commands by writing a `.cs` file with one
`[SwCommand]` method and compiling it together with the sources.

`<skill>` below means the folder of this file. Scripts are PowerShell 5.1; call them as
`powershell -NoProfile -ExecutionPolicy Bypass -File "<skill>\scripts\<name>.ps1" ...`.

## Safety rules (read before the first call)

These come from real crashes and lost sessions. Each rule has its reason; keep both in mind.

1. **The user's open documents are theirs.** Run `selftest` or `docs` first and list what is open. Never
   close, save, rebuild or modify a document the tool did not create; never "clean up" by closing everything.
   *Why:* the user may have unsaved work, and SOLIDWORKS offers no undo for an API close without saving.
   The tool records the titles that were open at start and `Sw.CloseOwn` refuses to close them.
2. **Memory gate before every build.** No modifying run below 12 GB free system commit
   (`scripts\memcheck.ps1`, also enforced by `swauto.exe` for `Modifies` commands and watched during the run).
   *Why:* single surface/boolean features can take many GB; SOLIDWORKS keeps memory after documents close and
   only returns it on exit; when commit runs out the whole desktop becomes unstable.
3. **Check the version and the session first** (`selftest`): revision number, start-up completed, no command or
   PropertyManager open, `CommandInProgress` false, default part template set.
   *Why:* builds during an open PropertyManager or sketch edit behave differently or crash; files saved by a
   newer major version cannot be opened by an older one.
4. **Attach, do not start silently.** The client only attaches (`Marshal.GetActiveObject("SldWorks.Application")`).
   Starting is done by `run.ps1 -Start` the way a user would (Start-menu shortcut), and only when the user agreed.
   *Why:* creating the COM object can spawn an invisible extra session without add-ins; 3DEXPERIENCE-connected
   installs need their launcher.
5. **Never type a password, never click a login, never kill SOLIDWORKS.** If a login, licence or launcher window
   appears (`scripts\dialogs.ps1` lists them read-only), stop and ask the user. To free memory, use `exitidle`
   (graceful exit, only when no document is open) - and only with the user's consent.
6. **The user must not click in SOLIDWORKS while a run is active.** Say so before a build. *Why:* user input
   changes the selection list and the active document under the script; picks and features then go wrong.
7. **After a COMException, stop.** The client sets `Sw.Dead` and refuses every further call; do not retry in the
   same process. *Why:* after an RPC server fault the next calls have killed SOLIDWORKS.
8. **Look up every API call you have not used before** in the official help before writing code:
   `python "<skill>\scripts\helpdoc.py" IFeatureManager~FeatureCut4` (and `scripts\signature.ps1 FeatureCut4` for
   the exact .NET signature of the installed version). *Why:* parameter order, selection marks and units are easy
   to guess wrong, many calls fail silently, and reading the page first has repeatedly saved hours.
9. **Save only into the work folder** (or an explicit `--out` folder). Never overwrite user files.
10. **Do not use the macro recorder in the same session** while scripts run (crash risk).

## Setup (once per machine)

See `SETUP.md` for details and troubleshooting. Short version:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "<skill>\scripts\build.ps1"        # finds SOLIDWORKS, compiles swauto.exe
powershell -NoProfile -ExecutionPolicy Bypass -File "<skill>\scripts\run.ps1" selftest # read-only
```

Output: `%LOCALAPPDATA%\solidworks-api-automation\bin\swauto.exe`, work folder
`%LOCALAPPDATA%\solidworks-api-automation\work` (logs in `work\log`). Override with `--workdir <dir>` or the
environment variable `SWAUTO_WORKDIR`. The in-box compiler is **C# 5**: no `$"..."`, no `?.`, no `nameof`,
no expression-bodied members, no auto-property initializers.

## Built-in commands

| Command | Kind | What it does |
|---|---|---|
| `selftest` | read | attach, revision, ProgID, interop version, open documents, template, memory gate |
| `docs` | read | list open documents (title, type, path, unsaved flag) |
| `inspect [--doc t] [--json f]` | read | feature tree with errors, what's wrong, bodies, faces/edges, box, volume, area |
| `snapshot [--doc t] [--view iso] [--out f.png]` | view | PNG of the view; own docs are set to the view and zoomed; user docs only if active, view kept by default |
| `export --doc t \| --file p --format step,stl,x_t,igs,sldprt` | modifies | copy export (Silent+Copy) after clearing the selection; `--file` opens read-only and closes again |
| `example-cube` | modifies | full chain demo: cube, hole on a face, fillets via faces, checks, snapshot, SLDPRT+STEP |
| `closeown` | session | close without saving the documents whose file lies in the work folder |
| `exitidle` | session | `ExitApp` only if no document is open |
| `cipreset` | session | `CommandInProgress = false` after a watchdog exit |

Global options: `--workdir`, `--out`, `--watchdog <s>` (default 300), `--mingb <GB>` (default 12),
`--maxswgb <GB>` (optional cap for sldworks private bytes). Exit codes: 0 ok, 1 failed, 2 usage,
3 watchdog (probably a modal dialog), 4 memory gate/guard, 5 session busy; `run.ps1` adds 10 not running,
11 no attach, 20 SOLIDWORKS crashed.

## Workflow for a modelling task

1. **Selftest** (`run.ps1 selftest`). Report version and open documents to the user; agree what will be
   created and where it will be saved. Tell the user not to click in SOLIDWORKS during runs.
2. **Plan in small steps** on a valid solid: base body first, then features on it, fillets/chamfers last.
   Write the plan as a list of features with their inputs (plane/face, sketch, end condition, expected volume
   change). For modifying an existing body read `reference/feature-on-body.md`.
3. **Look up every new API call** (`helpdoc.py`, `signature.ps1`); check `reference/api-guide.md` and
   `reference/pitfalls.md` for the selection marks and known traps of that feature.
4. **Write one task file** (copy `scripts\templates\TaskTemplate.cs` into the work folder, e.g.
   `work\tasks\Bracket.cs`; one `[SwCommand("bracket", "...", Modifies = true)]` method). Use the `Cad` helpers
   (`scripts\src\Model.cs`): `SketchOn`, `Extrude`, `FlipExtrude`, `FilletEdges`, `FaceAt`, `EdgesBetween`,
   `Bodies`, `SolidVolumeMm3`, `TightBoxMm`, `Rebuild`. Lengths in mm in your code.
5. **Build:** `build.ps1 -Extra <work>\tasks\Bracket.cs`. Fix compile errors (C# 5!).
6. **Memory check, then run:** `memcheck.ps1`; `run.ps1 bracket`. One process per run.
7. **Inspect the result:** read the log (every call with time and result), `inspect`, and the snapshot PNG -
   **open the PNG and look at it** (Read tool). Numbers alone have missed gross defects (a wrong side, a web
   that closed an opening, a notch from a fillet).
8. **Next step** only when this one is right. If a step fails, change one thing and rerun the whole task in a
   new document; do not loop over parameters inside one document.

Checks that belong into every step: solid body count, volume change with the right sign and size, bounding
box, `GetErrorCode2` of the new feature, what's-wrong list after a rebuild, and for fillets the number of
selected edges. Find the result feature by diffing the feature tree: many calls return `null` (or `void`)
although they created the feature.

## Writing a task file (minimal skeleton)

```csharp
using System; using System.IO; using SolidWorks.Interop.sldworks; using SolidWorks.Interop.swconst;
public static class Bracket
{
    [SwCommand("bracket", "L bracket 60 x 40 x 5", Modifies = true)]
    static int Run(string[] args)
    {
        ModelDoc2 m = Sw.NewPart();                       // new part from the default template, marked as own
        try
        {
            using (Sw.Quiet q = new Sw.Quiet())            // CommandInProgress on, restored at the end
            {
                q.Doc(m);                                  // AddToDB on: exact sketch coordinates
                double[] n;
                Feature sk = Cad.SketchOn(m, Cad.StandardPlane(m, 'Z'), "SK_L", delegate (Cad.Pen p)
                {
                    p.Polygon(new double[][] { Cad.V(0,0,0), Cad.V(60,0,0), Cad.V(60,5,0), Cad.V(5,5,0), Cad.V(5,40,0), Cad.V(0,40,0) });
                }, out n);
                Cad.ExtrudeSpec s = new Cad.ExtrudeSpec(); s.DepthMm = 20;
                Cad.Extrude(m, sk, s, "BOSS_L");
                Sw.Lf("volume {0:F3} mm3", Cad.SolidVolumeMm3(m));   // check against your own expectation
            }
            Sw.L("snapshot " + Commands.Snapshot(m, "iso", Path.Combine(Sw.WorkDir, "bracket", "bracket.png"), 1200, 900, true));
            Sw.Clear(m);
            Sw.SaveCopy(m, Path.Combine(Sw.WorkDir, "bracket", "bracket.SLDPRT"));
            Commands.ExportOne(m, Path.Combine(Sw.WorkDir, "bracket", "bracket.step"));
        }
        finally { if (!Sw.Dead) Sw.CloseOwn(m); }
        return 0;
    }
}
```

Rules for task code:
- Every SOLIDWORKS call through `Sw.Tm("name", delegate { return ...; })` or `Sw.Tv(...)` (the `Cad` helpers do
  this). The log then shows the last call even if SOLIDWORKS dies.
- Never select faces/edges by screen coordinates or by localized names (the "Front Plane" has another name in every UI language).
  Find planes by normal (`Cad.StandardPlane`), faces by a point (`Cad.FaceAt`), edges as the shared edge of two
  faces (`Cad.EdgesBetween`). Keep the handles you create and name every feature right after creating it.
- Clear the selection before building a feature's selection, select each input once with its mark, log the
  selection (`Sw.ShowSelection`), call, clear.
- Direction of an extrusion depends on the sketch normal: check the volume/box afterwards and `FlipExtrude` once.
- Throw `SwFail` for a planned failure (it is reported without stack trace); let COM exceptions propagate.
- Close only your own document in `finally`; save copies into `Sw.WorkDir` before.

## Feature on an existing body (summary)

To change a finished solid, add plain features to it instead of rebuilding complex lofts: a reference plane or
planar face -> a sketch of lines and arcs -> boss/cut "up to surface" or "from surface", or through all; offsets
of faces as helper surfaces; fillets and chamfers last. Find every face and edge by geometry, check after every
feature, and keep surfaces few and simple. Details, selection marks and failure modes: `reference/feature-on-body.md`.

## Crash traps (short list; details in reference/pitfalls.md)

- Calls that "fail" but worked (null / false return): verify through the feature tree and the geometry.
- A modal dialog blocks the COM call forever: watchdog exit 3; list dialogs read-only; the user answers them.
- After a watchdog exit `CommandInProgress` may stay true (it behaves like a counter): run `cipreset`.
- `InsertNetBlend2` (boundary surface): select whole sketch features, never single sketch segments (crashed).
- `IIntersectFeatureData.GetIntersections`: avoid (server fault, document dead afterwards).
- Do not toggle `EnableFeatureTree` and do not change document units by API (both were in crash paths).
- STEP/STL export writes only the selection if something is selected: `ClearSelection2(true)` first.
- Combine ADD by API created no feature in tests; SUBTRACT works (`InsertCombineFeature(SWBODYCUT, ...)`).
- Trim picks depend on the view; prefer Intersect (`PreIntersect2` / `PostIntersect`) - it also rebuilds better.
- Loft profiles: select sketches with `Feature.Select2(true, 1)`; `SelectByID2(name, "SKETCH")` silently made no loft.
- Memory is not released when a document closes; heavy runs need an `exitidle` + restart by the user.

## Where to read more

| File | Read it when |
|---|---|
| `reference/api-guide.md` | writing any feature code: attaching, units, selection marks, sketches, extrude/cut, fillets, shell, surfaces, combine, mass properties, export/import, rebuild |
| `reference/pitfalls.md` | something returns null/false, hangs, crashes, picks the wrong entity, or before using surfaces/fillets/lofts for the first time |
| `reference/feature-on-body.md` | the task changes an existing solid (pockets, bosses up to a surface, ducts, fillets on a finished body) |
| `reference/versions.md` | attaching fails, a new SOLIDWORKS version is installed, 3DEXPERIENCE / Makers installs, file compatibility |
| `scripts/src/Model.cs` | before writing helpers yourself - most step patterns are there |
| `scripts/src/ExampleCube.cs` | a complete, checked example of a task |
| `SETUP.md` | first install, build errors, attach errors |
