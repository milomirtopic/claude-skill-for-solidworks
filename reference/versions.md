# Versions, editions, compatibility

## Release, revision number, ProgID

| Release | `RevisionNumber()` major | Versioned ProgID |
|---|---|---|
| 2024 | 32 | `SldWorks.Application.32` |
| 2025 | 33 | `SldWorks.Application.33` |
| 2026 | 34 | `SldWorks.Application.34` |
| 2027 | 35 | `SldWorks.Application.35` (seen: revision "35.0.0") |

(The major number is the release year minus 1992.) Always attach with the version-free ProgID
`SldWorks.Application` through `Marshal.GetActiveObject`; it finds the running session whatever the release.
Which versioned ProgID is registered: `HKEY_CLASSES_ROOT\SldWorks.Application\CurVer`.

How to detect the version at run time (all read-only, done by `selftest`):
- `app.RevisionNumber()` -> e.g. `"34.4.0"` (major.service pack.x)
- `app.GetBuildNumbers2(out base, out current, out hotfixes)`
- `app.GetExecutablePath()` -> install folder
- registry: `HKLM\SOFTWARE\SolidWorks\SOLIDWORKS <year>\Setup`, value `SolidWorks Folder`

## Interop assemblies

- `SolidWorks.Interop.sldworks.dll` and `SolidWorks.Interop.swconst.dll` live in `<install>\api\redist`.
  `build.ps1` copies them next to the exe (they are not part of this skill).
- Compile against the interop of the installed release. Interop DLLs of 2026 were used unchanged against a 2027
  session (same calls, same results): COM interfaces only grow, old members stay.
- Code that should compile against several releases: read optional properties by reflection (`Sw.TryProp`) instead
  of calling members that older interops lack.
- The client is a 64-bit (`/platform:x64`) .NET Framework 4 exe. Being out-of-process, bitness does not have to
  match SOLIDWORKS, but x64 avoids surprises with registry views.

## Desktop vs 3DEXPERIENCE-connected

| | Classic desktop | 3DEXPERIENCE-connected ("SOLIDWORKS Design", Makers, cloud licences) |
|---|---|---|
| Start | `sldworks.exe` or "SOLIDWORKS <year>" shortcut | "SOLIDWORKS Design" shortcut -> platform launcher -> SOLIDWORKS |
| Login | licence server / serial | platform login, sometimes again after a restart - **the user does it** |
| API | same | same interop and calls; some platform-specific calls added (save to platform, PLM ids) |
| `ApplicationType` | 0 desktop (2 with connector) | 1 |
| Local files | normal | `SaveAs3` with Silent+Copy to a local `.sldprt/.step/.x_t` worked; nothing is sent to the platform |
| Install folder | e.g. `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS` | e.g. `C:\Program Files\Dassault Systemes\SOLIDWORKS 3DEXPERIENCE R2027x\SOLIDWORKS` |

Notes for connected installs:
- After an update the app shortcut may open only the 3DEXPERIENCE launcher; the user then starts SOLIDWORKS from
  there. `run.ps1 -Start` lists launcher windows while waiting so you can tell the user.
- The Start-menu folder carries the release in its name (R2026x, R2027x ...): search, never hard-code.
- After an update, the default part template may still point to the previous release's folder; fine as long as the
  file exists (`selftest` shows it).
- Makers licences watermark native files (they open only with a Makers licence); STEP/IGES/STL are unaffected.

## File format compatibility

- A part saved by release N opens in N and later, **not** in earlier releases. After an update, saving a part
  converts it - keep that in mind before saving copies of files that colleagues open with an older release.
  For exchange, use STEP or Parasolid (`.x_t`).
- Opening an older file in a newer release converts it in memory; saving writes the new format.

## Language / UI

- The UI language changes names of default planes, features, sketch segments and named views, and the text of
  dialogs. The API values (codes, enums, ids) do not change. Find things by type, geometry and your own names.

## What changed between 2026 and 2027 for this tool

- Nothing in the calls used by this skill; the same client worked after the update.
- PowerShell late binding against the 2027 COM objects failed (`TYPE_E_ELEMENTNOTFOUND`); compiled C# works.
