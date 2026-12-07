<#
.SYNOPSIS
  Compile swauto.exe (the SOLIDWORKS COM client) with the C# compiler that ships with Windows (.NET Framework 4).

.DESCRIPTION
  Finds the SOLIDWORKS installation (for its interop DLLs), copies SolidWorks.Interop.sldworks.dll and
  SolidWorks.Interop.swconst.dll next to the exe and compiles scripts\src\*.cs plus any task files given with -Extra.
  Nothing is installed or registered. SOLIDWORKS does not need to be running.

.PARAMETER SwDir
  SOLIDWORKS program folder (the one that contains sldworks.exe and api\redist). Found automatically if omitted.
.PARAMETER OutDir
  Output folder. Default: %LOCALAPPDATA%\solidworks-api-automation\bin
.PARAMETER Extra
  Additional .cs files (task files with [SwCommand] methods). Several: -Extra a.cs,b.cs
.PARAMETER Name
  Name of the exe (default swauto.exe).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\build.ps1
  powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Extra C:\work\MyTask.cs
#>
param(
    [string]$SwDir,
    [string]$OutDir = (Join-Path $env:LOCALAPPDATA 'solidworks-api-automation\bin'),
    [string[]]$Extra = @(),
    [string]$Name = 'swauto.exe'
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

function Test-SwDir([string]$d) {
    if (-not $d) { return $false }
    return (Test-Path (Join-Path $d 'api\redist\SolidWorks.Interop.sldworks.dll'))
}

function Find-SwDir {
    $found = @()
    # 1) HKLM\SOFTWARE\SolidWorks\SOLIDWORKS <year>\Setup : "SolidWorks Folder" (newest year first)
    $keys = Get-ChildItem 'HKLM:\SOFTWARE\SolidWorks' -ErrorAction SilentlyContinue |
        Where-Object { $_.PSChildName -match '^SOLIDWORKS \d{4}$' } | Sort-Object PSChildName -Descending
    foreach ($k in $keys) {
        $p = Get-ItemProperty (Join-Path $k.PSPath 'Setup') -ErrorAction SilentlyContinue
        if ($p -and $p.'SolidWorks Folder') { $found += [pscustomobject]@{ Dir = $p.'SolidWorks Folder'; From = "registry $($k.PSChildName)\Setup" } }
    }
    # 2) the COM server registered for the ProgID SldWorks.Application
    $clsid = (Get-ItemProperty 'Registry::HKEY_CLASSES_ROOT\SldWorks.Application\CLSID' -ErrorAction SilentlyContinue).'(default)'
    if ($clsid) {
        $ls = (Get-ItemProperty "Registry::HKEY_CLASSES_ROOT\CLSID\$clsid\LocalServer32" -ErrorAction SilentlyContinue).'(default)'
        if ($ls) {
            $exe = ($ls -replace '^"([^"]+)".*$', '$1') -replace '\s+/.*$', ''
            if (Test-Path $exe) { $found += [pscustomobject]@{ Dir = (Split-Path -Parent (Get-Item $exe).FullName); From = 'COM LocalServer32 of SldWorks.Application' } }
        }
    }
    # 3) App Paths
    foreach ($ap in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\sldworks.exe',
                    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\sldworks.exe') {
        $v = (Get-ItemProperty $ap -ErrorAction SilentlyContinue).'(default)'
        if ($v -and (Test-Path $v)) { $found += [pscustomobject]@{ Dir = (Split-Path -Parent $v); From = 'App Paths' } }
    }
    foreach ($f in $found) { if (Test-SwDir $f.Dir) { return $f } }
    return $null
}

# ---- SOLIDWORKS folder
if ($SwDir) {
    if (-not (Test-SwDir $SwDir)) { throw "-SwDir '$SwDir' has no api\redist\SolidWorks.Interop.sldworks.dll" }
    $from = '-SwDir'
} else {
    $f = Find-SwDir
    if (-not $f) {
        throw ("SOLIDWORKS installation not found (registry keys HKLM\SOFTWARE\SolidWorks\SOLIDWORKS <year>\Setup, " +
               "the COM server of SldWorks.Application and App Paths were checked). Pass -SwDir '<folder with sldworks.exe>'.")
    }
    $SwDir = $f.Dir; $from = $f.From
}
$redist = Join-Path $SwDir 'api\redist'
Write-Host "SOLIDWORKS folder: $SwDir  (from $from)"

# ---- compiler (in-box .NET Framework 4.x; C# 5 language level)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw "csc.exe of the .NET Framework 4 not found under $env:WINDIR\Microsoft.NET (enable .NET Framework 4.x in Windows features)" }

# ---- sources
$src = @(Get-ChildItem (Join-Path $here 'src') -Filter *.cs | ForEach-Object { $_.FullName })
foreach ($e in $Extra) {
    foreach ($x in ($e -split ',')) {
        $x = $x.Trim(); if (-not $x) { continue }
        if (-not (Test-Path $x)) { throw "extra source not found: $x" }
        $src += (Resolve-Path $x).Path
    }
}

# ---- output
New-Item -ItemType Directory -Force $OutDir | Out-Null
foreach ($dll in 'SolidWorks.Interop.sldworks.dll', 'SolidWorks.Interop.swconst.dll') {
    Copy-Item (Join-Path $redist $dll) $OutDir -Force
}
$exe = Join-Path $OutDir $Name
$cscArgs = @('/nologo', '/platform:x64', '/target:exe', '/optimize+', '/warn:3', "/out:$exe",
    "/reference:$(Join-Path $OutDir 'SolidWorks.Interop.sldworks.dll')",
    "/reference:$(Join-Path $OutDir 'SolidWorks.Interop.swconst.dll')",
    '/reference:System.Web.Extensions.dll', '/reference:System.Drawing.dll') + $src
Write-Host ("compiling {0} file(s) with {1}" -f $src.Count, $csc)
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { Write-Host "BUILD FAILED (see the compiler messages above; C# 5 only: no `$`"...`", no ?., no nameof)"; exit 1 }
Write-Host "built $exe"
exit 0
