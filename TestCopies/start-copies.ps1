<#
Starts one or more test copies, windowed and next to each other if you like.

  powershell -ExecutionPolicy Bypass -File start-copies.ps1 -Copies "D:\SolarTest\A","D:\SolarTest\B"

Unattended test with the Test Driver plugin (see README): plays the save, then closes the game.
  ... -Copies "D:\SolarTest\A","D:\SolarTest\B" -Save "My save" -Minutes 30 -Lean
-Save       name of a save in each copy's own save folder. Needs TestDriver.dll in the copies.
-Minutes    how long to play (real minutes). -Days: or how many game days.
-Lean       lowest graphics, saves a lot of memory
-MinFreeRam ends the run early when the PC has less free memory than this many GB
#>
param([Parameter(Mandatory)][string[]]$Copies,[string]$Save='',[double]$Minutes=0,[double]$Days=0,[switch]$Lean,[double]$MinFreeRam=0,[int]$Width=1280,[int]$Height=720)
$ErrorActionPreference='Stop'; $inv=[Globalization.CultureInfo]::InvariantCulture
$Copies=@($Copies | % {$_ -split ','} | % {$_.Trim().Trim('"').TrimEnd('\')} | ? {$_})   # with powershell -File a list arrives as one text
if(-not (Get-Process steam -ErrorAction SilentlyContinue)){throw 'Start Steam first.'}
if($Save -and -not ($Minutes -or $Days)){throw 'With -Save also say how long: -Minutes or -Days'}
foreach($c in $Copies){
 if(-not (Test-Path -LiteralPath "$c\Solar Expanse.exe")){throw "no game in $c"}
 if(-not (Test-Path -LiteralPath "$c\steam_appid.txt")){throw "$c was not made by make-test-copy.ps1"}
 if($Save -and -not (Get-ChildItem -LiteralPath "$c\BepInEx\plugins" -Recurse -Filter TestDriver.dll -ErrorAction SilentlyContinue)){throw "TestDriver.dll is missing in $c\BepInEx\plugins"}}
$vars=@{SE_TEST_SAVE=$Save;SE_TEST_LEAN=$(if($Lean){'1'}else{''});SE_TEST_WALLMIN='';SE_TEST_DAYS='';SE_TEST_MINRAM=''}
if($Save){$vars.SE_TEST_WALLMIN=$Minutes.ToString($inv);$vars.SE_TEST_DAYS=$Days.ToString($inv)}
if($MinFreeRam){$vars.SE_TEST_MINRAM=$MinFreeRam.ToString($inv)}
foreach($k in $vars.Keys){[Environment]::SetEnvironmentVariable($k,$vars[$k],'Process')}   # only for the games started here
foreach($c in $Copies){
 $p=Start-Process "$c\Solar Expanse.exe" -WorkingDirectory $c -PassThru -ArgumentList '-screen-fullscreen','0','-screen-width',$Width,'-screen-height',$Height,'-logFile',"`"$c\Player.log`""
 "started $c (process $($p.Id))"; Start-Sleep 15}
'Logs: BepInEx\LogOutput.log and Player.log in each copy.'
