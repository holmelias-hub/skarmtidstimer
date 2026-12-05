<#
  Bygger Skärmtidstimer som en enda fristående .exe (self-contained, single-file).

  .\bygg.ps1            -> publicerat\Release\Skarmtidstimer.exe   (riktig version)
  .\bygg.ps1 -Test      -> publicerat\Test\Skarmtidstimer.exe      (testläge: sekunder + nödutgång)
  .\bygg.ps1 -Version 1.0.20   versionsnumret som uppdateringarna jämför

  Kräver .NET 8 SDK:  winget install Microsoft.DotNet.SDK.8
#>
param([switch]$Test, [string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'

$config = if ($Test) { 'Debug' } else { 'Release' }
$namn   = if ($Test) { 'Test' } else { 'Release' }
$out    = Join-Path $PSScriptRoot "publicerat\$namn"
$proj   = Join-Path $PSScriptRoot 'src\Skarmtidstimer.csproj'

dotnet publish $proj -c $config -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:Version=$Version `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "Bygget misslyckades." }

Write-Host ""
Write-Host "Klart: $(Join-Path $out 'Skarmtidstimer.exe')" -ForegroundColor Green
if ($Test) { Write-Host "OBS: detta är TESTLÄGET (sekunder + nödutgång). Installera inte det på barnens dator." -ForegroundColor Yellow }
