<#
Sestaví publish\Twinfile.exe a web ve složce publish\web, spouští se přes „Twinfile Web.cmd“.
Číslo verze a novinky určí version.ps1 z commitů, s -Notes uloží popis verze do souboru.
S -Only Desktop nebo Web jen jedno z nich. S -Thumbprint programy podepíše certifikátem z úložiště Windows.
#>
param(
    [string]$Thumbprint,
    [ValidateSet('All', 'Desktop', 'Web')][string]$Only = 'All',
    [string]$Notes,
    [string]$TimestampServer = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'

$certificate = $null
if ($Thumbprint) {
    $wanted = $Thumbprint -replace '\s'
    $certificate = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -CodeSigningCert |
        Where-Object { $_.Thumbprint -eq $wanted -and $_.HasPrivateKey } | Select-Object -First 1
    if (-not $certificate) { throw "Certifikát pro podpis kódu s otiskem $wanted tu není." }
}

$version = & (Join-Path $PSScriptRoot 'version.ps1') -Notes $Notes
Write-Host "Verze $version"

$output = Join-Path $PSScriptRoot 'publish'
$programs = @()
if ($Only -ne 'Web') {
    dotnet publish (Join-Path $PSScriptRoot 'src\Twinfile') -c Release "-p:Version=$version" -r win-x64 --self-contained -o $output
    if ($LASTEXITCODE -ne 0) { throw 'Sestavení se nepovedlo.' }
    $programs += Join-Path $output 'Twinfile.exe'
}
if ($Only -ne 'Desktop') {
    dotnet publish (Join-Path $PSScriptRoot 'src\Twinfile.Web') -c Release "-p:Version=$version" -r win-x64 --self-contained -o (Join-Path $output 'web')
    if ($LASTEXITCODE -ne 0) { throw 'Sestavení webu se nepovedlo.' }
    $programs += Join-Path $output 'web\Twinfile.Web.exe'
    Copy-Item (Join-Path $PSScriptRoot 'web.ps1'), (Join-Path $PSScriptRoot 'Twinfile Web.cmd') $output
}

foreach ($exe in $programs) {
    if (-not $certificate) { continue }
    # Časové razítko: podpis platí i po vypršení certifikátu.
    $signature = Set-AuthenticodeSignature $exe -Certificate $certificate -IncludeChain NotRoot -HashAlgorithm SHA256 -TimestampServer $TimestampServer
    if ($signature.Status -ne 'Valid') { throw "Podpis neplatí: $($signature.StatusMessage)" }
    if (-not $signature.TimeStamperCertificate) { throw 'Podpis nemá časové razítko.' }
}
Get-Item $programs
