<#
Spustí správce souborů v prohlížeči. Vidí a mění všechno, na co máš práva, proto se k němu dostane jen ten, kdo má
klíč z adresy, a jen z tohoto počítače. Ukončí ho Ctrl+C.
Ve vydané verzi spustí hotový program ze složky web, v repozitáři ho nejdřív sestaví.

  -Install    zapne spouštění na pozadí po přihlášení a přidá do nabídky Start zástupce Twinfile Web (jen vydaná verze)
  -Uninstall  zastaví web na pozadí a všechno zase odebere
  -WhatIf     s oběma jen vypíše, co by se stalo

Klíč platí do ukončení webu. Po -Install zůstává stejný; uložený je zašifrovaný pro tvůj účet Windows.
#>
[CmdletBinding(SupportsShouldProcess, DefaultParameterSetName = 'Run')]
param(
    [int]$Port = 5188,
    [Parameter(ParameterSetName = 'Run')][switch]$NoBrowser,
    [Parameter(ParameterSetName = 'Install', Mandatory)][switch]$Install,
    [Parameter(ParameterSetName = 'Uninstall', Mandatory)][switch]$Uninstall,
    # Tyhle dva používá úloha v Plánovači a zástupce.
    [Parameter(ParameterSetName = 'Background', Mandatory)][switch]$Background,
    [Parameter(ParameterSetName = 'Open', Mandatory)][switch]$Open
)
$ErrorActionPreference = 'Stop'

$task = 'Twinfile Web'
$program = Join-Path $PSScriptRoot 'web\Twinfile.Web.exe'
$data = if ($env:TWINFILE_DATA) { $env:TWINFILE_DATA } else { Join-Path $env:APPDATA 'Twinfile' }
$secretFile = Join-Path $data 'web.key'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Twinfile Web.lnk'

function New-Secret {
    $bytes = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    [BitConverter]::ToString($bytes) -replace '-'
}

# ConvertFrom-SecureString bez klíče šifruje přes DPAPI, takže soubor přečte jen tentýž účet na tomto počítači.
function Get-Secret {
    if (Test-Path $secretFile) {
        try {
            $secure = Get-Content $secretFile -Raw | ForEach-Object Trim | ConvertTo-SecureString
            return (New-Object Net.NetworkCredential '', $secure).Password
        }
        catch { Write-Warning 'Uložený klíč nejde přečíst, vytvářím nový.' }
    }
    $secret = New-Secret
    $null = New-Item $data -ItemType Directory -Force -WhatIf:$false
    ConvertTo-SecureString $secret -AsPlainText -Force | ConvertFrom-SecureString | Set-Content $secretFile -Encoding ASCII -WhatIf:$false
    $secret
}

# Z jednoho tajemství vznikne jméno webu i stálý klíč; ze jména se klíč zjistit nedá.
function Get-Derived([string]$Purpose) {
    $hmac = New-Object Security.Cryptography.HMACSHA256 (, [Text.Encoding]::ASCII.GetBytes((Get-Secret)))
    [BitConverter]::ToString($hmac.ComputeHash([Text.Encoding]::ASCII.GetBytes($Purpose))) -replace '-'
}

function Get-Listeners { @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique) }

# Klíč se nesmí poslat cizímu programu, který by port obsadil dřív. Cestu k procesu jiného účtu Windows neprozradí.
function Test-OurWeb {
    $found = Get-Listeners
    foreach ($id in $found) {
        $process = Get-Process -Id $id -ErrorAction SilentlyContinue
        if (-not $process -or $process.Path -ne $program -or $process.SessionId -ne (Get-Process -Id $PID).SessionId) { return $false }
    }
    $found.Count -gt 0
}

function Wait-Web($Process) {
    for ($i = 0; $i -lt 60 -and -not ($Process -and $Process.HasExited); $i++) {
        try { $null = Invoke-WebRequest "http://localhost:$Port/health" -UseBasicParsing -TimeoutSec 2; return $true } catch { Start-Sleep -Milliseconds 250 }
    }
    $false
}

function Get-Launch([string]$Mode) {
    # Přes conhost --headless neproblikne okno.
    @{ Execute = "$env:SystemRoot\System32\conhost.exe"; Argument = "--headless powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File `"$PSCommandPath`" -$Mode -Port $Port" }
}

# Jinak by -WhatIf vypisoval i zkratky, které si tyhle moduly zakládají při načtení.
$whatIf = $WhatIfPreference
$WhatIfPreference = $false
Import-Module NetTCPIP, ScheduledTasks
$WhatIfPreference = $whatIf

$installed = [bool](Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue)

if ($Install) {
    if (-not (Test-Path $program)) { throw 'Spouštění po přihlášení jde zapnout jen z vydané verze (publish.ps1).' }
    if (Get-Listeners) { throw "Port $Port už něco používá. Zavři běžící web, nebo přidej -Port s jiným číslem." }
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $launch = Get-Launch 'Background'
    $definition = @{
        Action    = New-ScheduledTaskAction @launch -WorkingDirectory $PSScriptRoot
        Trigger   = New-ScheduledTaskTrigger -AtLogOn -User $user
        Principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
        Settings  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
    }
    if ($PSCmdlet.ShouldProcess("$task ($($launch.Execute) $($launch.Argument))", "Přidat úlohu po přihlášení uživatele $user a spustit ji")) {
        $null = Register-ScheduledTask -TaskName $task -Description 'Správce souborů v prohlížeči, jen pro tento počítač.' @definition -Force
        Start-ScheduledTask -TaskName $task
        if (-not (Wait-Web)) { throw "Úloha je přidaná, ale web nenaběhl. Podrobnosti jsou v $(Join-Path $data 'web.log')." }
    }
    if ($PSCmdlet.ShouldProcess($shortcut, 'Vytvořit zástupce')) {
        $open = Get-Launch 'Open'
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        $link.TargetPath = $open.Execute
        $link.Arguments = $open.Argument
        $link.WorkingDirectory = $PSScriptRoot
        $icon = Join-Path $PSScriptRoot 'Twinfile.exe'
        if (Test-Path $icon) { $link.IconLocation = "$icon,0" }
        $link.Save()
        Write-Host 'Hotovo. Web běží na pozadí, otevřeš ho z nabídky Start jako Twinfile Web.'
    }
    return
}

if ($Uninstall) {
    # Úlohu, zástupce i klíč může používat jiná kopie Twinfile.
    if ($installed) {
        $script = [regex]::Match([string](Get-ScheduledTask -TaskName $task).Actions[0].Arguments, '-File "([^"]+)"').Groups[1].Value
        if ($script -and $script -ne $PSCommandPath -and (Test-Path $script)) { throw "Web po přihlášení spouští jiná kopie: $script. Odeber ho z ní." }
    }
    if ($installed -and $PSCmdlet.ShouldProcess($task, 'Zastavit a odebrat úlohu')) {
        Stop-ScheduledTask -TaskName $task
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
    }
    if ((Test-OurWeb) -and $PSCmdlet.ShouldProcess("port $Port", 'Zastavit web')) { Get-Listeners | ForEach-Object { Stop-Process -Id $_ } }
    foreach ($file in $shortcut, $secretFile) {
        if ((Test-Path $file) -and $PSCmdlet.ShouldProcess($file, 'Smazat')) { [IO.File]::Delete($file) }
    }
    return
}

$name = 'twinfile-' + (Get-Derived 'host').Substring(0, 16).ToLowerInvariant() + '.localhost'
$key = if ($installed -or $Background -or $Open) { Get-Derived 'key' } else { New-Secret }
$address = "http://${name}:$Port"

if ($Open) {
    if (-not (Get-Listeners) -and $installed) {
        Start-ScheduledTask -TaskName $task
        $null = Wait-Web
    }
    if (Test-OurWeb) { Start-Process "$address/open?key=$key" }
    else { $null = (New-Object -ComObject WScript.Shell).Popup("Web na portu $Port neběží, nebo port používá jiný program.", 0, $task, 48) }
    return
}

$settings = [ordered]@{ ASPNETCORE_ENVIRONMENT = 'Development'; ASPNETCORE_URLS = "http://localhost:$Port"; LocalOnly = 'true'; LocalKey = $key; LocalHost = $name }
$before = @{}
$web = $null
try {
    if (Get-Listeners) { throw "Port $Port už něco používá, možná běží web z dřívějška. Zavři ho, nebo přidej -Port 5189." }
    $folder = Split-Path $program
    $start = @{ FilePath = $program }
    if (-not (Test-Path $program)) {
        $folder = Join-Path $PSScriptRoot 'src\Twinfile.Web'
        dotnet build $folder -c Release -v quiet -clp:ErrorsOnly --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Sestavení se nepovedlo.' }
        $start = @{ FilePath = 'dotnet'; ArgumentList = 'bin\Release\net10.0\Twinfile.Web.dll' }
    }
    foreach ($item in $settings.Keys) {
        $before[$item] = [Environment]::GetEnvironmentVariable($item)
        [Environment]::SetEnvironmentVariable($item, $settings[$item])
    }
    $web = Start-Process @start -WorkingDirectory $folder -NoNewWindow -PassThru
    $null = $web.Handle
    $ready = Wait-Web $web
    if ($Background -and -not $ready) { throw 'Web se nepodařilo spustit.' }
    if (-not $web.HasExited) {
        if (-not $Background) {
            Write-Host "Web běží, ukončíš ho Ctrl+C. Adresa s klíčem (nikomu ji nedávej):`n$address/open?key=$key"
            # Na portu smí poslouchat jen náš proces, jinak by klíč dostal někdo jiný.
            $foreign = @(Get-Listeners | Where-Object { $_ -ne $web.Id })
            if ($foreign) { throw "Na portu $Port poslouchá i jiný program, web proto neotevírám." }
            if (-not $NoBrowser) { Start-Process "$address/open?key=$key" }
        }
        $web.WaitForExit()
    }
}
catch {
    # Na pozadí by chybu nikdo neviděl.
    if ($Background) { "$(Get-Date -Format s) $_" | Set-Content (Join-Path $data 'web.log') -Encoding UTF8 }
    throw
}
finally {
    foreach ($item in $before.Keys) { [Environment]::SetEnvironmentVariable($item, $before[$item]) }
    if ($web -and -not $web.HasExited) { $web.Kill() }
}
