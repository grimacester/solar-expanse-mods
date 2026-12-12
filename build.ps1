# Builds every plugin in this repo into .\out\<Name>\<Name>.dll
# Needs: Solar Expanse with BepInEx 5 installed, and a modern C# compiler (csc.exe from the
# Microsoft.Net.Compilers.Toolset NuGet package, folder tasks\net472).
# Usage: .\build.ps1 [-Game "<Solar Expanse folder>"] [-Csc "<path to csc.exe>"]
param(
  [string]$Game = 'C:\Program Files (x86)\Steam\steamapps\common\Solar Expanse',
  [string]$Csc = "$PSScriptRoot\tools\roslyn\tasks\net472\csc.exe"
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Csc)) { throw "C# compiler not found at $Csc (see README, Building)" }
$m = "$Game\Solar Expanse_Data\Managed"
$b = "$Game\BepInEx\core"
$refs = @("$b\BepInEx.dll", "$b\0Harmony.dll", "$m\Assembly-CSharp.dll", "$m\UnityEngine.dll", "$m\UnityEngine.CoreModule.dll",
          "$m\UnityEngine.UI.dll", "$m\UnityEngine.UIModule.dll", "$m\Unity.TextMeshPro.dll", "$m\UnityEngine.InputLegacyModule.dll", "$m\UnityEngine.IMGUIModule.dll", "$m\Sirenix.Serialization.dll", "$m\Sirenix.Utilities.dll", "$m\Sirenix.OdinInspector.Attributes.dll", "$m\Sirenix.Serialization.Config.dll", "$m\netstandard.dll") | ? { Test-Path $_ }
$r = $refs | % { "/r:`"$_`"" }
Get-ChildItem $PSScriptRoot -Directory | ? { Test-Path "$($_.FullName)\$($_.Name).cs" } | % {
  $name = $_.Name
  New-Item -ItemType Directory -Force "$PSScriptRoot\out\$name" | Out-Null
  & $Csc /nologo /langversion:latest /target:library /optimize+ /out:"$PSScriptRoot\out\$name\$name.dll" $r (Get-ChildItem $_.FullName -Filter *.cs | % FullName)
  if ($LASTEXITCODE -ne 0) { throw "build failed: $name" }
  "built out\$name\$name.dll"
}
