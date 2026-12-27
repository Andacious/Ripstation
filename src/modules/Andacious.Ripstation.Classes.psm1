class Disk
{
    [int]$Id
    [string]$Type
    [string]$Name
    [string]$AlternateName

    Disk ([Hashtable] $RawDiskInfo)
    {
        if (!$RawDiskInfo)
        {
            throw 'Parameter RawDiskInfo required'
        }

        $this.Id = [int]$RawDiskInfo['33']
        $this.Type = $RawDiskInfo['1']
        $this.Name = $RawDiskInfo['2']
        $this.AlternateName = $RawDiskInfo['30']
    }
}

class Title
{
    [int]$Id
    [string]$Name
    [string]$FileName
    [int]$Chapters
    [timespan]$Duration
    [long]$SizeInBytes

    Title ([Hashtable] $RawTitleInfo)
    {
        if (!$RawTitleInfo)
        {
            throw 'Parameter RawDiskInfo required'
        }

        $this.Id = [int]$RawTitleInfo['33']
        $this.Name = $RawTitleInfo['2']
        $this.FileName = $RawTitleInfo['27']
        $this.Chapters = [int]$RawTitleInfo['8']
        $this.Duration = $RawTitleInfo['9'] ?? [timespan]::Zero
        $this.SizeInBytes = [long]$RawTitleInfo['11']
    }
}
