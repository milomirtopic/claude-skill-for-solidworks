<#
.SYNOPSIS
  Run one swauto.exe command against the running SOLIDWORKS and report a crash if SOLIDWORKS dies during it.

.DESCRIPTION
  powershell -ExecutionPolicy Bypass -File scripts\run.ps1 [-Start] [-Exe <path>] [-AttachTimeout <s>] <command> [args]

  * If SOLIDWORKS is not running, nothing is started unless -Start is given. With -Start, SOLIDWORKS is launched
    the way a user would (a Start-menu shortcut found by search, else sldworks.exe from the registry), and the
    script waits up to -AttachTimeout seconds (default 180) until it can attach. Meanwhile it lists windows of
    SOLIDWORKS and its launcher, because a 3DEXPERIENCE login or a launcher window may need the USER.
    This script never types credentials and never clicks anything.
  * After the command it checks that SOLIDWORKS still runs. If not, it prints the last API call from the log.
  * It never kills SOLIDWORKS.

  Exit codes: those of swauto.exe (0 ok, 1 failed, 2 usage, 3 watchdog, 4 memory, 5 session busy),
  10 not running (no -Start), 11 no attach within the timeout, 20 SOLIDWORKS crashed during the run.
#>
# Plain $args parsing (no param block) so that arguments like --doc reach swauto.exe unchanged.
$Start = $false
$Exe = Join-Path $env:LOCALAPPDATA 'solidworks-api-automation\bin\swauto.exe'
$AttachTimeout = 180
$Shortcut = $null
$toolArgs = New-Object System.Collections.Generic.List[string]
for ($i = 0; $i -lt $args.Count; $i++) {
    $a = [string]$args[$i]
    if ($a -eq '-Start') { $Start = $true }
    elseif ($a -eq '-Exe') { $Exe = [string]$args[++$i] }
    elseif ($a -eq '-AttachTimeout') { $AttachTimeout = [int]$args[++$i] }
    elseif ($a -eq '-Shortcut') { $Shortcut = [string]$args[++$i] }
    else { $toolArgs.Add($a) }
}
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not (Test-Path $Exe)) { "swauto.exe not found at $Exe - run scripts\build.ps1 first (or pass -Exe)"; exit 2 }

# work folder of the tool (to find the log of this run)
$workDir = $env:SWAUTO_WORKDIR
for ($i = 0; $i -lt $toolArgs.Count - 1; $i++) { if ($toolArgs[$i] -eq '--workdir') { $workDir = $toolArgs[$i + 1] } }
if (-not $workDir) { $workDir = Join-Path $env:LOCALAPPDATA 'solidworks-api-automation\work' }

function Test-Attach {
    # Only asks the Running Object Table; no member of the object is used.
    try { $null = [Runtime.InteropServices.Marshal]::GetActiveObject('SldWorks.Application'); return $true }
    catch {
        $h = $_.Exception.HResult; if ($_.Exception.InnerException) { $h = $_.Exception.InnerException.HResult }
        return ($h -ne -2147221021)   # MK_E_UNAVAILABLE = not registered in the ROT (yet)
    }
}

function Find-Launch {
    if ($Shortcut) { return $Shortcut }
    $sh = New-Object -ComObject WScript.Shell
    $dirs = @("$env:ProgramData\Microsoft\Windows\Start Menu\Programs", "$env:APPDATA\Microsoft\Windows\Start Menu\Programs")
    $links = Get-ChildItem $dirs -Recurse -Filter *.lnk -ErrorAction SilentlyContinue
    # a shortcut that starts sldworks.exe directly (classic desktop install)
    foreach ($l in $links) {
        $t = $sh.CreateShortcut($l.FullName).TargetPath
        if ($t -and (Split-Path -Leaf $t) -ieq 'sldworks.exe') { return $l.FullName }
    }
    # 3DEXPERIENCE-connected install (e.g. Makers): the app shortcut is "SOLIDWORKS Design"
    foreach ($l in $links) { if ($l.BaseName -ieq 'SOLIDWORKS Design') { return $l.FullName } }
    # classic names like "SOLIDWORKS 2024" / "SOLIDWORKS 2024 SP5"
    foreach ($l in $links) { if ($l.BaseName -match '^SOLIDWORKS \d{4}( SP[\d.]+)?$') { return $l.FullName } }
    # last resort: sldworks.exe from the registry
    $keys = Get-ChildItem 'HKLM:\SOFTWARE\SolidWorks' -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^SOLIDWORKS \d{4}$' } | Sort-Object PSChildName -Descending
    foreach ($k in $keys) {
        $d = (Get-ItemProperty (Join-Path $k.PSPath 'Setup') -ErrorAction SilentlyContinue).'SolidWorks Folder'
        if ($d -and (Test-Path (Join-Path $d 'sldworks.exe'))) { return (Join-Path $d 'sldworks.exe') }
    }
    return $null
}

$needsSw = -not ($toolArgs.Count -eq 0 -or @('help', '--help', '-h') -contains $toolArgs[0])
if ($needsSw -and -not (Get-Process sldworks -ErrorAction SilentlyContinue)) {
    if (-not $Start) { "SOLIDWORKS is not running. Ask the user to start it, or run again with -Start."; exit 10 }
    $launch = Find-Launch
    if (-not $launch) { "no SOLIDWORKS shortcut or sldworks.exe found - ask the user to start it (or pass -Shortcut <path to .lnk>)"; exit 10 }
    "starting SOLIDWORKS via: $(Split-Path -Leaf $launch)"
    Start-Process $launch
    $t0 = Get-Date; $next = 20
    while (-not ((Get-Process sldworks -ErrorAction SilentlyContinue) -and (Test-Attach))) {
        $el = ((Get-Date) - $t0).TotalSeconds
        if ($el -gt $AttachTimeout) {
            "no attach within $AttachTimeout s. Windows of SOLIDWORKS / launcher now:"
            & (Join-Path $here 'dialogs.ps1') -All
            "If a login or launcher window is shown, the USER has to complete it (never enter credentials). Then run again."
            exit 11
        }
        if ($el -gt $next) {
            $next += 30
            "waiting for SOLIDWORKS ({0:F0} s); windows:" -f $el
            & (Join-Path $here 'dialogs.ps1') -All | ForEach-Object { "   $_" }
        }
        Start-Sleep -Seconds 3
    }
    "attached after {0:F0} s; giving it 10 s to settle" -f ((Get-Date) - $t0).TotalSeconds
    Start-Sleep -Seconds 10
}

$pidBefore = @(Get-Process sldworks -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
& $Exe @toolArgs
$code = $LASTEXITCODE
Start-Sleep -Seconds 1
$alive = @(Get-Process sldworks -ErrorAction SilentlyContinue | Where-Object { $pidBefore -contains $_.Id })
if ($pidBefore.Count -gt 0 -and $alive.Count -eq 0) {
    $last = '(unknown)'
    $ll = Join-Path $workDir 'log\last_log.txt'
    if (Test-Path $ll) {
        $logf = (Get-Content $ll -Raw).Trim()
        if (Test-Path $logf) { $last = Get-Content $logf | Where-Object { $_ -match '^CALL ' } | Select-Object -Last 1 }
    }
    "SOLIDWORKS CRASHED during: $($toolArgs -join ' ')"
    "last API call: $last"
    "Do not repeat the same step unchanged. Note the call in your findings; restart only with the user's consent."
    exit 20
}
if ($pidBefore.Count -gt 0) { "swauto exit code $code; SOLIDWORKS still running" } else { "swauto exit code $code" }
exit $code
