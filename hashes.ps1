# Writes SHA256SUMS.txt for every DLL under a release folder and prints a Markdown table for the release notes.
# Usage: .\hashes.ps1 -Path <release folder> [-Out <SHA256SUMS.txt>]
# Check a download: (Get-FileHash <file.dll> -Algorithm SHA256).Hash and compare with the release's SHA256SUMS.txt.
param([Parameter(Mandatory = $true)][string]$Path, [string]$Out = (Join-Path $Path 'SHA256SUMS.txt'))
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path $Path).Path.TrimEnd('\')
$rows = Get-ChildItem $root -Recurse -Filter *.dll | Sort-Object FullName | % {
  [pscustomobject]@{ Hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); File = $_.FullName.Substring($root.Length + 1).Replace('\', '/') }
}
[IO.File]::WriteAllText($Out, (($rows | % { "$($_.Hash)  $($_.File)" }) -join "`n") + "`n", (New-Object Text.UTF8Encoding $false))
"| File | SHA-256 |"
"|---|---|"
$rows | % { "| ``$($_.File)`` | ``$($_.Hash)`` |" }
