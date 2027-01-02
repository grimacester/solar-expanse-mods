# Compiles the reference fixes. Needs csc.exe from any Roslyn / Visual Studio Build Tools install.
param([Parameter(Mandatory)][string]$Game, [string]$Csc = 'csc.exe', [string]$Out = "$PSScriptRoot\AutoGravityAssistFixes.dll")
$managed = Join-Path $Game 'Solar Expanse_Data\Managed'
$refs = @("$Game\BepInEx\core\BepInEx.dll", "$Game\BepInEx\core\0Harmony.dll") +
  @(Get-ChildItem $managed -Filter *.dll | Where-Object Name -match '^(Assembly-CSharp|UnityEngine|Unity\.TextMeshPro|BehaviorDesigner|netstandard|Sirenix|com\.rlab)' | ForEach-Object FullName) | ForEach-Object { "/r:$_" }
& $Csc /nologo /nowarn:1701,1702 /langversion:latest /target:library /optimize+ "/out:$Out" $refs "$PSScriptRoot\AutoGravityAssistFixes.cs"
