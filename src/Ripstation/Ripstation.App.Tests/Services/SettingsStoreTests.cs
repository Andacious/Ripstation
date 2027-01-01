using Ripstation.Services;
using Ripstation.ViewModels;

namespace RipstationApp.Tests.Services;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory, $"Ripstation.settings-tests-{Guid.NewGuid():N}");
    private string SettingsPath => Path.Combine(_directory, "settings.json");

    [Fact]
    public void Save_ReplacesExistingFileAndRoundTripsAllSettings()
    {
        var store = new SettingsStore(SettingsPath);
        Assert.Null(store.Save(new GlobalSettings()));
        var expected = new GlobalSettings
        {
            MakeMkvExePath = @"D:\uninstalled\makemkv.exe",
            HandBrakeExePath = @"D:\uninstalled\handbrake.exe",
            PresetFilePath = @"D:\uninstalled\preset.json",
            PresetName = "Custom Preset",
            IntermediatePath = @"D:\staging",
            OutputPath = @"E:\movies",
            MaxConcurrentEncodes = 1,
        };

        Assert.Null(store.Save(expected));
        var result = new SettingsStore(SettingsPath).Load();

        Assert.Null(result.Warning);
        Assert.Equivalent(expected, result.Settings);
        Assert.Equal(SettingsPath, Assert.Single(Directory.EnumerateFileSystemEntries(_directory)));
    }

    [Fact]
    public void Load_MissingFileUsesDefaultsWithoutCreatingDirectory()
    {
        var result = new SettingsStore(SettingsPath).Load();

        Assert.Null(result.Warning);
        AssertDefaults(result.Settings);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void Load_PartialSettingsKeepDefaultsForOmittedValues()
    {
        WriteExistingFile("""{"presetName":"Custom Preset"}""");

        var result = new SettingsStore(SettingsPath).Load();

        Assert.Null(result.Warning);
        Assert.Equivalent(new GlobalSettings { PresetName = "Custom Preset" }, result.Settings);
    }

    [Theory]
    [InlineData("{\"presetName\":\"unfinished\"")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"outputPath":"custom","maxConcurrentEncodes":0}""")]
    [InlineData("""{"maxConcurrentEncodes":"2"}""")]
    [InlineData("""{"maxConcurrentEncodes":4,"outputPath":" "}""")]
    [InlineData("""{"maxConcurrentEncodes":4,"presetName":null}""")]
    public void Load_InvalidFileWarnsAndUsesDefaultsWithoutChangingTheFile(string content)
    {
        WriteExistingFile(content);

        var result = new SettingsStore(SettingsPath).Load();

        Assert.NotNull(result.Warning);
        Assert.Contains(SettingsPath, result.Warning);
        AssertDefaults(result.Settings);
        Assert.Equal(content, File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void Load_UnreadableTargetWarnsAndUsesDefaults()
    {
        Directory.CreateDirectory(SettingsPath);

        var result = new SettingsStore(SettingsPath).Load();

        Assert.NotNull(result.Warning);
        Assert.Contains(SettingsPath, result.Warning);
        AssertDefaults(result.Settings);
        Assert.True(Directory.Exists(SettingsPath));
    }

    [Fact]
    public void Save_InvalidDraftDoesNotReplaceExistingFile()
    {
        var store = new SettingsStore(SettingsPath);
        const string original = """{"presetName":"Original"}""";
        WriteExistingFile(original);
        var draft = new GlobalSettings { MaxConcurrentEncodes = -1 };

        Assert.Contains("at least 1", store.Save(draft));
        draft.MaxConcurrentEncodes = 1;
        draft.MakeMkvExePath = " ";
        Assert.Contains("MakeMKV executable path", store.Save(draft));

        Assert.Equal(original, File.ReadAllText(SettingsPath));
        Assert.Equal(SettingsPath, Assert.Single(Directory.EnumerateFileSystemEntries(_directory)));
    }

    [Fact]
    public void Save_LockedDestinationKeepsOriginalAndCleansUpTemporaryFile()
    {
        var store = new SettingsStore(SettingsPath);
        const string original = """{"presetName":"Original"}""";
        WriteExistingFile(original);

        using (File.Open(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = store.Save(new GlobalSettings { PresetName = "Replacement" });
            Assert.NotNull(error);
            Assert.Contains(SettingsPath, error);
        }

        Assert.Equal(original, File.ReadAllText(SettingsPath));
        Assert.Equal(SettingsPath, Assert.Single(Directory.EnumerateFileSystemEntries(_directory)));
    }

    private void WriteExistingFile(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, content);
    }

    private static void AssertDefaults(GlobalSettings settings) =>
        Assert.Equivalent(new GlobalSettings { MaxConcurrentEncodes = 2 }, settings);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
