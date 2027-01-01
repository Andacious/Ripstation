using Ripstation.Services;
using Ripstation.ViewModels;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Ripstation.Terminal;

internal static class SettingsDialog
{
    public static void Edit(IApplication app, MainViewModel model, SettingsStore store)
    {
        using var dialog = TerminalDashboard.Panel("Settings · saved for this Windows user", "settings", rows: 14);
        var settings = model.Settings;
        var makeMkv = TerminalDashboard.Field(dialog, "MakeMKV executable", 0, settings.MakeMkvExePath, 24);
        var handBrake = TerminalDashboard.Field(dialog, "HandBrake executable", 1, settings.HandBrakeExePath, 24);
        var preset = TerminalDashboard.Field(dialog, "Preset file", 2, settings.PresetFilePath, 24);
        var presetName = TerminalDashboard.Field(dialog, "Preset name", 3, settings.PresetName, 24);
        var staging = TerminalDashboard.Field(dialog, "Staging directory", 4, settings.IntermediatePath, 24);
        var output = TerminalDashboard.Field(dialog, "Output directory", 5, settings.OutputPath, 24);
        var cap = TerminalDashboard.Field(dialog, "Maximum active encodes", 7, settings.MaxConcurrentEncodes.ToString(), 24);
        cap.Id = "encode-cap";
        var error = new Label { Id = "settings-error", Y = 9, Width = Dim.Fill() };
        dialog.Add(error);
        TerminalDashboard.AddActionButton(dialog, "_Apply", () =>
        {
            if (model.HasActiveOperations)
            {
                error.Text = "Wait for active jobs to finish.";
                return;
            }
            if (!int.TryParse(cap.Text, out int max) || max < 1)
            {
                error.Text = "Maximum active encodes must be a positive integer.";
                return;
            }

            var draft = new GlobalSettings
            {
                MakeMkvExePath = makeMkv.Text.Trim(),
                HandBrakeExePath = handBrake.Text.Trim(),
                PresetFilePath = preset.Text.Trim(),
                PresetName = presetName.Text.Trim(),
                IntermediatePath = staging.Text.Trim(),
                OutputPath = output.Text.Trim(),
                MaxConcurrentEncodes = max
            };
            if (store.Save(draft) is { } problem)
            {
                error.Text = TerminalDashboard.Display(problem);
                model.LogFromThread(problem);
                return;
            }

            settings.CopyFrom(draft);
            model.LogFromThread($"Settings saved. Up to {max} HandBrake encode(s) may run at once.");
            app.RequestStop(dialog);
        });
        dialog.AddButton(new Button { Title = "_Back" });
        app.Run(dialog);
    }
}
