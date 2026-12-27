using module ..\src\Andacious.Ripstation.psd1

Describe 'rip.ps1 title selection' {
    BeforeAll {
        $rip = Join-Path $PSScriptRoot '..\rip.ps1'
    }

    BeforeEach {
        $testState = @{
            Disk = [Disk]::new(@{ '2' = 'Test disc' })
            Titles = @(
                [Title]::new(@{ '33' = '7'; '8' = '5' })
                [Title]::new(@{ '33' = '3'; '8' = '2' })
                [Title]::new(@{ '33' = '0'; '8' = '5' })
                [Title]::new(@{ '33' = '1'; '8' = '5' })
            )
            Rips = [System.Collections.Generic.List[string]]::new()
        }
        Mock Import-Module {} -ParameterFilter { $Name -eq '.\src\Andacious.Ripstation.psd1' }
        Mock Get-DiskAndTitleInfo { return $testState.Disk, $testState.Titles }
        Mock Backup-DiskMedia { $testState.Rips.Add("$($Title.Id):${Season}:$Episode") }
        Mock Read-Host { '3,1' }
        Mock Write-Warning {}
    }

    It 'assigns exact chapter matches to episodes in scan order and forwards the season' {
        & $rip -MediaName 'Show' -Season 2 -EpisodeStart 4 -EpisodeEnd 6 -ChaptersHint 5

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
}
