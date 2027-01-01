using module .\Andacious.Ripstation.Classes.psm1

$ErrorActionPreference = 'Stop'
$InformationPreference = 'Continue'
Set-StrictMode -Version 3.0

function Backup-DiskMedia
{
    <#
    .SYNOPSIS
    Rips and encodes a title from a disk to an output file.

    .DESCRIPTION
    Backs up a specific title from a disk using MakeMKV to an intermediate MKV file,
    then encodes it to M4V format using HandBrake, and removes the intermediate file.

    .PARAMETER Title
    The Title object containing information about the title to rip.

    .PARAMETER Disk
    The Disk object containing information about the source disk.

    .PARAMETER Season
    The season number for TV show episodes (used in output filename).

    .PARAMETER Episode
    The episode number for TV show episodes (used in output filename).

    .PARAMETER MediaName
    The name for the media file. If not specified, uses the title or disk name.

    .PARAMETER IntermediatePath
    The path where intermediate MKV files will be stored during ripping.

    .PARAMETER OutputPath
    The final output path for the encoded M4V files.

    .EXAMPLE
    Backup-DiskMedia -Title $title -Disk $disk -Episode 1 -MediaName "MyShow" -IntermediatePath "C:\Temp" -OutputPath "C:\Media"

    .EXAMPLE
    Backup-DiskMedia -Title $title -Disk $disk -Season 1 -Episode 3 -MediaName "Series" -IntermediatePath "S:\MKV" -OutputPath "S:\Plex\Media\TV"
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param
    (
        [Parameter(Mandatory)]
        [Title]$Title,

        [Parameter(Mandatory)]
        [Disk]$Disk,

        [int]$Season,

        [int]$Episode,

        [ValidateNotNullOrEmpty()]
        [string]$MediaName,

        [Parameter(Mandatory)]
        [ValidateNotNullOrEmpty()]
        [string]$IntermediatePath,

        [Parameter(Mandatory)]
        [ValidateNotNullOrEmpty()]
        [string]$OutputPath
    )

    if (!$MediaName)
    {
        $name = if ($Title.Name) { $Title.Name } else { $Disk.Name }
        $MediaName = Get-TitleFileName $name
    }

    $m4vPath = Get-MediaFilePath $OutputPath $MediaName $Season $Episode
    $diskIntermediatePath = Join-Path $IntermediatePath $Disk.Id
    Write-Information "Ripping title $($Title.Id) - '$MediaName' to staging path: $diskIntermediatePath"

    if (-not (Test-Path -LiteralPath $diskIntermediatePath))
    {
        New-Item $diskIntermediatePath -ItemType Directory -Force | Out-Null
    }

    # Remove any pre-existing MKV with the scanned filename before ripping
    $expectedMkvPath = Join-Path $diskIntermediatePath $Title.FileName
    if (Test-Path -LiteralPath $expectedMkvPath -PathType Leaf)
    {
        if ($PSCmdlet.ShouldProcess($expectedMkvPath, 'Delete existing file'))
        {
            Write-Warning "Deleting existing file: $expectedMkvPath"
            Remove-Item -LiteralPath $expectedMkvPath -Force
        }
    }

    $mkvPath = $null

    if ($PSCmdlet.ShouldProcess("Title $($Title.Id)", 'Rip to MKV'))
    {
        Backup-Title -TitleId $Title.Id -OutputPath $diskIntermediatePath -DiskNumber $Disk.Id -Progress

        # Discover the actual file MakeMKV wrote — its name may differ from Title.FileName
        $mkvFiles = @(Get-ChildItem -LiteralPath $diskIntermediatePath -Filter '*.mkv' -File)
        if ($mkvFiles.Count -eq 0)
        {
            throw "MakeMKV reported success but no MKV file was found in: $diskIntermediatePath"
        }
        if ($mkvFiles.Count -gt 1)
        {
            throw "Multiple MKV files found in: $diskIntermediatePath (expected exactly one)"
        }
        $mkvPath = $mkvFiles[0].FullName
        Write-Information "Found MKV at: $mkvPath"
    }

    Write-Information "Encoding title $($Title.Id) - '$MediaName' to: $m4vPath"

    if (Test-Path -LiteralPath $m4vPath -PathType Leaf)
    {
        if ($PSCmdlet.ShouldProcess($m4vPath, 'Delete existing file'))
        {
            Write-Warning "Deleting existing file: $m4vPath"
            Remove-Item -LiteralPath $m4vPath -Force
        }
    }

    $m4vDirectory = Split-Path $m4vPath -Parent
    if (-not (Test-Path -LiteralPath $m4vDirectory))
    {
        New-Item $m4vDirectory -ItemType Directory -Force | Out-Null
    }

    if ($mkvPath -and $PSCmdlet.ShouldProcess($m4vPath, 'Convert to M4V'))
    {
        Convert-Video -InputFile $mkvPath -OutputFile $m4vPath

        if ((Test-Path -LiteralPath $mkvPath) -and $PSCmdlet.ShouldProcess($mkvPath, 'Delete intermediate MKV'))
        {
            Remove-Item -LiteralPath $mkvPath -Force
        }

        if (-not (Get-ChildItem -LiteralPath $diskIntermediatePath -Force | Select-Object -First 1) -and
            $PSCmdlet.ShouldProcess($diskIntermediatePath, 'Delete empty intermediate staging directory'))
        {
            [IO.Directory]::Delete((Convert-Path -LiteralPath $diskIntermediatePath))
        }
    }
}
