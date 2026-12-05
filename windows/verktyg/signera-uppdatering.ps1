<#
  Skapar uppdatering-windows.json: version, adress, SHA-256 och signatur (ECDSA P-256).
  Körs av bygget på GitHub (PowerShell 7) med den privata nyckeln i miljövariabeln
  UPPDATERING_NYCKEL, som kommer från GitHub Actions-secreten med samma namn.
  Programmet kontrollerar signaturen med den publika nyckeln i src/Core/Updater.cs.

  pwsh verktyg/signera-uppdatering.ps1 -Fil Skarmtidstimer-Setup.exe -Version 1.0.20 -Url https://… -Ut uppdatering-windows.json
#>
param(
    [Parameter(Mandatory)][string]$Fil,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Url,
    [Parameter(Mandatory)][string]$Ut
)
$ErrorActionPreference = 'Stop'
if (-not $env:UPPDATERING_NYCKEL) { throw 'UPPDATERING_NYCKEL saknas.' }
$sha = (Get-FileHash -Path $Fil -Algorithm SHA256).Hash.ToLowerInvariant()
$ec = [System.Security.Cryptography.ECDsa]::Create()
$ec.ImportFromPem($env:UPPDATERING_NYCKEL)
$text = "skarmtidstimer-windows|$Version|$sha"
$sig = [Convert]::ToBase64String($ec.SignData([Text.Encoding]::UTF8.GetBytes($text), [Security.Cryptography.HashAlgorithmName]::SHA256))
[ordered]@{ version = $Version; url = $Url; sha256 = $sha; signatur = $sig } | ConvertTo-Json | Set-Content -Path $Ut -Encoding utf8NoBOM
Write-Host "Signerad: $Ut ($Version, $sha)"
