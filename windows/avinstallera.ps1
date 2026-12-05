#Requires -RunAsAdministrator
<# Tar bort Skärmtidstimer. Kör i PowerShell som administratör.
   Utan växlar frågar skriptet. -Tyst svarar nej på allt som inte anges med växlarna nedan. #>
param(
    [switch]$Tyst,
    [switch]$AterstallAktivitetshanteraren,
    [switch]$TaBortData
)
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'verktyg\barnkonton.ps1')
$Visningsnamn = 'Sk' + [char]0x00E4 + 'rmtidstimer'
$InstallDir   = Join-Path $env:ProgramFiles 'Skarmtidstimer'
$DataDir      = Join-Path $env:ProgramData 'Skarmtidstimer'

if (Get-Service -Name 'Skarmtidstimer' -ErrorAction SilentlyContinue) {
    Stop-Service -Name 'Skarmtidstimer' -Force -ErrorAction SilentlyContinue
    & sc.exe delete Skarmtidstimer | Out-Null
    Start-Sleep -Seconds 2
}
Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'Skarmtidstimer' -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'Skarmtidstimer-uppdatering' -Confirm:$false -ErrorAction SilentlyContinue
Remove-Item -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Skarmtidstimer' -Recurse -ErrorAction SilentlyContinue
Get-Process -Name 'Skarmtidstimer' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
# Via cmd.exe: Windows PowerShell 5.1 gör annars "processen hittades inte" till ett stoppande fel.
& cmd.exe /c "taskkill /F /IM Skarmtidstimer.exe >nul 2>&1"
Start-Sleep -Milliseconds 800

foreach ($dir in @([Environment]::GetFolderPath('CommonDesktopDirectory'), [Environment]::GetFolderPath('CommonPrograms'))) {
    Remove-Item -Path (Join-Path $dir "$Visningsnamn.lnk") -ErrorAction SilentlyContinue
}
Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue

$svar = if ($Tyst -or $AterstallAktivitetshanteraren) { if ($AterstallAktivitetshanteraren) { 'j' } else { 'n' } }
        else { Read-Host "Slå på Aktivitetshanteraren igen för alla vanliga konton? (j/n)" }
if ($svar -eq 'j') {
    foreach ($u in Get-Barnkandidater) {
        try { if (Set-Aktivitetshanteraren -Konto $u.Name -Avstangd $false) { Write-Host "Aktivitetshanteraren påslagen för '$($u.Name)'." } }
        catch { Write-Warning "Kunde inte ändra '$($u.Name)': $($_.Exception.Message)" }
    }
}

$svar = if ($Tyst -or $TaBortData) { if ($TaBortData) { 'j' } else { 'n' } }
        else { Read-Host "Ta även bort lösenord och sparad sluttid i $DataDir? (j/n)" }
if ($svar -eq 'j') { Remove-Item -Path $DataDir -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "$Visningsnamn är avinstallerat." -ForegroundColor Green
