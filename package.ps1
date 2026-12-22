# Builds the Steam Workshop item folders from out\ and workshop-items.psd1, and checks that shipping a fix in several
# items is safe. Run build.ps1 first. Uploads nothing.
# Usage: .\package.ps1 -Out <new folder> [-Previous <folders with earlier releases>]
# BepInEx loads one copy per plugin GUID: the highest version. So for every DLL also found under -Previous, this one must
# have a higher version, or be the same file. Otherwise a player with an old and a new copy could get the old one.
param([Parameter(Mandatory = $true)][string]$Out, [string[]]$Previous = @(),
      [string]$Game = 'C:\Program Files (x86)\Steam\steamapps\common\Solar Expanse')
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$Game\BepInEx\core\Mono.Cecil.dll"))
function Read-Plugin([string]$dll) {
  $asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($dll)
  try {
    $found = @($asm.MainModule.Types | % { $_.CustomAttributes } | ? { $_.AttributeType.FullName -eq 'BepInEx.BepInPlugin' })
    if ($found.Count -ne 1) { throw "$dll has $($found.Count) plugins, expected 1" }
    $a = $found[0].ConstructorArguments
    [pscustomobject]@{ Guid = "$($a[0].Value)"; Name = "$($a[1].Value)"; Version = [version]"$($a[2].Value)"; Hash = (Get-FileHash -LiteralPath $dll).Hash; Path = $dll }
  } finally { $asm.Dispose() }
}
if ((Test-Path $Out) -and (Get-ChildItem $Out)) { throw "$Out is not empty" }
$items = Import-PowerShellDataFile "$PSScriptRoot\workshop-items.psd1"
$bad = @(); $plugins = @{}; $guids = @{}
foreach ($mod in ($items.Values | % { $_ } | Sort-Object -Unique)) {
  $dll = "$PSScriptRoot\out\$mod\$mod.dll"
  if (-not (Test-Path $dll)) { throw "$dll is missing: run build.ps1" }
  $p = Read-Plugin $dll
  if ([IO.File]::ReadAllText("$PSScriptRoot\$mod\$mod.cs") -notmatch ('"' + [regex]::Escape($p.Guid) + '",\s*"[^"]+",\s*"' + [regex]::Escape("$($p.Version)") + '"')) { $bad += "$mod $($p.Version): out\ does not match the source, run build.ps1" }
  if ($guids[$p.Guid]) { $bad += "$mod and $($guids[$p.Guid]) share the GUID $($p.Guid)" }
  $guids[$p.Guid] = $mod; $plugins[$mod] = $p
}
$old = 0
foreach ($dir in $Previous) {
  if (-not (Test-Path $dir)) { throw "-Previous folder not found: $dir" }
  foreach ($f in Get-ChildItem $dir -Recurse -Filter *.dll) {
    $q = Read-Plugin $f.FullName; $old++
    $mod = $guids[$q.Guid]
    if (-not $mod) {
      $same = [IO.Path]::GetFileNameWithoutExtension($f.Name)
      if ($plugins[$same]) { $bad += "$same changed its GUID ($($q.Guid) -> $($plugins[$same].Guid)): both copies would run" }
      continue
    }
    $p = $plugins[$mod]
    if ($p.Hash -ne $q.Hash -and $p.Version -le $q.Version) { $bad += "$mod $($p.Version) differs from the released $($q.Version) but its version is not higher ($($f.FullName))" }
  }
}
if ($bad) { $bad | Sort-Object -Unique | % { Write-Warning $_ }; throw "$(@($bad | Sort-Object -Unique).Count) problem(s), nothing packaged" }
foreach ($item in $items.Keys | Sort-Object) {
  New-Item -ItemType Directory -Force "$Out\$item" | Out-Null
  foreach ($mod in $items[$item]) { Copy-Item "$PSScriptRoot\out\$mod\$mod.dll" "$Out\$item\$mod.dll" }
  '{0,-26} {1}' -f $item, (($items[$item] | % { "$_ $($plugins[$_].Version)" }) -join ', ')
}
"$($items.Count) items, $($plugins.Count) plugins; checked against $old earlier DLLs"
