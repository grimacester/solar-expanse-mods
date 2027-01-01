# Builds the Steam Workshop item folders from out\ and workshop-items.psd1, and checks that shipping a fix in several
# items is safe. Run build.ps1 first. Uploads nothing.
# Also writes <Out>-notes\: <item>.txt (the "Base game fixes included" text that MUST go in that item's description),
# change-notes.tsv (item, Steam change note) and release-notes.md (section for the GitHub release). Texts: fix-notes.psd1.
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
$notes = Import-PowerShellDataFile "$PSScriptRoot\fix-notes.psd1"
$fixes = $items.SolarExpanseBugFixes
$bad = @($fixes | ? { -not $notes[$_] } | % { "$_ has no line in fix-notes.psd1" }); $plugins = @{}; $guids = @{}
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
  # Teddit data shipped inside an item (Teddit loads plugins\<id>\teddit.json; without Teddit the files are ignored)
  $data = @{ HabitabilityRework = 'HabitabilityRework'; MirrorReadout = 'SolarCannon'; ImpactMaterials = 'AsteroidImpact'; RealisticClimate = 'BoschReactor'; MoonFreight = 'MoonFreight'; SurfaceToOrbitRebalance = 'SurfaceToOrbitRebalance' }
  if ($data[$item]) { Copy-Item "$PSScriptRoot\TedditMods\$($data[$item])\*" "$Out\$item\" -Recurse }
  # height maps next to the DLL
  if (Test-Path "$PSScriptRoot\$item\maps") { Copy-Item "$PSScriptRoot\$item\maps" "$Out\$item\maps" -Recurse }
  '{0,-26} {1}' -f $item, (($items[$item] | % { "$_ $($plugins[$_].Version)" }) -join ', ')
}
# Notes: every item says which base-game fixes it carries.
$utf8 = New-Object Text.UTF8Encoding $false; $n = "$Out-notes"
New-Item -ItemType Directory -Force $n | Out-Null
$tail = 'Some fixes ship in several of my mods. That is safe: only the newest copy of each one runs, and each shared fix has an off switch in BepInEx\config.'
$tsv = @(); $md = @('**Base game fixes included**', '', 'These base-game fixes now also ship inside the mods they relate to. If you have several copies, only the newest one runs.', '', '| Fix | What it does | Included in |', '|---|---|---|')
foreach ($item in $items.Keys | Sort-Object) {
  $has = @($items[$item] | ? { $fixes -contains $_ }); if (-not $has) { continue }
  $text = @('Base game fixes included:') + ($has | % { "- $($plugins[$_].Name) $($plugins[$_].Version): $($notes[$_])" }) + $tail
  [IO.File]::WriteAllText("$n\$item.txt", ($text -join "`n") + "`n", $utf8)
  $tsv += "$item`tBase game fixes included: " + (($has | % { "$($plugins[$_].Name) $($plugins[$_].Version)" }) -join ', ') + '.'
}
foreach ($f in $fixes) { $md += "| $($plugins[$f].Name) $($plugins[$f].Version) | $($notes[$f]) | " + ((@($items.Keys | ? { $items[$_] -contains $f } | Sort-Object | % { switch ($_) { 'SolarExpanseBugFixes' { 'Bug Fixes' } 'SolarExpanseCompatPatches' { 'Compatibility Patches' } default { $plugins[$_].Name } } })) -join ', ') + ' |' }
[IO.File]::WriteAllText("$n\change-notes.tsv", ($tsv -join "`n") + "`n", $utf8)
[IO.File]::WriteAllText("$n\release-notes.md", ($md -join "`n") + "`n", $utf8)
"notes for $($tsv.Count) items in $n"
"$($items.Count) items, $($plugins.Count) plugins; checked against $old earlier DLLs"
