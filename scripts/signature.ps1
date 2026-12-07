<#
.SYNOPSIS
  Print the exact .NET signatures of SOLIDWORKS interop members (or enum values) matching name patterns.

.DESCRIPTION
  Reads the interop assemblies by reflection (no SOLIDWORKS process needed). Use it to check parameter order and
  types after reading a help page, and to see which members your installed version really has.

.PARAMETER Patterns
  Wildcard patterns for member names (e.g. FeatureCut*, *Fillet*) or enum names ending in _e (e.g. swEndConditions_e).
.PARAMETER BinDir
  Folder with SolidWorks.Interop.*.dll (default: the build output folder).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\signature.ps1 FeatureCut4 InsertSewRefSurface
  powershell -ExecutionPolicy Bypass -File scripts\signature.ps1 swEndConditions_e
#>
param(
    [Parameter(Mandatory = $true, Position = 0, ValueFromRemainingArguments = $true)][string[]]$Patterns,
    [string]$BinDir = (Join-Path $env:LOCALAPPDATA 'solidworks-api-automation\bin')
)
$ErrorActionPreference = 'Stop'
$sw = Join-Path $BinDir 'SolidWorks.Interop.sldworks.dll'
$cn = Join-Path $BinDir 'SolidWorks.Interop.swconst.dll'
if (-not (Test-Path $sw)) { throw "interop DLL not found in $BinDir - run scripts\build.ps1 first or pass -BinDir" }
$asm = [Reflection.Assembly]::LoadFrom($sw)
$con = [Reflection.Assembly]::LoadFrom($cn)
$out = New-Object System.Collections.Generic.List[string]
foreach ($p in $Patterns) {
    if ($p -like '*_e') {
        foreach ($t in $con.GetTypes()) {
            if ($t.IsEnum -and $t.Name -like $p) {
                $out.Add("enum $($t.Name):")
                foreach ($n in [Enum]::GetNames($t)) { $out.Add(("  {0} = {1}" -f $n, [int][Enum]::Parse($t, $n))) }
            }
        }
        continue
    }
    foreach ($t in $asm.GetTypes()) {
        if (-not $t.IsInterface -or -not $t.Name.StartsWith('I')) { continue }
        foreach ($m in $t.GetMethods()) {
            $nm = $m.Name -replace '^(get_|set_)', ''
            if ($nm -like $p) {
                $ps = ($m.GetParameters() | ForEach-Object { "$($_.ParameterType.Name) $($_.Name)" }) -join ', '
                $out.Add(("{0}.{1}({2}) -> {3}" -f $t.Name, $m.Name, $ps, $m.ReturnType.Name))
            }
        }
    }
}
if ($out.Count -eq 0) { "no match (patterns are case-insensitive wildcards; enums must end in _e)" } else { $out | Select-Object -Unique }
