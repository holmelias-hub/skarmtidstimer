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

# Låtsasserver i stället för Supabase (samma två funktioner som datorn anropar).
$MockDir = Join-Path $env:TEMP 'skt-mock'
New-Item -ItemType Directory -Force -Path $MockDir | Out-Null
$MockState = Join-Path $MockDir 'tillstand.json'
$MockLog = Join-Path $MockDir 'anrop.txt'
function SattMock([int]$minuter = 30, [int]$extra = 0, [bool]$last = $false, [long]$andra = 0, [string]$andrad = '') {
    $m = [ordered]@{ minuter = $minuter; extra = $extra; last = $last; andra = $andra; andrad = $andrad; mine = 0 }
    if (Test-Path $MockState) { try { $m.mine = [long](Get-Content $MockState -Raw | ConvertFrom-Json).mine } catch { } }
    [IO.File]::WriteAllText($MockState, ($m | ConvertTo-Json))
}
SattMock
$mockJob = Start-Job -ArgumentList $MockDir -ScriptBlock {
    param($dir)
    $l = New-Object System.Net.HttpListener
    $l.Prefixes.Add('http://127.0.0.1:8977/')
    $l.Start()
    while ($true) {
        $ctx = $l.GetContext()
        $body = (New-Object IO.StreamReader($ctx.Request.InputStream, [Text.Encoding]::UTF8)).ReadToEnd()
        $path = $ctx.Request.Url.AbsolutePath
        Add-Content -Path (Join-Path $dir 'anrop.txt') -Value "$(Get-Date -Format HH:mm:ss) $path $body apikey=$($ctx.Request.Headers['apikey'])"
        $req = $body | ConvertFrom-Json
        $tfil = Join-Path $dir 'tillstand.json'
        $s = Get-Content $tfil -Raw | ConvertFrom-Json
        $kod = 200
        if ($path -like '*/rpc/device_pair') {
            if ($req.p_code -ne 'TEST-1234') { $kod = 400; $svar = @{ message = 'Koden är fel eller har gått ut' } }
            else { $svar = @{ device_id = 'dev-1'; token = 'tok-1'; child_name = 'Testbarn' } }
        }
        elseif ($path -like '*/rpc/device_sync') {
            if ($req.p_token -ne 'tok-1') { $kod = 400; $svar = @{ message = 'Datorn är inte kopplad' } }
            else {
                $mine = [Math]::Max([long]$s.mine, [long]$req.p_seconds)
                $s.mine = $mine
                [IO.File]::WriteAllText($tfil, ($s | ConvertTo-Json))
                $andrad = $null
                if ($s.andrad) { $andrad = $s.andrad }
                $svar = [ordered]@{ child_name = 'Testbarn'; weekday_minutes = $s.minuter; weekend_minutes = $s.minuter; day = $req.p_day
                    extra_minutes = $s.extra; locked = $s.last; changed_at = $andrad; used_seconds = $mine + [long]$s.andra; my_seconds = $mine; server_time = [DateTime]::UtcNow.ToString('o') }
            }
        }
        else { $kod = 404; $svar = @{ message = 'okänd' } }
        $bytes = [Text.Encoding]::UTF8.GetBytes(($svar | ConvertTo-Json -Compress))
        $ctx.Response.StatusCode = $kod
        $ctx.Response.ContentType = 'application/json; charset=utf-8'
        $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
        $ctx.Response.Close()
    }
}
$env:SKARMTIDSTIMER_API_URL = 'http://127.0.0.1:8977'
Start-Sleep -Seconds 3
Ok ($mockJob.State -eq 'Running') "Låtsasservern för telefonappen körs ($($mockJob.State))"

# =====================================================================
Info "Installation med Skarmtidstimer-Setup.exe (kör installera.ps1 i Windows PowerShell 5.1)"
$instLogg = Join-Path $Out 'installation.txt'
$Setup = Join-Path $Root 'paket\Skarmtidstimer-Setup.exe'
Ok (Test-Path $Setup) "Skarmtidstimer-Setup.exe finns"
# Guiden (utan --tyst): fönstret visas och hittar barnkontot. Stängs utan att installera.
$guide = Start-Process -FilePath $Setup -PassThru
Start-Sleep -Seconds 12
Skarmbild 'installationsguiden'
Ok (-not $guide.HasExited) "Installationsguiden öppnas"
Stop-Process -Id $guide.Id -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
$sp = Start-Process -FilePath $Setup -ArgumentList '--tyst', '--barn', $Barn, '--kod', 'TEST-1234' -Wait -PassThru
Copy-Item (Join-Path $env:TEMP 'Skarmtidstimer-installation.log') $instLogg -ErrorAction SilentlyContinue
Ok ($sp.ExitCode -eq 0) "Skarmtidstimer-Setup.exe --tyst avslutades utan fel (kod $($sp.ExitCode))"
$inst = Get-Content $instLogg -Raw -Encoding UTF8
Get-Content $instLogg -Encoding UTF8 | ForEach-Object { Write-Host "  | $_" }
Ok ($inst -match 'installerat \(Standard\)') "Installationen rapporterar 'installerat (Standard)'"
Ok ($inst -match "avstängd för '$Barn'") "Aktivitetshanteraren rapporteras avstängd för '$Barn'"
Ok ($inst -match 'kopplad till Testbarn') "Installationen kopplar datorn till telefonappen med koden"
$Enhet = Join-Path $DataDir 'enhet.json'
$Usage = Join-Path $DataDir 'usage.json'
$en = Get-Content $Enhet -Raw | ConvertFrom-Json
Ok ($en.childName -eq 'Testbarn' -and $en.token -eq 'tok-1' -and @($en.accounts).Count -eq 1 -and $en.accounts[0] -eq (Get-LocalUser $Barn).SID.Value) "enhet.json gäller barnkontot '$Barn' ($(@($en.accounts) -join ','))"
Ok ((Get-Content $MockLog -Raw) -match 'device_pair.*TEST-1234.*apikey=sb_publishable_') "Kopplingen skickar koden och den publika nyckeln"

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
$usRatt = UsersRattigheter $Usage
Ok ((([int]$usRatt) -band $W) -ne 0 -and (([int]$usRatt) -band $D) -eq 0) "Barnen kan skriva men inte ta bort usage.json ($usRatt)"
$enRatt = UsersRattigheter $Enhet
Ok ((([int]$enRatt) -band $W) -eq 0) "Barnen kan inte ändra enhet.json ($enRatt)"
$mappRatt = UsersRattigheter $DataDir
Ok ((([int]$mappRatt) -band $W) -eq 0) "Barnen kan inte skapa filer i datamappen ($mappRatt)"

# Aktivitetshanteraren avstängd i barnets register.
$sid = (Get-LocalUser $Barn).SID.Value
$hive = 'HKU\SkTest'
& cmd.exe /c "reg load $hive `"$($profil.LocalPath)\NTUSER.DAT`" >nul 2>&1"
$tm = (& cmd.exe /c "reg query `"$hive\Software\Microsoft\Windows\CurrentVersion\Policies\System`" /v DisableTaskMgr 2>&1") -join ' '
[GC]::Collect(); & cmd.exe /c "reg unload $hive >nul 2>&1"
Ok ($tm -match 'DisableTaskMgr\s+REG_DWORD\s+0x1') "DisableTaskMgr=1 i barnets register"

$task = Get-ScheduledTask -TaskName 'Skarmtidstimer-uppdatering' -ErrorAction SilentlyContinue
Ok ($task -and $task.Principal.UserId -eq 'SYSTEM' -and $task.Actions[0].Arguments -eq '--uppdatera' -and $task.Actions[0].Execute -eq $Exe) "Schemalagd uppdatering körs som SYSTEM"
$avReg = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Skarmtidstimer' -ErrorAction SilentlyContinue
Ok ($avReg -and $avReg.UninstallString -eq "`"$Exe`" --avinstallera" -and $avReg.DisplayVersion -match '^\d+\.\d+\.\d+$') "Finns under Inställningar, Appar (version $($avReg.DisplayVersion))"

# =====================================================================
Info "Automatisk uppdatering"
$uppdLogg = Join-Path $DataDir 'uppdatering.log'
$ProgDir = Split-Path $Exe
function Uppdatera([string]$manifest) {
    $p = Start-Process -FilePath $Exe -ArgumentList '--uppdatera', '--kalla', $manifest -Wait -PassThru
    return $p.ExitCode
}
function UppdLogg { if (Test-Path $uppdLogg) { Get-Content $uppdLogg -Raw -Encoding UTF8 } else { '' } }
$ny = Join-Path $Out 'ny-version.exe'
Copy-Item $Setup $ny
$shaNy = (Get-FileHash $ny -Algorithm SHA256).Hash.ToLower()
$falsk = Join-Path $Out 'falsk-signatur.json'
@{ version = '99.0.0'; url = $ny; sha256 = $shaNy; signatur = [Convert]::ToBase64String([byte[]](1..64)) } | ConvertTo-Json | Set-Content $falsk -Encoding ASCII
$k = Uppdatera $falsk
Ok ($k -eq 2 -and (UppdLogg) -match 'fel signatur') "Uppdatering med fel signatur underkänns (kod $k)"
Ok (@(Get-ChildItem $ProgDir -Filter 'Skarmtidstimer.gammal-*.exe').Count -eq 0) "Programfilen är orörd efter underkänd uppdatering"
if ($env:UPPDATERING_NYCKEL) {
    $akta = Join-Path $Out 'signerad.json'
    & pwsh -NoProfile -File (Join-Path $Root 'verktyg\signera-uppdatering.ps1') -Fil $ny -Version '99.0.0' -Url $ny -Ut $akta
    $andrad = Join-Path $Out 'andrad-version.exe'
    Copy-Item $ny $andrad
    [IO.File]::AppendAllText($andrad, 'x')
    $m = Get-Content $akta -Raw | ConvertFrom-Json
    $m.url = $andrad
    $mAndrad = Join-Path $Out 'andrad-fil.json'
    $m | ConvertTo-Json | Set-Content $mAndrad -Encoding ASCII
    $k = Uppdatera $mAndrad
    Ok ($k -eq 2 -and (UppdLogg) -match 'kontrollsumman') "En fil som ändrats efter signeringen underkänns (kod $k)"
    $k = Uppdatera $akta
    Ok ($k -eq 0 -and (UppdLogg) -match 'Uppdaterad från .* till 99\.0\.0') "Signerad uppdatering installeras (kod $k)"
    Ok (@(Get-ChildItem $ProgDir -Filter 'Skarmtidstimer.gammal-*.exe').Count -eq 1 -and (Test-Path $Exe)) "Den gamla versionen sparas som reserv och den nya ligger på plats"
}
else {
    Info "UPPDATERING_NYCKEL saknas – hoppar över testet med signerad uppdatering"
}
Get-Content $uppdLogg -Encoding UTF8 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "  | $_" }

# =====================================================================
Info "Programmet: start, en instans, mini-timer, förvarning"
StoppaApp
Remove-Item $AppLog -ErrorAction SilentlyContinue
$app = StartaApp '--autostart'
Ok (-not $app.HasExited) "Programmet startar med --autostart och körs"
Ok (VantaPaLogg 'Startar (--autostart)') "Loggen visar start"
Ok (VantaPaLogg 'räknas inte som barn' 5) "Förälderns konto räknas inte (dagsgränsen gäller bara barnkontot)"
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
Ok (VantaPaLogg 'Ljudsignal' 5 $n) "Förvarningen ger en ljudsignal"

# 30 sekunder kvar -> ljudsignal och blinkande mini-timer.
$n = LoggLangd
SkrivState 'Running' ([DateTime]::UtcNow.AddSeconds(33)) 0 600000
Ok (VantaPaLogg 'Sista varningen' 15 $n) "Sista varningen kommer när 30 sekunder återstår"
Ok (VantaPaLogg 'Ljudsignal' 5 $n) "Sista varningen ger en ljudsignal"
Start-Sleep -Milliseconds 200
Skarmbild 'mini-timer-blinkar'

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


# =====================================================================
Info "Telefonappen: dagsgräns för barnkontot"
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
function KlickaId([string]$id, [int]$sek = 15) {
    $slut = (Get-Date).AddSeconds($sek)
    $villkor = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    do {
        $el = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $villkor)
        if ($el) { $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); return $true }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $slut)
    return $false
}
function LasUsage { Get-Content $Usage -Raw | ConvertFrom-Json }
function NuUtc { [DateTime]::UtcNow.ToString('o') }

# I testet räknas testkörningens eget konto som barnet.
StoppaApp
$p = Start-Process -FilePath $Exe -ArgumentList '--koppla', 'TEST-1234', '--konton', $env:USERNAME, '--namn', 'TESTDATOR' -Wait -PassThru
Ok ($p.ExitCode -eq 0) "--koppla med kod fungerar utan fönster (kod $($p.ExitCode))"
$p = Start-Process -FilePath $Exe -ArgumentList '--koppla', 'FEL-0000' -Wait -PassThru
Ok ($p.ExitCode -ne 0) "Fel kopplingskod ger felkod ($($p.ExitCode))"
$en = Get-Content $Enhet -Raw | ConvertFrom-Json
Ok ($en.token -eq 'tok-1' -and $en.accounts -contains ([System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value)) "En misslyckad koppling förstör inte den befintliga"

# 30 min idag, men 25 min 10 s redan använda på en annan dator -> förvarning direkt vid första synken.
SattMock -minuter 30 -andra 1510
$n = LoggLangd
$app = StartaApp '--autostart'
Ok (VantaPaLogg 'Dagsgräns aktiv för Testbarn' 10 $n) "Dagsgränsen är aktiv för barnkontot"
Ok (VantaPaLogg 'rvarning visad' 30 $n) "Förvarning när tid använd på en annan dator gör att 5 minuter återstår"
Start-Sleep -Milliseconds 800
Skarmbild 'dagsgrans-forvarning'

SattMock -minuter 30 -andra 0
Start-Sleep -Seconds 25
$andra = Start-Process -FilePath $Exe -PassThru; $andra.WaitForExit(10000) | Out-Null
Start-Sleep -Seconds 2
Skarmbild 'dagsgrans-huvudfonster'
$u = LasUsage
Ok ($u.myMs -gt 5000) "Aktiv tid räknas och sparas i usage.json ($($u.myMs) ms)"
Ok ($u.lastSyncUtc -ne '' -and $u.childName -eq 'Testbarn') "Synk med servern fungerar (senast $($u.lastSyncUtc))"
$senaste = (Get-Content $MockLog | Where-Object { $_ -match 'device_sync' } | Select-Object -Last 1)
Ok ($senaste -match '"p_seconds":([1-9]\d*)') "Datorn rapporterar sina sekunder till servern: $senaste"

Info "Toabesök: klick på mini-timern pausar dagens tid"
Add-Type -Namespace Test -Name Mus -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, System.UIntPtr extra);
'@
function MiniRuta {
    $v = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'MiniTimer')
    $el = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $v)
    if ($el) { $el.Current.BoundingRectangle } else { $null }
}
function KlickaMini {
    $r = MiniRuta
    if (-not $r) { return $false }
    [Test.Mus]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)) | Out-Null
    Start-Sleep -Milliseconds 200
    [Test.Mus]::mouse_event(0x2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80
    [Test.Mus]::mouse_event(0x4, 0, 0, 0, [UIntPtr]::Zero)
    return $true
}
function RorMusen { [Test.Mus]::mouse_event(0x1, 6, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100; [Test.Mus]::mouse_event(0x1, -6, 0, 0, [UIntPtr]::Zero) }
function Toabesok([int]$nr) {
    $n = LoggLangd
    Ok (KlickaMini) "Mini-timern hittas och går att klicka på (toabesök $nr)"
    Ok (KlickaId 'ToaStart' 10) "Ett klick på mini-timern visar Toabesök-rutan ($nr)"
    Ok (VantaPaLogg "Toabesök $nr av 2" 10 $n) "Toabesök $nr av 2 startar"
    return $n
}

$toaPos = MiniRuta
$n = Toabesok 1
Start-Sleep -Seconds 3
Skarmbild 'toabesok-pagar'
$fore = (LasUsage).myMs
Start-Sleep -Seconds 15
RorMusen
Start-Sleep -Seconds 10
Ok (-not (AppLogg).Substring($n).Contains('Toabesök slut')) "Musen under första minuten avslutar inte toabesöket"
$efter = (LasUsage).myMs
Ok ([Math]::Abs($efter - $fore) -lt 1500) "Tiden räknas inte under toabesöket ($fore → $efter ms)"
$r = MiniRuta
Ok ($toaPos -and $r -and [Math]::Abs($r.X - $toaPos.X) -lt 3 -and [Math]::Abs($r.Y - $toaPos.Y) -lt 3) "Klicket flyttar inte mini-timern"
Start-Sleep -Seconds 40
RorMusen
Ok (VantaPaLogg 'Toabesök slut (mus eller tangentbord' 10 $n) "Musen efter en minut avslutar toabesöket"
Start-Sleep -Seconds 8
Ok ((LasUsage).myMs -gt $efter + 2000) "Tiden räknas igen efter toabesöket ($((LasUsage).myMs) ms)"

$n = Toabesok 2
Start-Sleep -Seconds 63
RorMusen
Ok (VantaPaLogg 'Toabesök slut' 10 $n) "Andra toabesöket avslutas av musen"
$n = LoggLangd
Start-Sleep -Seconds 1
KlickaMini | Out-Null
Ok (VantaPaLogg 'Toabesök nekat: Du har använt dina 2' 10 $n) "Ett tredje toabesök samma dag nekas"
Start-Sleep -Seconds 1
Skarmbild 'toabesok-slut-for-idag'
Skriv '{ESC}'
Ok ((LasUsage).toiletCount -eq 2) "Antalet toabesök sparas i usage.json"

Info "Lås nu från telefonen och upplåsning med extra tid vid datorn"
$n = LoggLangd
SattMock -minuter 30 -last $true -andrad (NuUtc)
Ok (VantaPaLogg 'Slutrutan visas' 35 $n) "Lås nu i telefonen låser datorn"
Start-Sleep -Seconds 2
Skarmbild 'dagsgrans-last-fran-telefonen'
Skriv "$Losen{ENTER}"
Start-Sleep -Seconds 3
Skarmbild 'dagsgrans-val-av-extra-tid'
Skriv ' '   # fokus står på +15
Ok (VantaPaLogg 'Förälder: 15 extra' 20 $n) "Efter rätt lösenord går det att välja +15 min med tangentbordet"
Ok (VantaPaLogg 'Slutrutan st' 20 $n) "Slutrutan stängs efter valet"
$n2 = LoggLangd
Start-Sleep -Seconds 25
Ok (-not (AppLogg).Substring($n2).Contains('Slutrutan visas')) "Datorn förblir upplåst trots att telefonens (äldre) lås finns kvar på servern"
$u = LasUsage
Ok ($u.localExtraMinutes -ge 15 -and -not $u.localLocked) "Extratiden sparas lokalt ($($u.localExtraMinutes) min)"

Info "Telefonen låser och låser upp"
$n = LoggLangd
SattMock -minuter 30 -last $true -andrad (NuUtc)
Ok (VantaPaLogg 'Slutrutan visas' 35 $n) "Nytt lås från telefonen låser igen"
$n = LoggLangd
SattMock -minuter 30 -extra 30 -last $false -andrad (NuUtc)
Ok (VantaPaLogg 'Slutrutan st' 35 $n) "Extra tid från telefonen låser upp datorn"
Skarmbild 'dagsgrans-upplast-fran-telefonen'

Info "Dagens tid slut"
$n = LoggLangd
SattMock -minuter 30 -extra 0 -andra 7200 -andrad (NuUtc)
Ok (VantaPaLogg 'Slutrutan visas' 35 $n) "Slutrutan visas när dagens tid är slut"
Start-Sleep -Seconds 2
Skriv "$Losen{ENTER}"
Start-Sleep -Seconds 3
Skriv '{TAB}{TAB}{TAB} '   # +15 → +30 → +60 → Fritt resten av dagen
Ok (VantaPaLogg 'fritt resten av dagen' 20 $n) "Fritt resten av dagen går att välja"
Ok (VantaPaLogg 'Slutrutan st' 20 $n) "Slutrutan stängs"
Start-Sleep -Seconds 2
Skarmbild 'dagsgrans-fritt-resten-av-dagen'
Ok ((LasUsage).localUnlimited) "Fritt resten av dagen sparas"

Info "Utan nät och med manipulerad usage.json"
Stop-Job $mockJob
$n = LoggLangd
Start-Sleep -Seconds 25
Ok (VantaPaLogg 'Synk misslyckades' 10 $n) "Utan server loggas felet"
Ok (-not (AppLogg).Substring($n).Contains('Slutrutan visas')) "Utan server fortsätter datorn med senaste reglerna (ingen låsning)"
StoppaApp
[IO.File]::WriteAllText($Usage, '{"day":"2026-01-01","myMs":0,"mac":"AAAA"}')
$n = LoggLangd
$app = StartaApp '--autostart'
Ok (VantaPaLogg 'Slutrutan visas' 10 $n) "En manipulerad usage.json räknas som att tiden är slut"
Start-Sleep -Seconds 2
Skriv "$Losen{ENTER}"
Start-Sleep -Seconds 3
Skriv '{TAB} '   # +30
Ok (VantaPaLogg 'Förälder: 30 extra' 20 $n) "Upplåsning med extra tid efter manipulation"
Ok (VantaPaLogg 'Slutrutan st' 20 $n) "Slutrutan stängs"
Start-Sleep -Seconds 1
Ok ((LasUsage).localExtraMinutes -ge 30) "usage.json är giltig igen"
StoppaApp
Remove-Job $mockJob -Force -ErrorAction SilentlyContinue
Copy-Item $MockLog (Join-Path $Out 'servernanrop.txt') -ErrorAction SilentlyContinue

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
Ok (-not (Get-ScheduledTask -TaskName 'Skarmtidstimer-uppdatering' -ErrorAction SilentlyContinue)) "Den schemalagda uppdateringen är borttagen"
Ok (-not (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Skarmtidstimer')) "Posten under Inställningar, Appar är borttagen"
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
