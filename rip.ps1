[CmdletBinding()]
param
(
    [string]$MediaName = '',
    [string]$DiskNumber = '0',
    [string]$IntermediatePath = 'S:\MKV',
    [string]$OutputPath = 'S:\Plex\Media\Movies',
    [int]$Season = 0,
    [int]$EpisodeStart = 0,
    [int]$EpisodeEnd = 0,
    [ValidateSet('Longest', 'Shortest', 'First', 'Last')]
    [string]$AutoChoose = '',
    [switch]$Eject,
    [int]$ChaptersHint = 0,
    [switch]$TakeFirstMatchingHints
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
$PSStyle.Progress.View = 'Classic'

if ($PSBoundParameters.ContainsKey('Debug') -and $PSBoundParameters.Debug)
{
    Write-Debug 'Removing Andacious.Ripstation.* modules...'
    Get-Module Andacious.Ripstation.* | Remove-Module -Force
}

Import-Module (Join-Path $PSScriptRoot 'src\Andacious.Ripstation.psd1') -Force

$scanningMessage = "Scanning disk $DiskNumber for titles..."
Write-Host $scanningMessage -ForegroundColor Cyan

$disk, $titleInfo = Get-DiskAndTitleInfo -DiskNumber $DiskNumber -Progress

Write-Host "Found $($titleInfo.Count) titles on disk $DiskNumber - $($disk.Name):" -ForegroundColor Cyan

foreach ($title in $titleInfo)
{
    Write-Host "Title ID $($title.Id): $($title.FileName) - $($title.Duration) - $($title.SizeInBytes) - $($title.Chapters) chapters"
}

$titles = @()
if ($ChaptersHint -ne 0 -and $EpisodeStart -ne 0 -and $EpisodeEnd -ne 0 -and $EpisodeEnd -ge $EpisodeStart)
{
    $episodeCount = $EpisodeEnd - $EpisodeStart + 1
    $matchingTitles = @($titleInfo | Where-Object -Property Chapters -EQ $ChaptersHint)

    if ($matchingTitles.Count -eq 0)
    {
        Write-Warning "No titles match the chapter hint of $ChaptersHint."
    }
    elseif ($matchingTitles.Count -eq $episodeCount -or ($TakeFirstMatchingHints -and $matchingTitles.Count -gt $episodeCount))
    {
        $titles = @($matchingTitles | Select-Object -First $episodeCount | ForEach-Object { [string]$_.Id })
    }
}

if ($titles.Count -eq 0)
{
    if ($AutoChoose)
    {
        $selected = switch ($AutoChoose)
        {
            'Longest'  { $titleInfo | Sort-Object Duration -Descending | Select-Object -First 1 }
            'Shortest' { $titleInfo | Sort-Object Duration | Select-Object -First 1 }
            'First'    { $titleInfo | Select-Object -First 1 }
            'Last'     { $titleInfo | Select-Object -Last 1 }
        }
        $titles = ,[string]$selected.Id
        Write-Host "Auto-selected title $($selected.Id) ($AutoChoose): $($selected.FileName) - $($selected.Duration)" -ForegroundColor Cyan
    }
    elseif ($titleInfo.Count -eq 1)
    {
        $titles = ,[string]$titleInfo[0].Id
        Write-Warning "Only one title was found on disk $diskNumber; defaulting to title $titles"
    }
    else
    {
        Write-Host 'Select title ID(s):'
        $titles = (Read-Host).Split(',', [System.StringSplitOptions]::RemoveEmptyEntries)
    }
}

Write-Host "Ripping $($titles.Count) titles: $titles"

$episodeNumbers = ($EpisodeStart..$EpisodeEnd)

if ($episodeNumbers.Count -ne $titles.Count)
{
    throw "Episode <-> title count mismatch"
}

for ($i = 0; $i -lt $titles.Count; $i++)
{
    $titleId = $titles[$i]
    $title = $titleInfo | Where-Object -Property Id -EQ $titleId
    $episode = $episodeNumbers[$i]

    Backup-DiskMedia -Title $title -Disk $disk -Season $Season -Episode $episode -MediaName $MediaName -IntermediatePath $IntermediatePath -OutputPath $OutputPath
}

if ($Eject)
{
    Open-DiskDrive
}