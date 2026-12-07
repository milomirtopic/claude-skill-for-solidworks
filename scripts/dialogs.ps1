<#
.SYNOPSIS
  READ-ONLY: list the visible dialog windows of SOLIDWORKS (and its launcher) with the texts they contain.

.DESCRIPTION
  Use it when a run hangs (watchdog exit 3), when attaching fails after a start, or before a build to make sure
  no message box is waiting. It only reads window titles and texts; it never clicks, closes or types anything.
  A dialog that needs an answer is for the user to answer.

.PARAMETER Process
  Process name patterns (wildcards). Default: sldworks plus the usual 3DEXPERIENCE launcher processes.
.PARAMETER All
  List every visible top-level window of those processes, not only dialog boxes (class #32770).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\dialogs.ps1
  powershell -ExecutionPolicy Bypass -File scripts\dialogs.ps1 -All
#>
param(
    [string[]]$Process = @('sldworks', '3DEXPERIENCE*', 'SWXDesktopLauncher*', 'CATSTART'),
    [switch]$All
)
if (-not ('SwWin' -as [type])) {
    Add-Type @"
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class SwWin {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  public static List<string> Windows(uint pid, bool all) {
    List<string> r = new List<string>();
    EnumWindows(delegate(IntPtr h, IntPtr l) {
      uint p; GetWindowThreadProcessId(h, out p);
      if (p != pid || !IsWindowVisible(h)) return true;
      StringBuilder c = new StringBuilder(256); GetClassName(h, c, 256);
      bool dlg = c.ToString() == "#32770";
      if (!dlg && !all) return true;
      StringBuilder t = new StringBuilder(512); GetWindowText(h, t, 512);
      StringBuilder s = new StringBuilder((dlg ? "DIALOG" : "WINDOW") + " '" + t + "' [" + c + "]");
      if (dlg) EnumChildWindows(h, delegate(IntPtr k, IntPtr m) {
          StringBuilder u = new StringBuilder(1024); GetWindowText(k, u, 1024);
          if (u.Length > 0) s.Append(" | " + u.ToString().Replace("\r", " ").Replace("\n", " "));
          return true; }, IntPtr.Zero);
      r.Add(s.ToString());
      return true; }, IntPtr.Zero);
    return r;
  }
}
"@
}
$procs = @(); foreach ($p in $Process) { $procs += @(Get-Process -Name $p -ErrorAction SilentlyContinue) }
if ($procs.Count -eq 0) { "none of these processes is running: $($Process -join ', ')"; exit 0 }
$n = 0
foreach ($p in $procs) {
    foreach ($w in [SwWin]::Windows([uint32]$p.Id, [bool]$All)) { "{0} (pid {1}): {2}" -f $p.ProcessName, $p.Id, $w; $n++ }
}
if ($n -eq 0) { "no visible dialog window" + $(if (-not $All) { " (use -All to list every window)" } else { "" }) }
