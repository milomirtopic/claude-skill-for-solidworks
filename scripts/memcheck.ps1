<#
.SYNOPSIS
  Memory gate before a build: prints free RAM, free commit and the private bytes of sldworks.exe.
  Exit code 0 = enough free commit, 1 = below the gate (do not start a build).

.DESCRIPTION
  "Free commit" is what Windows can still hand out (RAM + page file). SOLIDWORKS keeps memory after documents are
  closed and only returns it when it exits, and heavy surface or boolean features can take many GB in one call.
  When free commit runs out, SOLIDWORKS (or the whole desktop) becomes unstable. Hence: check before every build.

.PARAMETER MinGB
  Minimum free commit in GB (default 12).
#>
param([double]$MinGB = 12)
$os = Get-CimInstance Win32_OperatingSystem
$freeCommit = $os.FreeVirtualMemory / 1MB       # KB -> GB
$commitLimit = $os.TotalVirtualMemorySize / 1MB
$freeRam = $os.FreePhysicalMemory / 1MB
$totalRam = $os.TotalVisibleMemorySize / 1MB
"free RAM      {0,7:F1} GB of {1:F1} GB" -f $freeRam, $totalRam
"free commit   {0,7:F1} GB of {1:F1} GB (gate {2:F1} GB)" -f $freeCommit, $commitLimit, $MinGB
$sw = @(Get-Process sldworks -ErrorAction SilentlyContinue)
if ($sw.Count -eq 0) { "sldworks      not running" }
foreach ($p in $sw) { "sldworks      {0,7:F2} GB private, {1:F2} GB working set (pid {2})" -f ($p.PrivateMemorySize64 / 1GB), ($p.WorkingSet64 / 1GB), $p.Id }
if ($freeCommit -lt $MinGB) {
    "GATE FAIL: free commit below $MinGB GB - no build now. Close programs/documents or restart SOLIDWORKS by hand."
    exit 1
}
"GATE PASS"
exit 0
