using System.Text.Json;
using Ripstation.ViewModels;

namespace Ripstation.Services;

public sealed record SettingsLoadResult(GlobalSettings Settings, string? Warning);

public sealed class SettingsStore(string? path = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        RespectNullableAnnotations = true,
        WriteIndented = true,
    };

    private readonly string _path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Ripstation", "settings.json");

    public SettingsLoadResult Load()
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            var settings = JsonSerializer.Deserialize<GlobalSettings>(stream, JsonOptions);
            if (settings is null)
                return UseDefaults("Expected a JSON object.");

            var error = Validate(settings);
            return error is null ? new(settings, null) : UseDefaults(error);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(new GlobalSettings(), null);
        }
        catch (Exception ex) when (ex is JsonException || IsFileError(ex))
        {
            return UseDefaults(ex.Message);
        }
    }

    public static string? Validate(GlobalSettings settings)
    {
        foreach (var (value, label) in new[]
        {
            (settings.MakeMkvExePath, "MakeMKV executable path"),
            (settings.HandBrakeExePath, "HandBrake executable path"),
            (settings.PresetFilePath, "Preset file path"),
            (settings.PresetName, "Preset name"),
            (settings.IntermediatePath, "Staging path"),
            (settings.OutputPath, "Output path"),
        })
        {
            if (string.IsNullOrWhiteSpace(value))
                return $"{label} cannot be blank.";
        }

        return settings.MaxConcurrentEncodes > 0 ? null : "Maximum concurrent encodes must be at least 1.";
    }

    /// <summary>Saves the supplied values without modifying them; returns an error message or null on success.</summary>
    public string? Save(GlobalSettings settings)
    {
        var error = Validate(settings);
        if (error is not null)
            return error;

        string? temporaryPath = null;
        try
        {
            var destination = Path.GetFullPath(_path);
            var directory = Path.GetDirectoryName(destination) ?? throw new IOException("Expected a file path.");
            Directory.CreateDirectory(directory);
            // Stage beside the destination so replacement is a same-volume rename.
            var candidate = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporaryPath = candidate;
                JsonSerializer.Serialize(stream, settings, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, destination, overwrite: true);
            temporaryPath = null;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            error = $"Could not save settings to '{_path}': {ex.Message}";
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    error += $" Could not remove temporary settings file '{temporaryPath}': {ex.Message}";
                }
            }
        }

        return error;
    }

    private SettingsLoadResult UseDefaults(string reason) =>
        new(new GlobalSettings(), $"Could not load settings from '{_path}': {reason} Defaults will be used.");

    private static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
