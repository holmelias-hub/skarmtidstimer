#Requires -RunAsAdministrator
<#
  Installerar Skärmtidstimer.

  Kör i PowerShell som administratör (från föräldrakontot):
      .\installera.ps1                                  # standardläge, frågar vilka konton som är barnens
      .\installera.ps1 -Barnkonton "Alva","Theo"        # anger barnens konton direkt
      .\installera.ps1 -Lage Skyddat                    # byt till skyddat läge senare om det behövs
      .\installera.ps1 -Kopplingskod ABCD-1234          # koppla till telefonappen direkt
      .\installera.ps1 -IngaUppdateringar               # utan automatiska uppdateringar

  Enklast är Skarmtidstimer-Setup.exe, som kör det här skriptet med valen från en guide.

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
    [switch]$HoppaOverBarnkonton,

    # Kod från telefonappen ("Koppla en dator"). Utelämnas = fråga.
    [string]$Kopplingskod,

    # Hoppa över kopplingen till telefonappen.
    [switch]$HoppaOverKoppling,

    # Stäng av de automatiska uppdateringarna.
    [switch]$IngaUppdateringar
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

# Programmet kräver .NET 10 Desktop Runtime. Skarmtidstimer-Setup.exe installerar den innan skriptet körs.
$dotnet = Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App'
if (-not (Get-ChildItem $dotnet -Directory -Filter '10.*' -ErrorAction SilentlyContinue)) {
    throw ".NET 10 Desktop Runtime saknas. Använd Skarmtidstimer-Setup.exe (som installerar den) eller hämta den från https://dotnet.microsoft.com/download/dotnet/10.0"
}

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

# 5. Dagens tid (usage.json). state.json hörde till den gamla timern som ställdes vid datorn.
Remove-Item (Join-Path $DataDir 'state.json') -Force -ErrorAction SilentlyContinue
$p = Start-Process -FilePath $Exe -ArgumentList '--init-state' -Wait -PassThru
if ($p.ExitCode -ne 0) { Write-Warning "Kunde inte skapa usage.json (se %TEMP%\Skarmtidstimer.log)." }
$sokvag = Join-Path $DataDir 'usage.json'
if (Test-Path $sokvag) {
    & icacls.exe $sokvag /reset | Out-Null   # ta bort tidigare särskilda rättigheter
    if ($Lage -eq 'Standard') {
        # Programmet körs som barnet och måste kunna spara dagens tid: läs + skriv, men inte ta bort
        # eller ändra behörigheter. Filen är signerad, så handgjorda ändringar låser datorn.
        & icacls.exe $sokvag /grant "${USERS}:(RX,W)" | Out-Null
    }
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

# 9. Koppla till telefonappen (dagsgräns per barn, styrs från telefonen)
$enhet = Join-Path $DataDir 'enhet.json'
if (-not $HoppaOverKoppling) {
    if (-not $Kopplingskod) {
        Write-Host ""
        if (Test-Path $enhet) {
            $barn = try { (Get-Content $enhet -Raw | ConvertFrom-Json).childName } catch { '?' }
            Write-Host "Datorn är redan kopplad till telefonappen ($barn)." -ForegroundColor Cyan
            $Kopplingskod = Read-Host "Skriv en ny kod för att koppla om, eller tryck Enter för att behålla"
        }
        else {
            Write-Host "Vill du styra skärmtiden från telefonen? Öppna appen, välj barnet och tryck på 'Koppla en dator'." -ForegroundColor Cyan
            $Kopplingskod = Read-Host "Skriv koden som visas (eller tryck Enter för att hoppa över)"
        }
    }
    if ($Kopplingskod) {
        $kopplaArgs = @('--koppla', $Kopplingskod.Trim(), '--namn', "`"$env:COMPUTERNAME`"")
        if ($Barnkonton) { $kopplaArgs += @('--konton', "`"$(($Barnkonton | ForEach-Object { $_ }) -join ',')`"") }
        $p = Start-Process -FilePath $Exe -ArgumentList $kopplaArgs -Wait -PassThru
        if ($p.ExitCode -eq 0) {
            $barn = (Get-Content $enhet -Raw | ConvertFrom-Json).childName
            Write-Host "Datorn är kopplad till $barn." -ForegroundColor Green
            if (-not $Barnkonton) { Write-Host "Dagsgränsen gäller alla konton utan administratörsrätt på den här datorn." }
        }
        else {
            Write-Warning "Kopplingen misslyckades. Kontrollera koden och internet, och försök igen med: `"$Exe`" --koppla"
            $logg = Join-Path $env:TEMP 'Skarmtidstimer.log'
            if (Test-Path $logg) { Get-Content $logg -Tail 3 | ForEach-Object { Write-Host "  $_" } }
        }
    }
}

# 10. Automatiska uppdateringar: en schemalagd aktivitet som SYSTEM, varje dag kl. 12 och 10 min efter start.
#     Programmet installerar bara versioner som är signerade av bygget på GitHub (se Updater.cs).
$UppdTask = 'Skarmtidstimer-uppdatering'
if ($IngaUppdateringar) {
    Unregister-ScheduledTask -TaskName $UppdTask -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "Automatiska uppdateringar är avstängda."
}
else {
    $start = New-ScheduledTaskTrigger -AtStartup
    $start.Delay = 'PT10M'
    $trig = @((New-ScheduledTaskTrigger -Daily -At '12:00'), $start)
    $act = New-ScheduledTaskAction -Execute $Exe -Argument '--uppdatera'
    $prin = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $set = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit (New-TimeSpan -Minutes 30)
    Register-ScheduledTask -TaskName $UppdTask -Action $act -Trigger $trig -Principal $prin -Settings $set `
        -Description "Hämtar nya versioner av $Visningsnamn." -Force | Out-Null
    Write-Host "Automatiska uppdateringar: varje dag kl. 12 och vid start."
}

# 11. Microsoft Update ("uppdateringar för andra Microsoft-produkter"): då håller Windows Update
#     även .NET uppdaterat med säkerhetsuppdateringar.
try {
    $sm = New-Object -ComObject Microsoft.Update.ServiceManager
    $null = $sm.AddService2('7971f918-a847-4430-9279-4a52d1efe18d', 7, '')
    Write-Host "Windows Update håller även .NET uppdaterat (uppdateringar för andra Microsoft-produkter är på)."
}
catch {
    Write-Warning "Kunde inte slå på uppdateringar för andra Microsoft-produkter ($($_.Exception.Message)). Gör det i Inställningar, Windows Update, Avancerade alternativ."
}

# 12. Visas under Inställningar → Appar, där det också går att avinstallera.
$Avinst = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Skarmtidstimer'
$ver = (Get-Item $Exe).VersionInfo
New-Item -Path $Avinst -Force | Out-Null
foreach ($v in @(
        @('DisplayName', $Visningsnamn), @('DisplayIcon', "$Exe,0"), @('Publisher', $Visningsnamn),
        @('DisplayVersion', "$($ver.FileMajorPart).$($ver.FileMinorPart).$($ver.FileBuildPart)"),
        @('InstallLocation', $InstallDir), @('UninstallString', "`"$Exe`" --avinstallera"))) {
    Set-ItemProperty -Path $Avinst -Name $v[0] -Value $v[1]
}
Set-ItemProperty -Path $Avinst -Name 'NoModify' -Value 1 -Type DWord
Set-ItemProperty -Path $Avinst -Name 'NoRepair' -Value 1 -Type DWord

Write-Host ""
Write-Host "$Visningsnamn är installerat ($Lage)." -ForegroundColor Green
if ($Lage -eq 'Standard') {
    Write-Host "Logga ut och in (eller starta om) så startar programmet automatiskt."
    Write-Host "Barn som var inloggade under installationen behöver logga ut och in för att spärren ska gälla."
}
