using module ..\src\Andacious.Ripstation.psd1

Describe 'Get-MediaFilePath' {
    It 'sanitizes invalid characters in movie and TV paths for <Name>' -TestCases @(
        @{ Name = 'Star Trek: Voyager'; SafeName = 'Star Trek- Voyager' }
        @{ Name = 'The Hunger Games: Catching Fire'; SafeName = 'The Hunger Games- Catching Fire' }
        @{ Name = 'Movie: [Special]/?'; SafeName = 'Movie- [Special]' }
        @{ Name = ':'; SafeName = '-' }
        @{ Name = 'STAR_TREK'; SafeName = 'STAR_TREK' }
    ) {
        param($Name, $SafeName)

        $moviePath = Get-MediaFilePath $TestDrive $Name 0 0
        $tvPath = Get-MediaFilePath $TestDrive $Name 2 3

        $moviePath | Should -BeExactly "$TestDrive\$SafeName.m4v"
        $tvPath | Should -BeExactly "$TestDrive\$SafeName\Season 02\$SafeName - s02e03.m4v"
    }

    It 'rejects a media name made entirely of invalid filename characters' {
        { Get-MediaFilePath $TestDrive '?*' 0 0 } | Should -Throw '*does not contain a usable filename*'
    }
}
