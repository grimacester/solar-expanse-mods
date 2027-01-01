<#
Makes a second, separate copy of Solar Expanse for testing mods.
The copy gets its own saves, its own settings and its own BepInEx folder, so it can't touch your real game,
and it can run at the same time as your real game or as other copies.

  powershell -ExecutionPolicy Bypass -File make-test-copy.ps1 -To "D:\SolarTest\A" -Letters TA
  powershell -ExecutionPolicy Bypass -File make-test-copy.ps1 -To "D:\SolarTest\B" -Letters TB -NoMods -Save "My save"

-To       new folder for the copy (must not exist yet)
-Letters  two letters or digits that name this copy. TA gives the save folder "Solar ExpanTA". Use different ones for each copy.
-Game     your real game folder. Left out: it is looked up through Steam.
-NoMods   start without plugins and plugin configs (BepInEx itself stays)
-Save     copies this save from your real game into the copy (name without .json.gz)

Your real game folder is only read, never changed.
#>
param([Parameter(Mandatory)][string]$To,[Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9]{2}$')][string]$Letters,
 [string]$Game='',[switch]$NoMods,[string]$Save='')
$ErrorActionPreference='Stop'
$appId='1369700'; $company='SpaceOps'; $name='Solar Expanse'
if($Letters -eq 'se'){throw 'Letters "se" would give the copy the real game''s name'}
$newName=$name.Substring(0,$name.Length-2)+$Letters   # same length as the original, so nothing else in the file moves

# find the game
if(-not $Game){
 $steam=(Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
 if($steam){$libs=@($steam)+@(Select-String "$steam\steamapps\libraryfolders.vdf" -Pattern '"path"\s+"([^"]+)"' -ErrorAction SilentlyContinue | % {$_.Matches[0].Groups[1].Value -replace '\\\\','\'})
  $Game=$libs | % {Join-Path $_ "steamapps\common\$name"} | ? {Test-Path -LiteralPath "$_\$name.exe"} | Select-Object -First 1}}
if(-not $Game -or -not (Test-Path -LiteralPath "$Game\$name.exe")){throw 'Game not found. Pass its folder with -Game "...\steamapps\common\Solar Expanse"'}
$Game=(Resolve-Path -LiteralPath $Game).Path.TrimEnd('\'); $To=[IO.Path]::GetFullPath($To).TrimEnd('\')
if(Test-Path -LiteralPath $To){throw "$To already exists. Choose a new folder."}
if("$To\".StartsWith("$Game\",'OrdinalIgnoreCase')){throw 'The copy must not be inside the real game folder.'}
$low="$env:USERPROFILE\AppData\LocalLow\$company"
if(Test-Path -LiteralPath "$low\$newName"){throw "The letters $Letters are already used: $low\$newName exists."}

# look for the name before copying, so a game update that changes it stops here
$latin=[Text.Encoding]::GetEncoding(28591); $ascii=[Text.Encoding]::ASCII
$pattern=[BitConverter]::GetBytes($company.Length)+$ascii.GetBytes($company)+[BitConverter]::GetBytes($name.Length)+$ascii.GetBytes($name)
$bytes=[IO.File]::ReadAllBytes("$Game\${name}_Data\globalgamemanagers")
$at=$latin.GetString($bytes).IndexOf($latin.GetString([byte[]]$pattern),[StringComparison]::Ordinal)
if($at -lt 0){throw 'The game''s name was not found where it is expected. Is this folder a test copy itself, or did an update change the file?'}

"copying $Game"
"     to $To"
# ModsData.json holds full paths to the mod folders of your REAL game, so it must never come along. The game writes a new one.
$skipDirs=@(); if($NoMods){$skipDirs=@("$Game\BepInEx\plugins","$Game\BepInEx\config")}
$ErrorActionPreference='Continue'
robocopy $Game $To /E /XF ModsData.json LogOutput.log /XD "$Game\BepInEx\cache" @skipDirs /NFL /NDL /NJH /NJS /NP | Out-Null
if($LASTEXITCODE -ge 8){throw "copying failed (robocopy code $LASTEXITCODE)"}
$ErrorActionPreference='Stop'

# the new name = own save folder and settings
$end=$at+$pattern.Length; $new=$ascii.GetBytes($Letters); $bytes[$end-2]=$new[0]; $bytes[$end-1]=$new[1]
[IO.File]::WriteAllBytes("$To\${name}_Data\globalgamemanagers",$bytes)
[IO.File]::WriteAllText("$To\${name}_Data\app.info","$company`n$newName")
# lets the copy start from its own folder instead of Steam starting your real game. Steam still has to run and own the game.
[IO.File]::WriteAllText("$To\steam_appid.txt",$appId)

# start with your own game settings (reg.exe, because PowerShell can't copy some of Unity's values)
$reg="HKCU\Software\$company"
if(Test-Path "HKCU:\Software\$company\$name"){& reg.exe copy "$reg\$name" "$reg\$newName" /s /f | Out-Null; if($LASTEXITCODE){throw 'copying the settings failed'}}
New-Item -ItemType Directory -Force "$low\$newName\Saves" | Out-Null
if(Test-Path -LiteralPath "$low\$name\Prefs"){Copy-Item -LiteralPath "$low\$name\Prefs" "$low\$newName\Prefs" -Recurse}
if($Save){
 $files=@(Get-ChildItem -LiteralPath "$low\$name\Saves" -File | ? {$_.Name.StartsWith("$Save.",'OrdinalIgnoreCase')})
 if(-not $files){"WARNING: no save named '$Save' found, the copy starts without saves"}else{$files | Copy-Item -Destination "$low\$newName\Saves"; "save copied: $Save"}}
""
"Done. Start it with:  $To\$name.exe   (Steam must be running)"
"Mods:   $To\BepInEx\plugins"
"Saves:  $low\$newName\Saves"
"To remove it later: delete $To, $low\$newName, and the registry key $reg\$newName"
