Describe 'PowerShell MakeMKV pipeline' {
    BeforeAll {
        Import-Module (Join-Path $PSScriptRoot '..\src\Andacious.Ripstation.psd1') -Force
        $makeMkv = Join-Path $TestDrive 'make-mkv.ps1'
        @'
if ($args -contains 'info') {
    'CINFO:2,0,"Test Disc"'
    'TINFO:4,2,0,"Test Title"'
    'TINFO:4,8,0,"5"'
    'TINFO:4,27,0,"scanned.mkv"'
}
elseif ($args -contains '--noscan') {
    exit 2
}
else {
    'MSG:5003,0,0,"Failed to save title 4 to file"'
}
'PRGV:0,0,0'
exit 0
'@ | Set-Content -LiteralPath $makeMkv
    }

    It 'scans and returns moved types accepted by the backup command' {
        $disk, $titles = Get-DiskAndTitleInfo -DiskNumber 2 -MakeMkvExe $makeMkv -Progress
        $backup = Get-Command Backup-DiskMedia

        $disk.GetType() | Should -Be $backup.Parameters.Disk.ParameterType
        $disk.Id | Should -Be 2
        $disk.Name | Should -BeExactly 'Test Disc'
        $titles.Count | Should -Be 1
        $titles[0].GetType() | Should -Be $backup.Parameters.Title.ParameterType
        $titles[0].Id | Should -Be 4
        $titles[0].Chapters | Should -Be 5
        $titles[0].FileName | Should -BeExactly 'scanned.mkv'
    }

    It 'fails on MakeMKV save errors despite a zero process exit code' {
        { Backup-Title -TitleId 4 -DiskNumber 2 -OutputPath $TestDrive -MakeMkvExe $makeMkv -Progress } |
            Should -Throw '*Failed to save title 4 to file*'
    }

    It 'encodes the actual staged filename and cleans up safely: <State>' -TestCases @(
        @{ DiskNumber = 2; State = 'empty staging folder' }
        @{ DiskNumber = 3; State = 'staging folder with another file' }
    ) {
        param($DiskNumber)

        $disk, $titles = Get-DiskAndTitleInfo -DiskNumber $DiskNumber -MakeMkvExe $makeMkv
        $stage = Join-Path $TestDrive $DiskNumber
        $intermediate = Join-Path $stage 'actual.mkv'
        $expected = Join-Path $TestDrive "Show- Name\Season 02\Show- Name - s02e0$DiskNumber.m4v"
        $sidecar = Join-Path $stage 'keep.txt'
        if ($DiskNumber -eq 3) {
            New-Item -ItemType Directory -Path $stage | Out-Null
            New-Item -ItemType File -Path $sidecar | Out-Null
        }
        Mock Backup-Title -ModuleName Andacious.Ripstation {
            New-Item -ItemType File -Path (Join-Path $OutputPath 'actual.mkv') | Out-Null
        }
        Mock Convert-Video -ModuleName Andacious.Ripstation {
            New-Item -ItemType File -Path $OutputFile | Out-Null
        }

        Backup-DiskMedia -Title $titles[0] -Disk $disk -Season 2 -Episode $DiskNumber -MediaName 'Show: Name' -IntermediatePath $TestDrive -OutputPath $TestDrive

        Should -Invoke Backup-Title -ModuleName Andacious.Ripstation -Exactly 1 -ParameterFilter {
            $TitleId -eq 4 -and $DiskNumber -eq $disk.Id -and $OutputPath -eq $stage
        }
        Should -Invoke Convert-Video -ModuleName Andacious.Ripstation -Exactly 1 -ParameterFilter {
            $InputFile -eq $intermediate -and $OutputFile -eq $expected
        }
        $expected | Should -Exist
        $intermediate | Should -Not -Exist
        if ($DiskNumber -eq 3) {
            $sidecar | Should -Exist
        } else {
            $stage | Should -Not -Exist
        }
    }

    It 'replaces only the exact Windows output file for <MediaName>' -TestCases @(
        @{ MediaName = 'The Hunger Games: Catching Fire'; OutputName = 'The Hunger Games- Catching Fire'; OtherName = 'The Hunger Games.m4v' }
        @{ MediaName = 'Movie: [1]'; OutputName = 'Movie- [1]'; OtherName = 'Movie- 1.m4v' }
    ) {
        param($MediaName, $OutputName, $OtherName)

        $disk, $titles = Get-DiskAndTitleInfo -DiskNumber 4 -MakeMkvExe $makeMkv
        $expected = Join-Path $TestDrive "$OutputName.m4v"
        $other = Join-Path $TestDrive $OtherName
        Set-Content -LiteralPath $expected -Value 'old output'
        Set-Content -LiteralPath $other -Value 'keep this'
        Mock Backup-Title -ModuleName Andacious.Ripstation {
            Set-Content -LiteralPath (Join-Path $OutputPath 'actual [1].mkv') -Value 'staged input'
        }
        Mock Convert-Video -ModuleName Andacious.Ripstation {
            Test-Path -LiteralPath $OutputFile | Should -BeFalse
            Set-Content -LiteralPath $OutputFile -Value 'new output'
        }

        Backup-DiskMedia -Title $titles[0] -Disk $disk -MediaName $MediaName -IntermediatePath $TestDrive -OutputPath $TestDrive

        Should -Invoke Convert-Video -ModuleName Andacious.Ripstation -Exactly 1 -ParameterFilter {
            $InputFile -eq (Join-Path $TestDrive '4\actual [1].mkv') -and $OutputFile -eq $expected
        }
        Get-Content -LiteralPath $expected | Should -BeExactly 'new output'
        Get-Content -LiteralPath $other | Should -BeExactly 'keep this'
    }
}
