<#
Vyzkouší hotový instalátor: tichá instalace, změna na verzi bez webu a odinstalace. Nic se neptá.
Neinstaluje přes existující instalaci, tu by na konci odebral.
#>
param([string]$Setup = (Join-Path $PSScriptRoot '..\publish\Twinfile-setup.exe'))
$ErrorActionPreference = 'Stop'

$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B0B7C0E-3C39-4E0B-9C55-6E2F1B7D52A4}_is1'
$menu = [Environment]::GetFolderPath('Programs')
$folder = Join-Path ([IO.Path]::GetTempPath()) "Twinfile zkouška o'instalace $PID"

function Assert([bool]$Ok, [string]$Text) { if (-not $Ok) { throw "Neplatí: $Text" }; Write-Host "OK  $Text" }

function Start-Setup([string]$Program, [string[]]$Options) {
    $log = Join-Path ([IO.Path]::GetTempPath()) "twinfile-setup-$PID.log"
    $process = Start-Process $Program -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$log`"") + $Options) -PassThru
    if (-not $process.WaitForExit(180000)) { $process.Kill(); throw 'Instalátor neskončil do 3 minut.' }
    if ($process.ExitCode -ne 0) { Get-Content $log -Tail 40 | Out-Host; throw "Instalátor skončil s kódem $($process.ExitCode)." }
}

if (Test-Path $entry) { throw 'Twinfile už je nainstalovaný, zkouška by ho odebrala.' }
$Setup = (Resolve-Path $Setup).Path

Start-Setup $Setup "/DIR=`"$folder`"", '/TYPE=full'
$version = (Get-Item $Setup).VersionInfo.ProductVersion.Trim()
Assert ((Get-Item "$folder\Twinfile.exe").VersionInfo.ProductVersion -like "$version*") "nainstalovaná verze je $version"
Assert (Test-Path "$folder\web\wwwroot") 'web je nainstalovaný'
Assert ((Get-ItemProperty $entry).DisplayVersion -eq $version) 'Windows ho má mezi aplikacemi'
Assert ((Test-Path "$menu\Twinfile.lnk") -and (Test-Path "$menu\Twinfile Web.lnk")) 'zástupci jsou v nabídce Start'

Set-Content "$folder\web\wwwroot\stary-soubor.txt" 'z minulé verze'
Start-Setup $Setup "/DIR=`"$folder`"", '/TYPE=full'
Assert (-not (Test-Path "$folder\web\wwwroot\stary-soubor.txt")) 'aktualizace uklidila soubory minulé verze'

Start-Setup $Setup "/DIR=`"$folder`"", '/TYPE=desktop'
Assert ((Test-Path "$folder\Twinfile.exe") -and -not (Test-Path "$folder\web") -and -not (Test-Path "$menu\Twinfile Web.lnk")) 'web jde odebrat zvlášť'

$env:TWINFILE_DATA = "$folder-data"
Start-Setup $Setup '/UPDATE=1'
$env:TWINFILE_DATA = $null
$started = $null
for ($i = 0; $i -lt 100 -and -not $started; $i++) { Start-Sleep -Milliseconds 200; $started = Get-Process Twinfile -ErrorAction SilentlyContinue | Where-Object Path -eq "$folder\Twinfile.exe" }
Assert ([bool]$started) 'aktualizace z programu ho zase spustila'
Assert (-not (Test-Path "$folder\web")) 'aktualizace nechala složku i výběr součástí'
$started | Stop-Process -Force
$started | Wait-Process -Timeout 20 -ErrorAction SilentlyContinue

Set-Content "$folder\moje.txt" 'soubor uživatele'
Start-Setup "$folder\unins000.exe"
# Odinstalátor se dokončuje z dočasné kopie.
for ($i = 0; $i -lt 60 -and ((Test-Path $entry) -or (Test-Path "$folder\unins000.exe")); $i++) { Start-Sleep -Milliseconds 500 }
Assert (-not (Test-Path $entry)) 've Windows po odinstalaci nezůstal'
Assert (-not (Test-Path "$menu\Twinfile.lnk")) 'zástupce je pryč'
Assert (((Get-ChildItem $folder -Recurse -File).Name -join ',') -eq 'moje.txt') 'zůstal jen soubor uživatele'
[IO.Directory]::Delete($folder, $true)
if (Test-Path "$folder-data") { [IO.Directory]::Delete("$folder-data", $true) }
