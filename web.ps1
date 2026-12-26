<#
Spustí správce souborů v prohlížeči na http://localhost:5188. Vidí a mění všechno, na co máš práva, proto se k němu
dostane jen ten, kdo má klíč z adresy, a jen z tohoto počítače. Ukončí ho Ctrl+C.
Ve vydané verzi spustí hotový program ze složky web, v repozitáři ho nejdřív sestaví.
#>
param(
    [int]$Port = 5188,
    [switch]$NoBrowser
)
$ErrorActionPreference = 'Stop'

$bytes = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$key = [BitConverter]::ToString($bytes) -replace '-'
$address = "http://localhost:$Port"
$settings = [ordered]@{ ASPNETCORE_ENVIRONMENT = 'Development'; ASPNETCORE_URLS = $address; LocalOnly = 'true'; LocalKey = $key }
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
    throw "Port $Port už něco používá, možná běží web z dřívějška. Zavři ho, nebo přidej -Port 5189."
}

$folder = Join-Path $PSScriptRoot 'web'
$program = Join-Path $folder 'Twinfile.Web.exe'
$start = @{ FilePath = $program }
if (-not (Test-Path $program)) {
    $folder = Join-Path $PSScriptRoot 'src\Twinfile.Web'
    dotnet build $folder -c Release -v quiet -clp:ErrorsOnly --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Sestavení se nepovedlo.' }
    $start = @{ FilePath = 'dotnet'; ArgumentList = 'bin\Release\net10.0\Twinfile.Web.dll' }
}

$before = @{}
$web = $null
try {
    foreach ($name in $settings.Keys) {
        $before[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $settings[$name])
    }
    $web = Start-Process @start -WorkingDirectory $folder -NoNewWindow -PassThru
    $null = $web.Handle
    for ($i = 0; $i -lt 60 -and -not $web.HasExited; $i++) {
        try { $null = Invoke-WebRequest "$address/health" -UseBasicParsing -TimeoutSec 2; break } catch { Start-Sleep -Milliseconds 250 }
    }
    if (-not $web.HasExited) {
        Write-Host "Web běží, ukončíš ho Ctrl+C. Adresa s klíčem (nikomu ji nedávej):`n$address/open?key=$key"
        if (-not $NoBrowser) { Start-Process "$address/open?key=$key" }
        $web.WaitForExit()
    }
}
finally {
    foreach ($name in $before.Keys) { [Environment]::SetEnvironmentVariable($name, $before[$name]) }
    if ($web -and -not $web.HasExited) { $web.Kill() }
}
