<#
.SYNOPSIS
  Aggregates the TIMING lines in voice-dictation.log into a readable picture of
  where the post-speech wait goes, and how it changes with dictation length.

.DESCRIPTION
  The app writes one TIMING line per dictation at the moment the text is pasted:

    TIMING | wait=972ms words=31 audio=14.2s transcribe=575ms polish=313ms
             format=1ms clipboard=53ms speculative=no

  "wait" is capture-stopped to text-on-screen - the pause the user actually sits
  through. It excludes how long they spoke and the silence timeout they chose,
  both of which would otherwise swamp the number being tuned.

  The word buckets exist because cost does not scale evenly with length:
  transcription grows with audio, while cleanup steps up each time the transcript
  crosses a chunk boundary (MessageFormatter.CleanupChunkChars).

.EXAMPLE
  .\tools\timing-report.ps1
  .\tools\timing-report.ps1 -Last 50
  .\tools\timing-report.ps1 -Path "C:\path\to\voice-dictation.log" -Slowest 5
#>
[CmdletBinding()]
param(
    [string] $Path,
    [int]    $Last = 0,
    [int]    $Slowest = 5
)

if (-not $Path) {
    $Path = Join-Path (Split-Path $PSScriptRoot -Parent) `
        "bin\Release\net8.0-windows\win-x64\publish\voice-dictation.log"
}

if (-not (Test-Path $Path)) {
    Write-Error "No log at $Path"
    return
}

# sense=... is optional so logs written before the check existed still parse.
$pattern = 'TIMING\s+\|\s+wait=(?<wait>-?\d+)ms\s+words=(?<words>\d+)\s+audio=(?<audio>[\d.]+)s\s+' +
           'transcribe=(?<tr>\d+)ms\s+polish=(?<po>\d+)ms\s+format=(?<fo>\d+)ms\s+' +
           '(?:sense=(?<sense>\w+)/(?<sems>\d+)ms\s+)?' +
           'clipboard=(?<cb>\d+)ms\s+speculative=(?<spec>\w+)'

$rows = Get-Content $Path | ForEach-Object {
    if ($_ -match $pattern) {
        [PSCustomObject]@{
            Wait        = [int]$Matches.wait
            Words       = [int]$Matches.words
            Audio       = [double]$Matches.audio
            Transcribe  = [int]$Matches.tr
            Polish      = [int]$Matches.po
            Format      = [int]$Matches.fo
            Clipboard   = [int]$Matches.cb
            Speculative = $Matches.spec
            Sense       = if ($Matches.sense) { $Matches.sense } else { 'off' }
            SenseMs     = if ($Matches.sems)  { [int]$Matches.sems } else { 0 }
        }
    }
}

if (-not $rows) {
    Write-Host "No TIMING lines found in $Path."
    Write-Host "They are written from v3.10.0 onward - dictate a few times first."
    return
}

if ($Last -gt 0) { $rows = $rows | Select-Object -Last $Last }

function Stat($values) {
    if (-not $values -or $values.Count -eq 0) { return [PSCustomObject]@{ Median = 0; P90 = 0 } }
    $sorted = @($values | Sort-Object)
    $median = $sorted[[int][Math]::Floor(($sorted.Count - 1) / 2)]
    $p90    = $sorted[[int][Math]::Floor(($sorted.Count - 1) * 0.9)]
    [PSCustomObject]@{ Median = [int]$median; P90 = [int]$p90 }
}

# Buckets straddle 12 words deliberately: that is where the wait was reported to
# start tripping up, so the boundary is placed to make a step visible rather than
# averaged away.
$buckets = @(
    @{ Name = '1-6 words';   Min = 1;  Max = 6 },
    @{ Name = '7-12 words';  Min = 7;  Max = 12 },
    @{ Name = '13-25 words'; Min = 13; Max = 25 },
    @{ Name = '26-50 words'; Min = 26; Max = 50 },
    @{ Name = '50+ words';   Min = 51; Max = [int]::MaxValue }
)

Write-Host ""
Write-Host "Post-speech wait, by dictation length   ($($rows.Count) dictations)" -ForegroundColor Cyan
Write-Host ("  source: {0}" -f $Path) -ForegroundColor DarkGray
Write-Host ""

$table = foreach ($b in $buckets) {
    $set = @($rows | Where-Object { $_.Words -ge $b.Min -and $_.Words -le $b.Max })
    if ($set.Count -eq 0) { continue }
    $w = Stat ($set | ForEach-Object { $_.Wait })
    [PSCustomObject]@{
        Length        = $b.Name
        N             = $set.Count
        'Wait median' = "$($w.Median)ms"
        'Wait p90'    = "$($w.P90)ms"
        'Transcribe'  = "$((Stat ($set | ForEach-Object { $_.Transcribe })).Median)ms"
        'Cleanup'     = "$((Stat ($set | ForEach-Object { $_.Polish })).Median)ms"
        'Specul. hit' = "{0:P0}" -f (@($set | Where-Object { $_.Speculative -eq 'used' }).Count / $set.Count)
    }
}
$table | Format-Table -AutoSize

$spec = @($rows | Where-Object { $_.Speculative -eq 'used' })
$norm = @($rows | Where-Object { $_.Speculative -ne 'used' })
Write-Host "Speculation" -ForegroundColor Cyan
Write-Host ("  used    : {0,3} dictations, median wait {1}ms" -f $spec.Count, (Stat ($spec | ForEach-Object { $_.Wait })).Median)
Write-Host ("  not used: {0,3} dictations, median wait {1}ms" -f $norm.Count, (Stat ($norm | ForEach-Object { $_.Wait })).Median)
Write-Host ""

$checked = @($rows | Where-Object { $_.Sense -ne 'off' })
if ($checked.Count -gt 0) {
    $suspect = @($checked | Where-Object { $_.Sense -eq 'suspect' })
    Write-Host "Sense check" -ForegroundColor Cyan
    Write-Host ("  checked : {0,3} dictations, median cost {1}ms" -f $checked.Count, (Stat ($checked | ForEach-Object { $_.SenseMs })).Median)
    Write-Host ("  flagged : {0,3} ({1:P0}) - see SENSE-SUSPECT lines in the log for the phrase" -f $suspect.Count, ($suspect.Count / $checked.Count))
    Write-Host ""
}

if ($Slowest -gt 0) {
    Write-Host "Slowest $Slowest" -ForegroundColor Cyan
    $rows | Sort-Object Wait -Descending | Select-Object -First $Slowest |
        Format-Table Wait, Words, Audio, Transcribe, Polish, Format, Clipboard, Speculative -AutoSize
}
