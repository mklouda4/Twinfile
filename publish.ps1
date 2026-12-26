<#
Sestaví publish\Twinfile.exe. S -Thumbprint ho podepíše certifikátem z úložiště Windows.
#>
param(
    [string]$Thumbprint,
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

$output = Join-Path $PSScriptRoot 'publish'
dotnet publish (Join-Path $PSScriptRoot 'src\Twinfile') -c Release -r win-x64 --self-contained -o $output
if ($LASTEXITCODE -ne 0) { throw 'Sestavení se nepovedlo.' }

$exe = Join-Path $output 'Twinfile.exe'
if ($certificate) {
    # Časové razítko: podpis platí i po vypršení certifikátu.
    $signature = Set-AuthenticodeSignature $exe -Certificate $certificate -IncludeChain NotRoot -HashAlgorithm SHA256 -TimestampServer $TimestampServer
    if ($signature.Status -ne 'Valid') { throw "Podpis neplatí: $($signature.StatusMessage)" }
    if (-not $signature.TimeStamperCertificate) { throw 'Podpis nemá časové razítko.' }
}
Get-Item $exe
