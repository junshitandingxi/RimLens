using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RimLens.App.Services;
using RimLens.Core.Discovery;
using RimLens.Core.Models;

namespace RimLens.App.Views;

public partial class GlobalSettingsWindow : Window
{
    private readonly AppUserSettings _settings;

    public GlobalSettingsWindow(AppUserSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        LoadFromSettings(_settings);
    }

    private void LoadFromSettings(AppUserSettings s)
    {
        foreach (ComboBoxItem item in StartupModeCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), s.StartupMode, StringComparison.OrdinalIgnoreCase))
            {
                StartupModeCombo.SelectedItem = item;
                break;
            }
        }
        if (StartupModeCombo.SelectedIndex < 0) StartupModeCombo.SelectedIndex = 0;

        RwPathBox.Text = s.RimWorldInstallPath ?? string.Empty;
        WsPathBox.Text = s.LastModOrWorkspacePath ?? string.Empty;
        ExtractedPathBox.Text = s.ExtractedVanillaTexturesPath ?? string.Empty;
        TargetLangBox.Text = s.TargetLanguageKey;

        PawnCanvasTilesBox.Text = s.DefaultPawnCanvasTiles.ToString("0.##", CultureInfo.InvariantCulture);
        HeadOffsetYBox.Text = s.DefaultHeadOffsetY.ToString("0.##", CultureInfo.InvariantCulture);
        RulerScalesBox.Text = s.RulerScalesCsv;
        WheelScaleStepBox.Text = s.WheelScaleStepPercent.ToString("0.#", CultureInfo.InvariantCulture);
        WheelRotateStepBox.Text = s.WheelRotateStepDeg.ToString("0.#", CultureInfo.InvariantCulture);
        DefaultOpacitySlider.Value = Math.Clamp(s.DefaultEquipOpacity, 0.25, 1.0);
        DefaultOpacityVal.Text = DefaultOpacitySlider.Value.ToString("0.00");
        DefaultShowRulerCheck.IsChecked = s.DefaultShowRuler;
        DefaultShowBaselineCheck.IsChecked = s.DefaultShowBaseline;
        DefaultSmartReplaceCheck.IsChecked = s.DefaultSmartReplace;

        var a = s.ScaleAudit ?? new ScaleAuditSettings();
        AlphaThresholdBox.Text = a.AlphaThreshold.ToString(CultureInfo.InvariantCulture);
        MinTileBox.Text = a.MinEffectiveWorldTile.ToString("0.##", CultureInfo.InvariantCulture);
        MaxTileBox.Text = a.MaxEffectiveWorldTile.ToString("0.##", CultureInfo.InvariantCulture);
        AspectRatioBox.Text = (a.MaxAspectDistortionRatio * 100.0).ToString("0.#", CultureInfo.InvariantCulture);
        CenterOffsetBox.Text = (a.MaxCenterOffsetRatio * 100.0).ToString("0.#", CultureInfo.InvariantCulture);
        WornVarianceBox.Text = (a.MaxWornHeightVariance * 100.0).ToString("0.#", CultureInfo.InvariantCulture);

        CreateBackupCheck.IsChecked = s.CreateXmlBackup;
        ConfirmWriteCheck.IsChecked = s.ConfirmBeforeXmlWrite;
        RaceLibSummaryText.Text = $"已收录全局种族底图：{s.GlobalRaceLibrary.Count} 套 | 自定义新种族预设：{s.AlienPresets.Count} 套";
    }

    private void OnOpacitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DefaultOpacityVal != null)
            DefaultOpacityVal.Text = DefaultOpacitySlider.Value.ToString("0.00");
    }

    private void OnAutoDetectRw(object sender, RoutedEventArgs e)
    {
        var detected = SteamRimWorldLocator.AutoDetect();
        if (detected != null)
            RwPathBox.Text = detected.RootPath;
        else
            MessageBox.Show("未能自动探测到环世界安装目录，请手动点浏览选择。", "未找到", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnBrowseRwPath(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择环世界根目录（包含 Data/Core）" };
        if (dlg.ShowDialog() == true) RwPathBox.Text = dlg.FolderName;
    }

    private void OnClearRwPath(object sender, RoutedEventArgs e) => RwPathBox.Text = string.Empty;

    private void OnBrowseWsPath(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择本地 Mod 开发工作区目录" };
        if (dlg.ShowDialog() == true) WsPathBox.Text = dlg.FolderName;
    }

    private void OnBrowseExtractedPath(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择解包原版 Textures 目录" };
        if (dlg.ShowDialog() == true) ExtractedPathBox.Text = dlg.FolderName;
    }

    private void OnClearExtractedPath(object sender, RoutedEventArgs e) => ExtractedPathBox.Text = string.Empty;

    private void OnClearRaceLib(object sender, RoutedEventArgs e)
    {
        _settings.GlobalRaceLibrary.Clear();
        RaceLibSummaryText.Text = $"已收录全局种族底图：0 套 | 自定义新种族预设：{_settings.AlienPresets.Count} 套";
    }

    private void OnOpenSettingsDir(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppSettingsStore.SettingsDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettingsStore.SettingsDirectory}\"") { UseShellExecute = true });
    }

    private void OnResetDefaults(object sender, RoutedEventArgs e)
    {
        var fresh = new AppUserSettings
        {
            RimWorldInstallPath = _settings.RimWorldInstallPath,
            LastModOrWorkspacePath = _settings.LastModOrWorkspacePath,
            AlienPresets = _settings.AlienPresets,
            GlobalRaceLibrary = _settings.GlobalRaceLibrary
        };
        LoadFromSettings(fresh);
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        _settings.StartupMode = (StartupModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Ask";
        _settings.RimWorldInstallPath = string.IsNullOrWhiteSpace(RwPathBox.Text) ? null : RwPathBox.Text.Trim();
        _settings.LastModOrWorkspacePath = string.IsNullOrWhiteSpace(WsPathBox.Text) ? null : WsPathBox.Text.Trim();
        _settings.ExtractedVanillaTexturesPath = string.IsNullOrWhiteSpace(ExtractedPathBox.Text) ? null : ExtractedPathBox.Text.Trim();
        _settings.TargetLanguageKey = string.IsNullOrWhiteSpace(TargetLangBox.Text) ? "ChineseSimplified" : TargetLangBox.Text.Trim();

        if (TryDouble(PawnCanvasTilesBox.Text, out var ct) && ct >= 0.5 && ct <= 4.0) _settings.DefaultPawnCanvasTiles = ct;
        if (TryDouble(HeadOffsetYBox.Text, out var hy) && hy >= -0.5 && hy <= 1.0) _settings.DefaultHeadOffsetY = hy;
        _settings.RulerScalesCsv = string.IsNullOrWhiteSpace(RulerScalesBox.Text) ? "0.8, 1.0, 1.2, 1.5" : RulerScalesBox.Text.Trim();
        if (TryDouble(WheelScaleStepBox.Text, out var ws) && ws >= 0.5 && ws <= 25) _settings.WheelScaleStepPercent = ws;
        if (TryDouble(WheelRotateStepBox.Text, out var wr) && wr >= 1 && wr <= 45) _settings.WheelRotateStepDeg = wr;
        _settings.DefaultEquipOpacity = DefaultOpacitySlider.Value;
        _settings.DefaultShowRuler = DefaultShowRulerCheck.IsChecked == true;
        _settings.DefaultShowBaseline = DefaultShowBaselineCheck.IsChecked == true;
        _settings.DefaultSmartReplace = DefaultSmartReplaceCheck.IsChecked == true;

        _settings.ScaleAudit ??= new ScaleAuditSettings();
        if (byte.TryParse(AlphaThresholdBox.Text.Trim(), out var alpha) && alpha >= 1 && alpha <= 200)
            _settings.ScaleAudit.AlphaThreshold = alpha;
        if (TryDouble(MinTileBox.Text, out var minT) && minT >= 0.05 && minT <= 2.0) _settings.ScaleAudit.MinEffectiveWorldTile = minT;
        if (TryDouble(MaxTileBox.Text, out var maxT) && maxT >= 0.5 && maxT <= 5.0) _settings.ScaleAudit.MaxEffectiveWorldTile = maxT;
        if (TryDouble(AspectRatioBox.Text, out var ar) && ar >= 1 && ar <= 100) _settings.ScaleAudit.MaxAspectDistortionRatio = ar / 100.0;
        if (TryDouble(CenterOffsetBox.Text, out var co) && co >= 1 && co <= 100) _settings.ScaleAudit.MaxCenterOffsetRatio = co / 100.0;
        if (TryDouble(WornVarianceBox.Text, out var wv) && wv >= 1 && wv <= 100) _settings.ScaleAudit.MaxWornHeightVariance = wv / 100.0;

        _settings.CreateXmlBackup = CreateBackupCheck.IsChecked == true;
        _settings.ConfirmBeforeXmlWrite = ConfirmWriteCheck.IsChecked == true;

        AppSettingsStore.Save(_settings);
        DialogResult = true;
        Close();
    }

    private static bool TryDouble(string text, out double val) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out val);
}
