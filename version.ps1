<#
Z historie Gitu zjistí číslo verze pro aktuální commit a do src\Twinfile.Core\changelog.json zapíše, co je v které verzi nového.
Stejné pravidlo jako ParcelTracker a VERA: VERSION (major.minor, zvyšuje se ručně) + počet commitů s přenosem řádů,
třetí číslo 0–19, druhé 0–9. VERSION 0.9 a 22 commitů = 1.0.2.
Hranice vydaných verzí v novinkách určují štítky „v1.2.3“, u verzí před 1.0 číslo na začátku commitu („0.12.1: …“, „Verze 0.13.0, …“).
S -Notes uloží popis této verze jako Markdown. Vrací číslo verze.
#>
param([string]$Notes)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object Text.UTF8Encoding $false

if ((git -C $PSScriptRoot rev-parse --is-shallow-repository) -eq 'true') { throw 'Neúplná historie by dala špatnou verzi, použij fetch-depth: 0.' }
[int]$major, [int]$minor = (Get-Content (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim() -split '\.'
$total = $major * 200 + $minor * 20 + [int](git -C $PSScriptRoot rev-list --count HEAD)
if ($LASTEXITCODE -ne 0) { throw 'Historii Gitu nejde přečíst.' }
$current = [version]('{0}.{1}.{2}' -f [math]::Floor($total / 200), ([math]::Floor($total / 20) % 10), ($total % 20))

# Vnitřní změny uživatele nezajímají a do novinek nepatří.
$internal = '^(úklid|uklid|testy?\b|docs|chore|refactor|ci\b|readme)'

$log = git -C $PSScriptRoot log --first-parent --reverse --date=short '--format=%H%x1f%ad%x1f%D%x1f%s%x1f%b%x1e'
if ($LASTEXITCODE -ne 0) { throw 'Historii Gitu nejde přečíst.' }

$versions = New-Object Collections.Generic.List[object]
$waiting = New-Object Collections.Generic.List[object]
$last = [version]'0.0.0'

function Add-Version([version]$number, [string]$date) {
    $changes = @($waiting | Where-Object { -not $_.internal } | ForEach-Object { [ordered]@{ title = $_.title; details = $_.details } })
    [array]::Reverse($changes)
    $versions.Insert(0, [ordered]@{ version = "$number"; date = $date; changes = $changes })
    $waiting.Clear()
}

$date = ''
foreach ($record in ($log -join "`n") -split [char]0x1e) {
    if (-not $record.Trim()) { continue }
    $hash, $date, $refs, $title, $body = $record.Trim("`n") -split [char]0x1f
    $number = $null
    if ($refs -match 'tag: v(\d+\.\d+\.\d+)(,|$)') { $number = [version]$Matches[1] }
    if ($title -match '^(?:Verze )?(0\.\d+\.\d+)[:,]\s*(.+)$') {
        if (-not $number) { $number = [version]$Matches[1] }
        $title = $Matches[2].Substring(0, 1).ToUpper() + $Matches[2].Substring(1)
    }
    $details = @($body -split "`n" | Where-Object { $_ -match '^\s*[-*]\s+\S' } | ForEach-Object { ($_ -replace '^\s*[-*]\s+').Trim() })
    $waiting.Add([pscustomobject]@{ internal = $title -match $internal; title = $title; details = $details })
    # Commit bez vyššího čísla (třeba štítek na starém místě) novou verzi nezačíná.
    if ($number -and $number -gt $last) { $last = $number; Add-Version $number $date }
}
if ($waiting.Count) { Add-Version $current $date }

$utf8 = New-Object Text.UTF8Encoding $false
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'src\Twinfile.Core\changelog.json'), (ConvertTo-Json $versions -Depth 6), $utf8)
if ($Notes) {
    $lines = foreach ($change in $versions[0].changes) {
        "- **$($change.title)**"
        foreach ($detail in $change.details) { "  - $detail" }
    }
    if (-not $lines) { $lines = 'Vnitřní úpravy bez viditelných změn.' }
    [IO.File]::WriteAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Notes), ($lines -join "`n") + "`n", $utf8)
}
"$current"
