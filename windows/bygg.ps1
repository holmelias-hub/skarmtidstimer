<#
  Bygger Skärmtidstimer.

  .\bygg.ps1            -> publicerat\Release\Skarmtidstimer.exe        (programmet, cirka 1 MB, kräver .NET 10 Desktop Runtime)
                        publicerat\Setup\Skarmtidstimer-Setup.exe     (installationen, med .NET inbyggt)
  .\bygg.ps1 -Test      -> publicerat\Test\Skarmtidstimer.exe           (testläge: sekunder + nödutgång)
  .\bygg.ps1 -Version 1.0.20   versionsnumret som uppdateringarna jämför

  Kräver .NET 10 SDK:  winget install Microsoft.DotNet.SDK.10
#>
param([switch]$Test, [string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'

$config = if ($Test) { 'Debug' } else { 'Release' }
$namn   = if ($Test) { 'Test' } else { 'Release' }
$out    = Join-Path $PSScriptRoot "publicerat\$namn"
$proj   = Join-Path $PSScriptRoot 'src\Skarmtidstimer.csproj'

# Programfilen: utan inbyggt .NET (kräver .NET Desktop Runtime, som installationen lägger in).
dotnet publish $proj -c $config -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -p:DebugType=None `
    -p:Version=$Version `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "Bygget misslyckades." }
$app = Join-Path $out 'Skarmtidstimer.exe'

if (-not $Test) {
    # Skarmtidstimer-Setup.exe: med .NET inbyggt så att den startar på en dator utan .NET.
    # Den installerar .NET från Microsoft och lägger in den lilla programfilen ovan.
    $setup = Join-Path $PSScriptRoot 'publicerat\Setup'
    dotnet publish $proj -c $config -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -p:Version=$Version `
        "-p:AppExe=$app" `
        -o $setup
    if ($LASTEXITCODE -ne 0) { throw "Bygget av Setup misslyckades." }
    Move-Item -Force (Join-Path $setup 'Skarmtidstimer.exe') (Join-Path $setup 'Skarmtidstimer-Setup.exe')
    Write-Host "Klart: $(Join-Path $setup 'Skarmtidstimer-Setup.exe')" -ForegroundColor Green
}

Write-Host ""
Write-Host "Klart: $(Join-Path $out 'Skarmtidstimer.exe')" -ForegroundColor Green
if ($Test) { Write-Host "OBS: detta är TESTLÄGET (sekunder + nödutgång). Installera inte det på barnens dator." -ForegroundColor Yellow }
