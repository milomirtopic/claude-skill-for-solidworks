# Setup on a fresh Windows PC

## 1. Prerequisites

| What | Why | Check |
|---|---|---|
| SOLIDWORKS installed, licensed, **started once by hand** | first start finishes registration, templates, licence/login | it opens a new part without questions |
| A default part template | `NewPart` uses it | Tools > Options > System Options > Default Templates |
| .NET Framework 4.x | its compiler `csc.exe` builds the client (C# 5) | `dir %WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` |
| Windows PowerShell 5.1 | runs the scripts | `$PSVersionTable.PSVersion` |
| Python 3 (optional) | `helpdoc.py` only; standard library | `python --version` |

Nothing gets installed or registered; no admin rights are needed. Run the scripts with the **same elevation as
SOLIDWORKS** (normally both not elevated).

PowerShell may block unsigned scripts; call them with `-ExecutionPolicy Bypass` as shown, which affects only that
one call.

## 2. Build

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1
```

The script:
1. finds the SOLIDWORKS folder from the registry (`HKLM\SOFTWARE\SolidWorks\SOLIDWORKS <year>\Setup`, then the COM
   server registered for `SldWorks.Application`, then App Paths); override with `-SwDir "<folder with sldworks.exe>"`,
2. copies `SolidWorks.Interop.sldworks.dll` and `SolidWorks.Interop.swconst.dll` from `<folder>\api\redist`,
3. compiles `scripts\src\*.cs` (+ `-Extra file.cs,...`) to `%LOCALAPPDATA%\solidworks-api-automation\bin\swauto.exe`
   (override with `-OutDir`).

Expected last line: `built ...\swauto.exe`. `swauto.exe help` lists the commands without touching SOLIDWORKS.

## 3. Self-test

Start SOLIDWORKS by hand, wait until it is idle (no dialog, no command open), then:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\run.ps1 selftest
```

Expected output (values differ):

```
---- SOLIDWORKS
  revision number: 35.0.0  (major 34 = 2026, 35 = 2027; see reference/versions.md)
  build: ...
  application type: 1 (0 desktop, 1 3DEXPERIENCE, 2 desktop with connector)
  start-up completed: True
  executable: C:\Program Files\...\SOLIDWORKS\
  registered ProgID: SldWorks.Application -> SldWorks.Application.35
  running command: none
  CommandInProgress: False (...)
---- this tool
  interop assembly: ...
  this process elevated: False (must match SOLIDWORKS, else attaching fails)
---- documents (open documents are the user's and are never touched)
  none
---- default part template
  C:\ProgramData\...\Part.prtdot  exists=True
---- memory
  free commit 30.1 GB, ...
  memory gate for builds: PASS (free commit 30.1 GB, gate 12.0 GB)
SELFTEST PASS (attached and read; nothing was changed)
swauto exit code 0; SOLIDWORKS still running
```

Then the end-to-end example (creates and closes its own part; your documents are left alone):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\run.ps1 example-cube
```

It ends with `EXAMPLE-CUBE PASS` and leaves `example_cube.png/.SLDPRT/.step/_inspect.json` in
`%LOCALAPPDATA%\solidworks-api-automation\work\example\`. Logs: `...\work\log\`.

Help lookup test (needs internet):

```powershell
python scripts\helpdoc.py IModelDoc2~ClearSelection2
```

## 4. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `SOLIDWORKS installation not found` | non-standard install or registry not readable: `build.ps1 -SwDir "C:\...\SOLIDWORKS"` (the folder with `sldworks.exe` and `api\redist`) |
| `interop DLL ... not found` / `api\redist` missing | the API redistributables are part of every SOLIDWORKS install; check the folder you passed; repair the installation if `api\redist` is missing |
| `csc.exe ... not found` | enable .NET Framework 4.x in "Windows features" |
| compile error `CS0104 ambiguous reference` | the interop has types named like system types (`Attribute`, `Environment`): write `System.Environment` |
| compile errors about `$"` or `?.` | the in-box compiler is C# 5; rewrite without string interpolation / null-conditional |
| `SOLIDWORKS is not running` (exit 10) | start it by hand, or `run.ps1 -Start ...` (only if the user agrees) |
| `could not attach` | SOLIDWORKS still starting, waiting at a login/launcher window, or one of the two runs as administrator and the other not. `scripts\dialogs.ps1 -All` shows its windows |
| only the 3DEXPERIENCE launcher opens | connected install: start SOLIDWORKS from the launcher (the user logs in if asked), then run again |
| login dialog after a restart | the user logs in; scripts never enter credentials |
| `TYPE_E_ELEMENTNOTFOUND` from PowerShell | late binding from PowerShell against newer releases fails; use `swauto.exe` (compiled C#) |
| 32/64-bit | the client is built x64; SOLIDWORKS is 64-bit. Mixed bitness is not a problem out-of-process, but use the 64-bit PowerShell (`%WINDIR%\System32\WindowsPowerShell`) so registry lookups see the right view |
| `REFUSED: a command or PropertyManager is open` (exit 5) | finish or cancel it in SOLIDWORKS, then rerun |
| `REFUSED: not enough free memory` (exit 4) | close programs or documents; SOLIDWORKS returns memory only when it exits (`exitidle` when no document is open) |
| `WATCHDOG` (exit 3) | a call hung, almost always a modal dialog: `scripts\dialogs.ps1`; the user answers it; then `run.ps1 cipreset` |
| `SOLIDWORKS CRASHED` (exit 20) | the last logged call is printed; do not repeat the step unchanged; restart only with the user's consent |
| snapshot fails (`SaveBMP did not write`) | the document window must be visible (not minimized) |
| `helpdoc.py` prints a WARNING / exit 3 | wrong name (case-sensitive, interfaces start with `I`) or the page does not exist for that `--year` |
