<#
  Automatiskt helhetstest av Skärmtidstimer på Windows (körs i GitHub Actions med
  Windows PowerShell 5.1, samma som i Windows 10).

  Gör samma sak som en förälder: skapar ett barnkonto, kör installera.ps1, startar
  programmet, låter tiden gå ut, skriver fel och rätt lösenord, startar om, manipulerar
  sluttidsfilen och avinstallerar till sist. Skärmbilder och loggar sparas i testresultat\.
#>
$ErrorActionPreference = 'Stop'
$Root    = Split-Path -Parent $PSScriptRoot
$Pkg     = Join-Path $Root 'paket\Skarmtidstimer'
$Out     = Join-Path $Root 'testresultat'
$Exe     = Join-Path $env:ProgramFiles 'Skarmtidstimer\Skarmtidstimer.exe'
$DataDir = Join-Path $env:ProgramData 'Skarmtidstimer'
$State   = Join-Path $DataDir 'state.json'
$AppLog  = Join-Path $env:TEMP 'Skarmtidstimer.log'
$Namn    = 'Sk' + [char]0x00E4 + 'rmtidstimer'
$Losen   = 'Foralder123'
$Barn    = 'testbarn'

New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Fel = New-Object System.Collections.Generic.List[string]
$Rapport = New-Object System.Collections.Generic.List[string]

function Ok([bool]$villkor, [string]$text) {
    if ($villkor) { $rad = "OK   $text"; Write-Host $rad -ForegroundColor Green }
    else { $rad = "FEL  $text"; Write-Host $rad -ForegroundColor Red; $Fel.Add($text) }
    $Rapport.Add($rad)
}
# Om något oväntat kraschar: spara rapporten ändå och avsluta med fel.
trap {
    $Rapport.Add("KRASCH: $($_.Exception.Message) (rad $($_.InvocationInfo.ScriptLineNumber))")
    Write-Host "KRASCH: $($_.Exception.Message) (rad $($_.InvocationInfo.ScriptLineNumber))" -ForegroundColor Red
    Skarmbild 'krasch'
    Copy-Item $AppLog (Join-Path $Out 'programlogg.txt') -ErrorAction SilentlyContinue
    $Rapport | Set-Content -Path (Join-Path $Out 'rapport.txt') -Encoding UTF8
    exit 1
}
function Info([string]$text) { Write-Host "---- $text" -ForegroundColor Cyan; $Rapport.Add("---- $text") }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$script:bildNr = 0
function Skarmbild([string]$namn) {
    $script:bildNr++
    try {
        $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
        $bmp.Save((Join-Path $Out ('{0:00}-{1}.png' -f $script:bildNr, $namn)), [System.Drawing.Imaging.ImageFormat]::Png)
        $g.Dispose(); $bmp.Dispose()
    }
    catch { Write-Host "Kunde inte ta skärmbild: $($_.Exception.Message)" }
}

function AppLogg { if (Test-Path $AppLog) { Get-Content $AppLog -Raw -Encoding UTF8 } else { '' } }
function VantaPaLogg([string]$text, [int]$sek = 15, [int]$efter = 0) {
    $slut = (Get-Date).AddSeconds($sek)
    do {
        $l = AppLogg
        if ($l.Length -gt $efter -and $l.Substring($efter).Contains($text)) { return $true }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $slut)
    return $false
}
function LoggLangd { (AppLogg).Length }

function StoppaApp {
    Get-Process -Name Skarmtidstimer -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 800
}
function StartaApp([string]$argument = '--autostart') {
    $p = Start-Process -FilePath $Exe -ArgumentList $argument -PassThru
    Start-Sleep -Seconds 4
    return $p
}

# ---- Sluttidsfilen: samma HMAC som programmet (StateStore.cs) ----
$guid = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Cryptography').MachineGuid
$sha = [System.Security.Cryptography.SHA256]::Create()
$Nyckel = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("Skarmtidstimer/state/7f3c9a1e-b2d4-4c55-9e61-0d8a2f6b4c13/$guid"))
function Mac([string]$s, [string]$e, [long]$r, [long]$t, [string]$sv) {
    $h = New-Object System.Security.Cryptography.HMACSHA256 -ArgumentList (, $Nyckel)
    [Convert]::ToBase64String($h.ComputeHash([Text.Encoding]::UTF8.GetBytes("v1|$s|$e|$r|$t|$sv")))
}
function SkrivState([string]$status, [datetime]$slutUtc, [long]$kvarMs, [long]$totalMs, [switch]$Manipulerad) {
    $e = ''
    if ($status -eq 'Running') { $e = $slutUtc.ToString('o') }
    $sv = [DateTime]::UtcNow.ToString('o')
    $mac = Mac $status $e $kvarMs $totalMs $sv
    if ($Manipulerad) { $mac = [Convert]::ToBase64String((New-Object byte[] 32)) }
    $json = [ordered]@{ status = $status; endUtc = $e; remainingMs = $kvarMs; totalMs = $totalMs; savedUtc = $sv; mac = $mac } | ConvertTo-Json
    [IO.File]::WriteAllText($State, $json)
}
function LasState { Get-Content $State -Raw | ConvertFrom-Json }

function Skriv([string]$tangenter) {
    [System.Windows.Forms.SendKeys]::SendWait($tangenter)
}

# =====================================================================
Info "Miljö"
$os = Get-CimInstance Win32_OperatingSystem
Ok $true ("Windows: {0} ({1}), PowerShell {2}, session {3}, interaktiv={4}" -f $os.Caption, $os.Version, $PSVersionTable.PSVersion, (Get-Process -Id $PID).SessionId, [Environment]::UserInteractive)
Ok (Test-Path (Join-Path $Pkg 'publicerat\Release\Skarmtidstimer.exe')) "Installationspaketet innehåller exe-filen"
$sig = Get-Item (Join-Path $Pkg 'publicerat\Release\Skarmtidstimer.exe')
Ok ($sig.VersionInfo.ProductName -eq $Namn) "Exe-filens produktnamn är '$Namn' (är '$($sig.VersionInfo.ProductName)')"
try {
    $ikon = [System.Drawing.Icon]::ExtractAssociatedIcon($sig.FullName)
    $ikon.ToBitmap().Save((Join-Path $Out '00-exe-ikon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    Ok ($null -ne $ikon) "Exe-filen har en ikon (sparad som 00-exe-ikon.png)"
} catch { Ok $false "Exe-filen har en ikon: $($_.Exception.Message)" }

# =====================================================================
Info "Förbered: barnkonto och föräldralösenord"
$pw = ConvertTo-SecureString 'Barn!Konto123' -AsPlainText -Force
if (-not (Get-LocalUser -Name $Barn -ErrorAction SilentlyContinue)) {
    New-LocalUser -Name $Barn -Password $pw -PasswordNeverExpires | Out-Null
}
try { Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $Barn -ErrorAction Stop } catch { }
# Skapa kontots profil (motsvarar att barnet loggat in en gång).
try {
    $cred = New-Object System.Management.Automation.PSCredential($Barn, $pw)
    Start-Process -FilePath cmd.exe -ArgumentList '/c', 'exit' -Credential $cred -LoadUserProfile -Wait -WindowStyle Hidden
} catch { Write-Host "Kunde inte skapa profil via Start-Process: $($_.Exception.Message)" }
$profil = Get-CimInstance Win32_UserProfile | Where-Object { $_.SID -eq (Get-LocalUser $Barn).SID.Value }
Ok ($null -ne $profil) "Barnkontot '$Barn' finns och har en profil ($($profil.LocalPath))"

# Föräldralösenordet skapas här i samma format som --set-password (dess fönster kan inte fyllas i automatiskt).
New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
$salt = New-Object byte[] 16
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($salt)
$kdf = New-Object System.Security.Cryptography.Rfc2898DeriveBytes($Losen, $salt, 600000, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
$cfg = [ordered]@{ version = 1; algorithm = 'PBKDF2-SHA256'; iterations = 600000; salt = [Convert]::ToBase64String($salt); hash = [Convert]::ToBase64String($kdf.GetBytes(32)) }
[IO.File]::WriteAllText((Join-Path $DataDir 'config.json'), ($cfg | ConvertTo-Json))

# =====================================================================
Info "Installation (Windows PowerShell 5.1, som förälderns admin-PowerShell)"
$instLogg = Join-Path $Out 'installation.txt'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Pkg 'installera.ps1') -Barnkonton $Barn *>&1 | Tee-Object -FilePath $instLogg
Ok ($LASTEXITCODE -eq 0) "installera.ps1 avslutades utan fel (kod $LASTEXITCODE)"
$inst = Get-Content $instLogg -Raw
Ok ($inst -match 'installerat \(Standard\)') "Installationen rapporterar 'installerat (Standard)'"
Ok ($inst -match "avstängd för '$Barn'") "Aktivitetshanteraren rapporteras avstängd för '$Barn'"

Ok (Test-Path $Exe) "Programmet finns i $Exe"
Ok (Test-Path (Join-Path $DataDir 'config.json')) "config.json finns"
Ok (Test-Path $State) "state.json finns"
$st = LasState
Ok ($st.status -eq 'Idle') "state.json är skapad som Idle"
Ok ((Mac $st.status $st.endUtc $st.remainingMs $st.totalMs $st.savedUtc) -eq $st.mac) "state.json:s signatur stämmer med testets beräkning (samma format som programmet)"

$runVarde = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name Skarmtidstimer -ErrorAction SilentlyContinue).Skarmtidstimer
Ok ($runVarde -eq "`"$Exe`" --autostart") "Autostart för alla användare: $runVarde"

$desk = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) "$Namn.lnk"
$start = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) "$Namn.lnk"
Ok (Test-Path $desk) "Genväg på skrivbordet: $desk"
Ok (Test-Path $start) "Genväg i Start-menyn: $start"
$lnk = (New-Object -ComObject WScript.Shell).CreateShortcut($desk)
Ok ($lnk.TargetPath -eq $Exe -and $lnk.IconLocation -like "$Exe,0") "Genvägen pekar på exe-filen och dess ikon"

# Behörigheter: barnen (Users) får läsa allt, skriva state.json men inte config.json.
function UsersRattigheter($sokvag) {
    $r = 0
    foreach ($a in (Get-Acl $sokvag).Access) {
        try { $sid = $a.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value } catch { continue }
        if ($sid -eq 'S-1-5-32-545' -and $a.AccessControlType -eq 'Allow') { $r = $r -bor [int]$a.FileSystemRights }
    }
    [System.Security.AccessControl.FileSystemRights]$r
}
$W = [int][System.Security.AccessControl.FileSystemRights]::WriteData
$D = [int][System.Security.AccessControl.FileSystemRights]::Delete
$cfgRatt = UsersRattigheter (Join-Path $DataDir 'config.json')
$stRatt = UsersRattigheter $State
Ok ((([int]$cfgRatt) -band $W) -eq 0) "Barnen kan inte ändra config.json ($cfgRatt)"
Ok ((([int]$stRatt) -band $W) -ne 0) "Barnen kan skriva sluttiden i state.json, som standardläget kräver ($stRatt)"
Ok ((([int]$stRatt) -band $D) -eq 0) "Barnen kan inte ta bort state.json"
$mappRatt = UsersRattigheter $DataDir
Ok ((([int]$mappRatt) -band $W) -eq 0) "Barnen kan inte skapa filer i datamappen ($mappRatt)"

# Aktivitetshanteraren avstängd i barnets register.
$sid = (Get-LocalUser $Barn).SID.Value
$hive = 'HKU\SkTest'
& cmd.exe /c "reg load $hive `"$($profil.LocalPath)\NTUSER.DAT`" >nul 2>&1"
$tm = (& cmd.exe /c "reg query `"$hive\Software\Microsoft\Windows\CurrentVersion\Policies\System`" /v DisableTaskMgr 2>&1") -join ' '
[GC]::Collect(); & cmd.exe /c "reg unload $hive >nul 2>&1"
Ok ($tm -match 'DisableTaskMgr\s+REG_DWORD\s+0x1') "DisableTaskMgr=1 i barnets register"

# =====================================================================
Info "Programmet: start, en instans, mini-timer, förvarning"
StoppaApp
Remove-Item $AppLog -ErrorAction SilentlyContinue
$app = StartaApp '--autostart'
Ok (-not $app.HasExited) "Programmet startar med --autostart och körs"
Ok (VantaPaLogg 'Startar (--autostart)') "Loggen visar start"
Skarmbild 'autostart-ingen-timer'

$n = LoggLangd
$andra = Start-Process -FilePath $Exe -PassThru
$andra.WaitForExit(10000) | Out-Null
Ok ($andra.HasExited) "En andra instans avslutas direkt (bara en instans)"
Start-Sleep -Seconds 2
Ok (@(Get-Process -Name Skarmtidstimer).Count -eq 1) "Bara en Skarmtidstimer-process körs"
Skarmbild 'huvudfonster-via-andra-instans'

# 10-minuterstimer som har 5 min + 3 s kvar -> mini-timer och förvarning inom några sekunder.
$n = LoggLangd
SkrivState 'Running' ([DateTime]::UtcNow.AddMinutes(5).AddSeconds(3)) 0 600000
Start-Sleep -Seconds 3
Skarmbild 'mini-timer-5-min-kvar'
Ok (VantaPaLogg 'rvarning visad' 15 $n) "Förvarningen visas när 5 minuter återstår"
Start-Sleep -Milliseconds 800
Skarmbild 'forvarning'

# Kort timer (5 min totalt) -> ingen förvarning.
$n = LoggLangd
SkrivState 'Running' ([DateTime]::UtcNow.AddMinutes(4).AddSeconds(58)) 0 300000
Start-Sleep -Seconds 2
SkrivState 'Running' ([DateTime]::UtcNow.AddMinutes(5).AddSeconds(4)) 0 300000
Ok (-not (VantaPaLogg 'rvarning visad' 9 $n)) "Ingen förvarning när timern är 5 minuter eller kortare"

# =====================================================================
Info "Slutrutan"
$n = LoggLangd
SkrivState 'Running' ([DateTime]::UtcNow.AddSeconds(3)) 0 600000
Ok (VantaPaLogg 'Slutrutan visas' 15 $n) "Slutrutan visas när tiden är slut"
Ok (VantaPaLogg 'Tangentbordshook aktiv' 5 $n) "Tangentbordshooken är aktiv medan slutrutan visas"
Start-Sleep -Seconds 2
Skarmbild 'slutrutan'

Skriv 'fel{ENTER}'
Start-Sleep -Seconds 3
Ok ((LasState).status -eq 'Running') "Fel lösenord låser inte upp"
Skarmbild 'fel-losenord'

$n = LoggLangd
Skriv "$Losen{ENTER}"
Ok (VantaPaLogg 'Slutrutan st' 15 $n) "Rätt lösenord stänger slutrutan"
Ok (VantaPaLogg 'Tangentbordshook sl' 5 $n) "Tangentbordshooken släpps när slutrutan stängs"
Start-Sleep -Seconds 1
Ok ((LasState).status -eq 'Idle') "Timern är nollställd efter upplåsning"
Skarmbild 'upplast'

# =====================================================================
Info "Väntetid efter för många fel"
$n = LoggLangd
SkrivState 'Running' ([DateTime]::UtcNow.AddSeconds(2)) 0 600000
Ok (VantaPaLogg 'Slutrutan visas' 15 $n) "Slutrutan visas igen"
Start-Sleep -Seconds 2
foreach ($i in 1..3) { Skriv 'fel{ENTER}'; Start-Sleep -Seconds 3 }
Ok (VantaPaLogg 'felaktiga' 5 $n) "Tre fel ger väntetid"
Skarmbild 'vantetid'
$n2 = LoggLangd
Skriv "$Losen{ENTER}"
Start-Sleep -Seconds 4
Ok ((LasState).status -eq 'Running') "Rätt lösenord fungerar inte under väntetiden"
Write-Host "Väntar ut väntetiden (30 s) …"
Start-Sleep -Seconds 30
# Fältet är avstängt under väntetiden; klicka in fokus igen genom att trycka Tab.
Skriv '{TAB}+{TAB}'
Skriv "$Losen{ENTER}"
Ok (VantaPaLogg 'Slutrutan st' 15 $n2) "Rätt lösenord fungerar efter väntetiden"

# =====================================================================
Info "Omstart: nedräkningen fortsätter"
SkrivState 'Running' ([DateTime]::UtcNow.AddMinutes(42)) 0 2700000
Start-Sleep -Seconds 3
StoppaApp
$n = LoggLangd
$app = StartaApp '--autostart'
Ok (-not $app.HasExited) "Programmet startar igen efter att ha avslutats"
Ok ((LasState).status -eq 'Running') "Sluttiden finns kvar efter omstart"
Ok (-not (AppLogg).Substring($n).Contains('Slutrutan visas')) "Ingen slutruta när tid finns kvar"
Skarmbild 'efter-omstart-tid-kvar'

Info "Omstart när tiden redan gått ut"
StoppaApp
SkrivState 'Running' ([DateTime]::UtcNow.AddMinutes(-3)) 0 1800000
$n = LoggLangd
$app = StartaApp '--autostart'
Ok (VantaPaLogg 'Slutrutan visas' 10 $n) "Slutrutan visas direkt vid start om tiden redan gått ut"
Start-Sleep -Seconds 2
Skarmbild 'utgangen-vid-start'
$n = LoggLangd
Skriv "$Losen{ENTER}"
Ok (VantaPaLogg 'Slutrutan st' 15 $n) "Upplåsning fungerar efter omstart"

Info "Manipulerad sluttidsfil"
StoppaApp
SkrivState 'Running' ([DateTime]::UtcNow.AddHours(5)) 0 18000000 -Manipulerad
$n = LoggLangd
$app = StartaApp '--autostart'
Ok (VantaPaLogg 'Slutrutan visas' 10 $n) "En manipulerad state.json räknas som att tiden är slut"
Start-Sleep -Seconds 2
$n = LoggLangd
Skriv "$Losen{ENTER}"
Ok (VantaPaLogg 'Slutrutan st' 15 $n) "Upplåsning fungerar efter manipulation"
$st = LasState
Ok ($st.status -eq 'Idle' -and (Mac $st.status $st.endUtc $st.remainingMs $st.totalMs $st.savedUtc) -eq $st.mac) "state.json är giltig igen efter upplåsning"

StoppaApp
Copy-Item $AppLog (Join-Path $Out 'programlogg.txt') -ErrorAction SilentlyContinue

# =====================================================================
Info "Avinstallation"
$avLogg = Join-Path $Out 'avinstallation.txt'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Pkg 'avinstallera.ps1') -Tyst -AterstallAktivitetshanteraren -TaBortData *>&1 | Tee-Object -FilePath $avLogg
Ok (-not (Test-Path $Exe)) "Programmet är borttaget"
Ok (-not (Test-Path $DataDir)) "Datamappen är borttagen"
Ok (-not (Test-Path $desk) -and -not (Test-Path $start)) "Genvägarna är borttagna"
$runKvar = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name Skarmtidstimer -ErrorAction SilentlyContinue)
Ok ($null -eq $runKvar) "Autostarten är borttagen"
& cmd.exe /c "reg load $hive `"$($profil.LocalPath)\NTUSER.DAT`" >nul 2>&1"
$tm = (& cmd.exe /c "reg query `"$hive\Software\Microsoft\Windows\CurrentVersion\Policies\System`" /v DisableTaskMgr 2>&1") -join ' '
[GC]::Collect(); & cmd.exe /c "reg unload $hive >nul 2>&1"
Ok ($tm -notmatch 'DisableTaskMgr\s+REG_DWORD\s+0x1') "Aktivitetshanteraren är påslagen igen för barnet"

# =====================================================================
$Rapport | Set-Content -Path (Join-Path $Out 'rapport.txt') -Encoding UTF8
Write-Host ""
if ($Fel.Count -eq 0) { Write-Host "ALLA TESTER GICK IGENOM" -ForegroundColor Green; exit 0 }
Write-Host "$($Fel.Count) TEST MISSLYCKADES:" -ForegroundColor Red
$Fel | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
exit 1
