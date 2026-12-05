<#
  Hjälpfunktioner för barnens konton: stänger av eller slår på Aktivitetshanteraren
  (policyn DisableTaskMgr) i kontots egen registerdel. Används av installera.ps1
  och avinstallera.ps1. Policy-nyckeln får bara ändras av administratörer, så
  barnet kan inte slå på Aktivitetshanteraren igen själv.
#>

function Get-Barnkandidater {
    # Aktiva lokala konton som inte är administratörer.
    $adminSids = @()
    try {
        $adminSids = Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction Stop | ForEach-Object { $_.SID.Value }
    }
    catch {
        # Get-LocalGroupMember kan krascha på borttagna konton i gruppen; använd net.exe som reserv.
        $adminNamn = (& net.exe localgroup (Get-LocalGroup -SID 'S-1-5-32-544').Name) | Select-Object -Skip 6 | Where-Object { $_ -and $_ -notmatch '^(The command|Kommandot)' }
        $adminSids = foreach ($n in $adminNamn) { try { (Get-LocalUser -Name ($n -replace '^.*\\', '') -ErrorAction Stop).SID.Value } catch { } }
    }
    Get-LocalUser | Where-Object { $_.Enabled -and ($adminSids -notcontains $_.SID.Value) -and $_.SID.Value -match '-\d{4,}$' }
}

function Set-Aktivitetshanteraren {
    param(
        [Parameter(Mandatory)][string]$Konto,
        [Parameter(Mandatory)][bool]$Avstangd
    )
    $user = Get-LocalUser -Name $Konto -ErrorAction Stop
    $sid = $user.SID.Value
    $profil = Get-CimInstance Win32_UserProfile | Where-Object { $_.SID -eq $sid } | Select-Object -First 1
    if (-not $profil) {
        Write-Warning "Kontot '$Konto' har aldrig loggat in, så det finns ingen registerdel ännu. Logga in på kontot en gång och kör installera.ps1 igen."
        return $false
    }

    $laddadAvOss = $false
    if (Test-Path "Registry::HKEY_USERS\$sid") {
        $rot = "HKU\$sid"            # kontot är inloggat – registerdelen är redan laddad
    }
    else {
        $rot = "HKU\Skarmtidstimer_$($sid -replace '[^0-9]', '')"
        & reg.exe load $rot (Join-Path $profil.LocalPath 'NTUSER.DAT') | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning "Kunde inte läsa in registret för '$Konto'."; return $false }
        $laddadAvOss = $true
    }

    try {
        $nyckel = "$rot\Software\Microsoft\Windows\CurrentVersion\Policies\System"
        if ($Avstangd) {
            & reg.exe add $nyckel /v DisableTaskMgr /t REG_DWORD /d 1 /f | Out-Null
        }
        else {
            & cmd.exe /c "reg delete `"$nyckel`" /v DisableTaskMgr /f >nul 2>&1"
        }
        return $true
    }
    finally {
        if ($laddadAvOss) {
            [GC]::Collect(); [GC]::WaitForPendingFinalizers()
            & reg.exe unload $rot | Out-Null
        }
    }
}
