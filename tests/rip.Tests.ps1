Describe 'rip.ps1 title selection' {
    BeforeAll {
        $rip = Join-Path $PSScriptRoot '..\rip.ps1'
        Import-Module (Join-Path $PSScriptRoot '..\src\Andacious.Ripstation.psd1')
        $backup = Get-Command Backup-DiskMedia
        $diskType = $backup.Parameters.Disk.ParameterType
        $titleType = $backup.Parameters.Title.ParameterType
    }

    BeforeEach {
        $testState = @{
            Disk = $diskType::new(@{ '2' = 'Test disc' })
            Titles = @(
                $titleType::new(@{ '33' = '7'; '8' = '5'; '9' = '00:20:00' })
                $titleType::new(@{ '33' = '3'; '8' = '2'; '9' = '00:30:00' })
                $titleType::new(@{ '33' = '0'; '8' = '5'; '9' = '00:10:00' })
                $titleType::new(@{ '33' = '1'; '8' = '5'; '9' = '00:25:00' })
            )
            Rips = [System.Collections.Generic.List[string]]::new()
        }
        Mock Import-Module {} -ParameterFilter { $Name -eq '.\src\Andacious.Ripstation.psd1' }
        Mock Get-DiskAndTitleInfo { return $testState.Disk, $testState.Titles }
        Mock Backup-DiskMedia { $testState.Rips.Add("$($Title.Id):${Season}:$Episode") } -RemoveParameterType Title,Disk
        Mock Read-Host { '3,1' }
        Mock Write-Warning {}
    }

    It 'uses exact chapter matches before AutoChoose and forwards the season in scan order' {
        & $rip -MediaName 'Show' -Season 2 -EpisodeStart 4 -EpisodeEnd 6 -ChaptersHint 5 -AutoChoose Longest

        ($testState.Rips -join ',') | Should -Be '7:2:4,0:2:5,1:2:6'
        Should -Not -Invoke Read-Host
    }

    It 'takes only the first requested matches when enabled' {
        & $rip -MediaName 'Show' -Season 2 -EpisodeStart 4 -EpisodeEnd 5 -ChaptersHint 5 -TakeFirstMatchingHints

        ($testState.Rips -join ',') | Should -Be '7:2:4,0:2:5'
        Should -Not -Invoke Read-Host
    }

    It 'accepts ID zero as the only selected match' {
        $testState.Titles[0].Chapters = 2
        $testState.Titles[3].Chapters = 2
        & $rip -MediaName 'Show' -Season 2 -EpisodeStart 4 -EpisodeEnd 4 -ChaptersHint 5

        ($testState.Rips -join ',') | Should -Be '0:2:4'
        Should -Not -Invoke Read-Host
    }

    It 'falls back to manual selection for <Scenario>' -TestCases @(
        @{ Scenario = 'extra matches without the switch'; Hint = 5; TakeFirst = $false }
        @{ Scenario = 'too few matches even with the switch'; Hint = 2; TakeFirst = $true }
        @{ Scenario = 'no matches'; Hint = 8; TakeFirst = $true }
    ) {
        param($Hint, $TakeFirst)

        & $rip -MediaName 'Show' -Season 2 -EpisodeStart 4 -EpisodeEnd 5 -ChaptersHint $Hint -TakeFirstMatchingHints:$TakeFirst

        ($testState.Rips -join ',') | Should -Be '3:2:4,1:2:5'
        Should -Invoke Read-Host -Exactly 1
        if ($Hint -eq 8) {
            Should -Invoke Write-Warning -Exactly 1 -ParameterFilter { $Message -like '*No titles match*' }
        }
    }

    It 'preserves single-title fallback when there is no episode range' {
        $testState.Titles = @($testState.Titles[2])
        & $rip -MediaName 'Movie' -ChaptersHint 5

        ($testState.Rips -join ',') | Should -Be '0:0:0'
        Should -Not -Invoke Read-Host
        Should -Invoke Write-Warning -Exactly 1 -ParameterFilter { $Message -like '*Only one title*' }
    }

    It 'skips chapter selection for a descending episode range' {
        & $rip -MediaName 'Show' -Season 2 -EpisodeStart 5 -EpisodeEnd 4 -ChaptersHint 5 -TakeFirstMatchingHints

        ($testState.Rips -join ',') | Should -Be '3:2:5,1:2:4'
        Should -Invoke Read-Host -Exactly 1
    }

    It 'uses AutoChoose <Strategy> when the chapter hint does not match' -TestCases @(
        @{ Strategy = 'Longest'; TitleId = 3 }
        @{ Strategy = 'Shortest'; TitleId = 0 }
        @{ Strategy = 'First'; TitleId = 7 }
        @{ Strategy = 'Last'; TitleId = 1 }
    ) {
        param($Strategy, $TitleId)

        & $rip -MediaName 'Show' -Season 2 -EpisodeStart 4 -EpisodeEnd 4 -ChaptersHint 8 -AutoChoose $Strategy

        ($testState.Rips -join ',') | Should -Be "${TitleId}:2:4"
        Should -Not -Invoke Read-Host
    }
}
