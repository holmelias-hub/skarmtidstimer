<#
  Skapar uppdatering-windows.json: version, adress, SHA-256 och signatur (ECDSA P-256).
  Körs av bygget på GitHub (PowerShell 7) med den privata nyckeln i miljövariabeln
  UPPDATERING_NYCKEL, som kommer från GitHub Actions-secreten med samma namn.
  Programmet kontrollerar signaturen med den publika nyckeln i src/Core/Updater.cs.

  -Fil/-Url:          den stora filen med .NET inbyggt (Setup.exe). Äldre versioner läser bara den.
  -SmalFil/-SmalUrl:  den lilla programfilen utan .NET (fältet "smal"), som nyare versioner väljer.

  pwsh verktyg/signera-uppdatering.ps1 -Fil Skarmtidstimer-Setup.exe -Url https://… -SmalFil Skarmtidstimer.exe -SmalUrl https://… -Version 1.0.20 -Ut uppdatering-windows.json
#>
param(
    [Parameter(Mandatory)][string]$Fil,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Url,
    [Parameter(Mandatory)][string]$Ut,
    [string]$SmalFil,
    [string]$SmalUrl
)
$ErrorActionPreference = 'Stop'
if (-not $env:UPPDATERING_NYCKEL) { throw 'UPPDATERING_NYCKEL saknas.' }
$ec = [System.Security.Cryptography.ECDsa]::Create()
$ec.ImportFromPem($env:UPPDATERING_NYCKEL)
function Signera([string]$fil) {
    $sha = (Get-FileHash -Path $fil -Algorithm SHA256).Hash.ToLowerInvariant()
    $text = "skarmtidstimer-windows|$Version|$sha"
    $sig = [Convert]::ToBase64String($ec.SignData([Text.Encoding]::UTF8.GetBytes($text), [Security.Cryptography.HashAlgorithmName]::SHA256))
    return $sha, $sig
}
$sha, $sig = Signera $Fil
$m = [ordered]@{ version = $Version; url = $Url; sha256 = $sha; signatur = $sig }
if ($SmalFil) {
    $s2, $g2 = Signera $SmalFil
    $m.smal = [ordered]@{ url = $SmalUrl; sha256 = $s2; signatur = $g2 }
}
$m | ConvertTo-Json | Set-Content -Path $Ut -Encoding utf8NoBOM
Write-Host "Signerad: $Ut ($Version, $sha$(if ($SmalFil) { ", liten fil $s2" }))"
