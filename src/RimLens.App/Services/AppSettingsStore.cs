using System.IO;
using System.Text.Json;
using RimLens.Core.Models;

namespace RimLens.App.Services;

public sealed class AppUserSettings
{
    // 1. Paths & Startup
    public string? RimWorldInstallPath { get; set; }
    public string? ExtractedVanillaTexturesPath { get; set; }
    public string? LastModOrWorkspacePath { get; set; }
    public string StartupMode { get; set; } = "Ask"; // Ask / Simple / Pro
    public string TargetLanguageKey { get; set; } = "ChineseSimplified";

    // 2. Stage & Rendering Parameters
    public double DefaultHeadOffsetY { get; set; } = 0.34;
    public double DefaultPawnCanvasTiles { get; set; } = 1.5;
    public bool DefaultShowRuler { get; set; } = true;
    public string RulerScalesCsv { get; set; } = "0.8, 1.0, 1.2, 1.5";
    public bool DefaultShowBaseline { get; set; } = true;
    public bool DefaultSmartReplace { get; set; } = true;
    public double WheelScaleStepPercent { get; set; } = 4.0;
    public double WheelRotateStepDeg { get; set; } = 5.0;
    public double DefaultEquipOpacity { get; set; } = 1.0;

    // 3. Audit & Scale Thresholds
    public ScaleAuditSettings ScaleAudit { get; set; } = new();

    // 4. XML Write Safety
    public bool CreateXmlBackup { get; set; } = true;
    public bool ConfirmBeforeXmlWrite { get; set; } = true;

    // 5. Saved Race Backdrops
    public List<AlienBackdropPreset> AlienPresets { get; set; } = new();
    public List<AlienBackdropPreset> GlobalRaceLibrary { get; set; } = new();

    public double[] ParseRulerScales()
    {
        var list = new List<double>();
        foreach (var part in (RulerScalesCsv ?? "0.8, 1.0, 1.2, 1.5").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0.2 && v <= 4.0)
                list.Add(v);
        }
        return list.Count > 0 ? list.Distinct().OrderBy(x => x).ToArray() : [0.8, 1.0, 1.2, 1.5];
    }
}

public static class AppSettingsStore
{
    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RimLens");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppUserSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppUserSettings>(json, JsonOpts);
                if (loaded != null)
                {
                    loaded.ScaleAudit ??= new ScaleAuditSettings();
                    return loaded;
                }
            }
        }
        catch { }
        return new AppUserSettings();
    }

    public static void Save(AppUserSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOpts));
        }
        catch { }
    }
}
