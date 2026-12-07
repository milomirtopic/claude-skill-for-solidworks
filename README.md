# solidworks-api-automation

A [Claude Code](https://docs.claude.com/en/docs/claude-code) skill that lets Claude build, change, measure and
export SOLIDWORKS parts on Windows by driving a running SOLIDWORKS through its COM API.

> **Status: beta.** Tested on one PC with SOLIDWORKS 2027 (3DEXPERIENCE-connected). Other versions and plain
> desktop installs are untested. Feedback and issues are welcome; there is no guaranteed support.

Claude writes small C# task files; a compiled helper (`swauto.exe`, built from the sources in `scripts/src`) runs
them out-of-process with:

- a log line **before** every API call (so a crash always shows the last call), timing and result per call
- a watchdog for hung calls (usually a modal dialog) and a memory gate (no build below 12 GB free commit)
- protection of your open documents: they are listed, never closed, saved or modified
- saving only into its own work folder
- read-only commands to inspect a model (feature tree, errors, bodies, box, volume) and to take a PNG snapshot
- export to STEP / STL / Parasolid / IGES / SLDPRT copies
- a worked example (`example-cube`) that builds and checks a small part end to end

The skill also carries condensed notes on the API (selection marks, which calls fail silently, crash traps,
version differences) and a rule that makes Claude read the official help page of every API call before using it
(`scripts/helpdoc.py`).

## Requirements

- Windows 10/11, SOLIDWORKS installed, licensed and started at least once by hand (desktop or
  3DEXPERIENCE-connected, e.g. Makers). Developed with 2026 and 2027; older releases should work for the calls used.
- .NET Framework 4.x (part of Windows) - its built-in C# compiler is used; no Visual Studio needed
- Windows PowerShell 5.1
- Optional: Python 3 (standard library only) for `scripts/helpdoc.py`
- Internet access only for `helpdoc.py` (it reads the public API help pages)

## Install (2 minutes)

**1. Copy the skill.** Paste this into PowerShell (no git needed):

```powershell
$d="$HOME\.claude\skills"; $z="$env:TEMP\sw-skill.zip"; $x="$env:TEMP\sw-skill"; New-Item -ItemType Directory -Force $d | Out-Null; Invoke-WebRequest https://github.com/milomirtopic/claude-skill-for-solidworks/archive/refs/heads/main.zip -OutFile $z -UseBasicParsing; Expand-Archive $z $x -Force; Move-Item "$x\claude-skill-for-solidworks-main" "$d\solidworks-api-automation"
```

It puts the skill into `%USERPROFILE%\.claude\skills\solidworks-api-automation`. With git you can clone instead:
`git clone https://github.com/milomirtopic/claude-skill-for-solidworks.git "$HOME\.claude\skills\solidworks-api-automation"`

**2. Restart Claude Code** so it finds the new skill.

**3. Start SOLIDWORKS** by hand and wait until it is idle. Then tell Claude:

> Set up the SolidWorks skill: build it and run the selftest.

Claude compiles the helper (nothing is installed, no admin rights needed) and runs a read-only check. After that
just ask for parts, e.g. "Build a 60 x 40 mm mounting plate with four M4 holes and export it as STEP".

To update later, delete the folder and run step 1 again. To install for one project only, use
`<your project>\.claude\skills\solidworks-api-automation` instead.

## Quick test by hand (optional)

```powershell
cd "$HOME\.claude\skills\solidworks-api-automation"
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1
# start SOLIDWORKS by hand and wait until it is idle, then:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\run.ps1 selftest
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\run.ps1 example-cube
```

`selftest` changes nothing. `example-cube` creates a new part, builds a 40 mm cube with a hole and fillets, checks
the volume, writes `example_cube.png`, `.SLDPRT` and `.step` into
`%LOCALAPPDATA%\solidworks-api-automation\work\example\` and closes only its own document.
See `SETUP.md` for details and troubleshooting.

Then just ask Claude, e.g. "Build a 60 x 40 mm mounting plate with four M4 holes and export it as STEP" or
"Inspect the active SolidWorks part and tell me its volume and bounding box".

## Safety notes

- Scripts act on a live CAD session. Save your work before you let Claude build, and **do not click in
  SOLIDWORKS while a run is active**.
- The tool never closes or saves your documents, never kills SOLIDWORKS, never types passwords and never answers
  dialogs. If a login or a message box appears, you handle it.
- `exitidle` ends SOLIDWORKS gracefully, and only when no document is open.
- Builds are refused below 12 GB free system commit (configurable with `--mingb`), because heavy features can make
  SOLIDWORKS take many GB at once.
- Read the scripts before you run them. They are short and commented.

## Layout

```
SKILL.md                 instructions for Claude
SETUP.md                 setup and troubleshooting
scripts/build.ps1        finds SOLIDWORKS, compiles swauto.exe (+ your task files)
scripts/run.ps1          runs a command, optional start of SOLIDWORKS, crash report
scripts/dialogs.ps1      read-only list of SOLIDWORKS dialog windows
scripts/memcheck.ps1     memory gate
scripts/signature.ps1    exact .NET signatures / enum values from the installed interop
scripts/helpdoc.py       prints an API help page as text
scripts/src/*.cs         the client (Common, Main, Model helpers, Commands, ExampleCube)
scripts/templates/       starting point for task files
reference/*.md           API guide, pitfalls, versions, feature-on-body method
```

## Disclaimer

This project is not affiliated with, endorsed by or supported by Dassault Systemes. SOLIDWORKS and 3DEXPERIENCE
are trademarks or registered trademarks of Dassault Systemes or its subsidiaries. API names are used only to
describe how to call them; no part of the official documentation is reproduced here.

Use at your own risk. Automation of a CAD session can crash it and lose unsaved work. Check exported geometry before
you manufacture anything from it.

## Licence

MIT - see `LICENSE`.
