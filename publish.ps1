<#
Sestaví publish\Twinfile.exe a web ve složce publish\web, spouští se přes „Twinfile Web.cmd“.
Číslo verze a novinky určí version.ps1 z commitů, s -Notes uloží popis verze do souboru.
S -Installer sestaví i publish\Twinfile-setup.exe, potřebuje Inno Setup 6.
S -Only Desktop nebo Web jen jedno z nich. S -Thumbprint programy podepíše certifikátem z úložiště Windows.
#>
param(
    [string]$Thumbprint,
    [ValidateSet('All', 'Desktop', 'Web')][string]$Only = 'All',
    [string]$Notes,
    [switch]$Installer,
    [string]$TimestampServer = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'

$compiler = $null
if ($Installer) {
    if ($Only -ne 'All') { throw 'Instalátor obsahuje desktop i web, nejde proto spojit s -Only.' }
    $compiler = ${env:ProgramFiles(x86)}, $env:ProgramFiles, "$env:LOCALAPPDATA\Programs" | Where-Object { $_ } |
        ForEach-Object { "$_\Inno Setup 6\ISCC.exe" } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $compiler) { throw 'Chybí Inno Setup 6, je na https://jrsoftware.org/isdl.php.' }
}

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

function Set-Signature([string]$exe) {
    if (-not $certificate) { return }
    # Časové razítko: podpis platí i po vypršení certifikátu.
    $signature = Set-AuthenticodeSignature $exe -Certificate $certificate -IncludeChain NotRoot -HashAlgorithm SHA256 -TimestampServer $TimestampServer
    if ($signature.Status -ne 'Valid') { throw "Podpis neplatí: $($signature.StatusMessage)" }
    if (-not $signature.TimeStamperCertificate) { throw 'Podpis nemá časové razítko.' }
}

foreach ($exe in $programs) { Set-Signature $exe }
if ($Installer) {
    # Až po podpisu programů, aby v něm byly podepsané.
    & $compiler /Qp "/DVersion=$version" (Join-Path $PSScriptRoot 'installer\Twinfile.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Sestavení instalátoru se nepovedlo.' }
    $setup = Join-Path $output 'Twinfile-setup.exe'
    Set-Signature $setup
    $programs += $setup
}
Get-Item $programs
