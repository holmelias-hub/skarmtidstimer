#Requires -RunAsAdministrator
<#
  Installerar Skärmtidstimer.

  Kör i PowerShell som administratör (från föräldrakontot):
      .\installera.ps1                                  # standardläge, frågar vilka konton som är barnens
      .\installera.ps1 -Barnkonton "Alva","Theo"        # anger barnens konton direkt
      .\installera.ps1 -Lage Skyddat                    # byt till skyddat läge senare om det behövs

  Standard = programmet startar vid inloggning och körs som den inloggade användaren.
  Skyddat  = en Windows-tjänst startar programmet med SYSTEM-behörighet i varje
             session och startar om det om det avslutas. Se README för för- och nackdelar.
#>
param(
    [ValidateSet('Standard', 'Skyddat')]
    [string]$Lage = 'Standard',

    # Konton där Aktivitetshanteraren ska stängas av. Utelämnas = fråga.
    [string[]]$Barnkonton,

    # Hoppa över frågan om barnkonton.
    [switch]$HoppaOverBarnkonton
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'verktyg\barnkonton.ps1')

$Visningsnamn = 'Sk' + [char]0x00E4 + 'rmtidstimer'       # "Skärmtidstimer"
$InstallDir   = Join-Path $env:ProgramFiles 'Skarmtidstimer'
$DataDir      = Join-Path $env:ProgramData 'Skarmtidstimer'
$Exe          = Join-Path $InstallDir 'Skarmtidstimer.exe'
$Kalla        = Join-Path $PSScriptRoot 'publicerat\Release\Skarmtidstimer.exe'
$TjanstNamn   = 'Skarmtidstimer'
$RunKey       = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'

# Välkända SID:ar (fungerar oavsett språk på Windows)
$SYSTEM = '*S-1-5-18'
$ADMINS = '*S-1-5-32-544'
$USERS  = '*S-1-5-32-545'

if (-not (Test-Path $Kalla)) { throw "Hittar inte $Kalla. Kör först .\bygg.ps1" }

Write-Host "Installerar i läget: $Lage" -ForegroundColor Cyan

# 1. Stoppa det som redan körs
$svc = Get-Service -Name $TjanstNamn -ErrorAction SilentlyContinue
if ($svc) {
    Write-Host "Stoppar befintlig tjänst …"
    if ($svc.Status -ne 'Stopped') { Stop-Service -Name $TjanstNamn -Force -ErrorAction SilentlyContinue }
    & sc.exe delete $TjanstNamn | Out-Null
    Start-Sleep -Seconds 2
}
Get-Process -Name 'Skarmtidstimer' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
# Via cmd.exe: Windows PowerShell 5.1 gör annars "processen hittades inte" till ett stoppande fel.
& cmd.exe /c "taskkill /F /IM Skarmtidstimer.exe >nul 2>&1"
Start-Sleep -Milliseconds 800

# 2. Kopiera programmet
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path $Kalla -Destination $Exe -Force
Write-Host "Programmet kopierat till $Exe"

# 3. Datamapp med behörigheter: alla får läsa, bara administratörer och SYSTEM får ändra
New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $DataDir 'runtime') | Out-Null
& icacls.exe $DataDir /inheritance:r /grant:r "${SYSTEM}:(OI)(CI)F" "${ADMINS}:(OI)(CI)F" "${USERS}:(OI)(CI)RX" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "icacls misslyckades för $DataDir" }

# 4. Föräldralösenord (config.json) om det inte redan finns
$cfg = Join-Path $DataDir 'config.json'
if (-not (Test-Path $cfg)) {
    Write-Host "Välj föräldralösenordet i fönstret som öppnas …"
    Start-Process -FilePath $Exe -ArgumentList '--set-password' -Wait
}
if (-not (Test-Path $cfg)) {
    Write-Warning "Inget lösenord valdes. Timern kan inte startas förrän du kör: `"$Exe`" --set-password"
}

# 5. Sluttidsfilen (state.json)
$p = Start-Process -FilePath $Exe -ArgumentList '--init-state' -Wait -PassThru
if ($p.ExitCode -ne 0) { Write-Warning "Kunde inte skapa state.json (se %TEMP%\Skarmtidstimer.log)." }
$state = Join-Path $DataDir 'state.json'
& icacls.exe $state /reset | Out-Null   # ta bort tidigare särskilda rättigheter
if ($Lage -eq 'Standard') {
    # Programmet körs som barnet och måste kunna spara sluttiden: läs + skriv, men inte ta bort
    # eller ändra behörigheter. Filen är signerad, så handgjorda ändringar låser datorn.
    & icacls.exe $state /grant "${USERS}:(RX,W)" | Out-Null
}

# 6. Automatisk start
if ($Lage -eq 'Standard') {
    Set-ItemProperty -Path $RunKey -Name 'Skarmtidstimer' -Value "`"$Exe`" --autostart"
    Write-Host "Startar automatiskt vid inloggning för alla användare (HKLM\...\Run)."
}
else {
    Remove-ItemProperty -Path $RunKey -Name 'Skarmtidstimer' -ErrorAction SilentlyContinue
    New-Service -Name $TjanstNamn -BinaryPathName "`"$Exe`" --service" -DisplayName $Visningsnamn `
        -Description "Startar $Visningsnamn i varje inloggad session." -StartupType Automatic | Out-Null
    # .NET packar upp sina filer i en mapp som barnen inte kan skriva i.
    New-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$TjanstNamn" -Name 'Environment' `
        -PropertyType MultiString -Value @("DOTNET_BUNDLE_EXTRACT_BASE_DIR=$(Join-Path $DataDir 'runtime')") -Force | Out-Null
    & sc.exe failure $TjanstNamn reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null
    Start-Service -Name $TjanstNamn
    Write-Host "Tjänsten '$TjanstNamn' är installerad och startad."
}

# 7. Genvägar på skrivbordet och i Start-menyn (för alla användare)
$shell = New-Object -ComObject WScript.Shell
foreach ($dir in @([Environment]::GetFolderPath('CommonDesktopDirectory'), [Environment]::GetFolderPath('CommonPrograms'))) {
    $lnk = $shell.CreateShortcut((Join-Path $dir "$Visningsnamn.lnk"))
    $lnk.TargetPath = $Exe
    $lnk.WorkingDirectory = $InstallDir
    $lnk.IconLocation = "$Exe,0"
    $lnk.Description = $Visningsnamn
    $lnk.Save()
}
Write-Host "Genvägar skapade på skrivbordet och i Start-menyn."

# 8. Stäng av Aktivitetshanteraren för barnens konton (så att de inte kan avsluta programmet)
if (-not $HoppaOverBarnkonton) {
    if (-not $Barnkonton) {
        $kandidater = @(Get-Barnkandidater)
        if ($kandidater.Count -gt 0) {
            Write-Host ""
            Write-Host "Vilka konton är barnens? Där stängs Aktivitetshanteraren av." -ForegroundColor Cyan
            for ($i = 0; $i -lt $kandidater.Count; $i++) { Write-Host "  $($i + 1)) $($kandidater[$i].Name)" }
            $svar = Read-Host "Skriv nummer med komma emellan (t.ex. 1,2), 'a' för alla, eller Enter för inga"
            if ($svar -eq 'a') { $Barnkonton = $kandidater.Name }
            elseif ($svar) {
                $Barnkonton = foreach ($n in ($svar -split '[,\s]+' | Where-Object { $_ })) {
                    $idx = 0
                    if ([int]::TryParse($n, [ref]$idx) -and $idx -ge 1 -and $idx -le $kandidater.Count) { $kandidater[$idx - 1].Name }
                    else { Write-Warning "Hoppar över ogiltigt val: $n" }
                }
            }
        }
        else {
            Write-Host "Hittade inga vanliga (icke-admin) konton att spärra Aktivitetshanteraren för."
        }
    }
    foreach ($konto in $Barnkonton) {
        try {
            if (Set-Aktivitetshanteraren -Konto $konto -Avstangd $true) {
                Write-Host "Aktivitetshanteraren avstängd för '$konto'."
            }
        }
        catch {
            Write-Warning "Kunde inte ändra '$konto': $($_.Exception.Message)"
        }
    }
}

Write-Host ""
Write-Host "$Visningsnamn är installerat ($Lage)." -ForegroundColor Green
if ($Lage -eq 'Standard') {
    Write-Host "Logga ut och in (eller starta om) så startar programmet automatiskt."
    Write-Host "Barn som var inloggade under installationen behöver logga ut och in för att spärren ska gälla."
}
