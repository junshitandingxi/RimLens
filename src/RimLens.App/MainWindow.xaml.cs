using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RimLens.App.Controls;
using RimLens.App.Services;
using RimLens.App.Views;
using RimLens.Core.Analysis;
using RimLens.Core.Discovery;
using RimLens.Core.Models;

namespace RimLens.App;

public partial class MainWindow : Window
{
    private readonly WpfImageMetricsReader _imageReader = new();
    private readonly ModScanner _scanner;
    private AppUserSettings _settings;

    private List<ModInfo> _allCatalogMods = new();
    private List<ModInfo> _workspaceMods = new();
    private List<ModInfo> _localRimWorldMods = new();
    private List<ModInfo> _workshopMods = new();
    private ModInfo? _currentMod;
    private ModScanResult? _scanResult;
    private DefRecord? _selectedDef;
    private ResolvedTextureFile? _overrideTexture;
    private CancellationTokenSource? _scanCts;
    private bool _suppressUiEvents;

    private sealed class DefListItemVm
    {
        public required DefRecord Def { get; init; }
        public string PrimaryTitle => string.IsNullOrWhiteSpace(Def.Label) ? (Def.DefName ?? "(unnamed)") : Def.Label;
        public string Subtitle => $"{Def.DefType} · {Def.DefName}";
        public string ErrorBadge => Def.ErrorCount > 0 ? $"❌{Def.ErrorCount}" : string.Empty;
        public string WarnBadge => Def.WarningCount > 0 ? $"⚠️{Def.WarningCount}" : string.Empty;
    }

    private sealed class DiagItemVm
    {
        public required DiagnosticItem Item { get; init; }
        public string DisplayText
        {
            get
            {
                var prefix = Item.Severity switch
                {
                    DiagnosticSeverity.Error => "❌",
                    DiagnosticSeverity.Warning => "⚠️",
                    _ => "ℹ️"
                };
                var defTag = string.IsNullOrWhiteSpace(Item.DefName) ? "" : $" [{Item.DefName}]";
                return $"{prefix} [{Item.Category}]{defTag} {Item.Message}";
            }
        }

        public Brush SeverityBrush => Item.Severity switch
        {
            DiagnosticSeverity.Error => new SolidColorBrush(Color.FromRgb(248, 113, 113)),
            DiagnosticSeverity.Warning => new SolidColorBrush(Color.FromRgb(251, 191, 36)),
            _ => new SolidColorBrush(Color.FromRgb(96, 165, 250))
        };
    }

    private sealed class TextureItemVm
    {
        public required ResolvedTextureFile Texture { get; init; }
        public string Summary
        {
            get
            {
                var status = Texture.Exists ? "✅" : "❌";
                var m = Texture.Metrics;
                var info = m is { HasVisiblePixels: true }
                    ? $" ({m.PixelWidth}×{m.PixelHeight}, 占比 {m.FillW:P0}×{m.FillH:P0})"
                    : "";
                return $"{status} [{Texture.LogicalKey}] {Texture.RelativeTexPath}{info}";
            }
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        _scanner = new ModScanner(_imageReader);
        _settings = AppSettingsStore.Load();
        PreviewCanvas.Initialize(_imageReader);
        PreviewCanvas.SpriteDragged += OnPreviewSpriteDragged;
        PreviewCanvas.SpriteWheelScaled += OnPreviewSpriteWheelScaled;

        Loaded += OnWindowLoaded;
    }

    private void OnPreviewSpriteDragged(double dxTile, double dzTile)
    {
        if (_selectedDef == null) return;
        Slider3.Value = Math.Clamp(Slider3.Value + dxTile, Slider3.Minimum, Slider3.Maximum);
        Slider4.Value = Math.Clamp(Slider4.Value + dzTile, Slider4.Minimum, Slider4.Maximum);
    }

    private void OnPreviewSpriteWheelScaled(double factor, bool isShift)
    {
        if (_selectedDef == null) return;
        if (GetActiveEditMode() == PreviewEditMode.HeldWeapon && isShift)
        {
            double deltaDeg = factor > 1.0 ? 5.0 : -5.0;
            Slider3.Value = Math.Clamp(Slider3.Value + deltaDeg, Slider3.Minimum, Slider3.Maximum);
            return;
        }

        Slider1.Value = Math.Clamp(Slider1.Value * factor, Slider1.Minimum, Slider1.Maximum);
        if (Slider2Row.Visibility == Visibility.Visible)
            Slider2.Value = Math.Clamp(Slider2.Value * factor, Slider2.Minimum, Slider2.Maximum);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        // Auto-detect RimWorld install on first launch if not configured
        if (string.IsNullOrWhiteSpace(_settings.RimWorldInstallPath))
        {
            var detected = SteamRimWorldLocator.AutoDetect();
            if (detected != null)
            {
                _settings.RimWorldInstallPath = detected.RootPath;
                AppSettingsStore.Save(_settings);
            }
        }

        RefreshBackdropPresetCombo();
        UpdateContextStatusBanner();

        _ = RefreshAllModSourcesAsync(autoSelectFirst: true);
    }

    private async Task RefreshAllModSourcesAsync(bool autoSelectFirst)
    {
        ScanProgressText.Text = "正在自动扫描开发目录、游戏本地 Mods 与 Steam 创意工坊...";

        var workspacePath = _settings.LastModOrWorkspacePath;
        var rwPath = _settings.RimWorldInstallPath;

        var (wsMods, localMods, wsShopMods) = await Task.Run(() =>
        {
            var ws = !string.IsNullOrWhiteSpace(workspacePath) && Directory.Exists(workspacePath)
                ? ModMetadataReader.DiscoverModsInParentDirectory(workspacePath, "开发")
                : new List<ModInfo>();

            var inst = SteamRimWorldLocator.InspectInstallation(rwPath);
            var local = !string.IsNullOrWhiteSpace(inst?.ModsPath)
                ? ModMetadataReader.DiscoverModsInParentDirectory(inst.ModsPath, "本地")
                : new List<ModInfo>();

            var shop = !string.IsNullOrWhiteSpace(inst?.WorkshopPath)
                ? ModMetadataReader.DiscoverModsInParentDirectory(inst.WorkshopPath, "工坊")
                : new List<ModInfo>();

            return (ws, local, shop);
        });

        _workspaceMods = wsMods;
        _localRimWorldMods = localMods;
        _workshopMods = wsShopMods;

        // Deduplicate by normalized RootPath (priority: 开发 > 本地 > 工坊)
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _allCatalogMods = new List<ModInfo>();
        foreach (var m in _workspaceMods.Concat(_localRimWorldMods).Concat(_workshopMods))
        {
            if (seen.Add(m.RootPath))
                _allCatalogMods.Add(m);
        }

        // Update source dropdown labels with counts
        if (ModSourceCombo.Items.Count >= 4)
        {
            ((ComboBoxItem)ModSourceCombo.Items[0]).Content = $"全部来源 ({_allCatalogMods.Count})";
            ((ComboBoxItem)ModSourceCombo.Items[1]).Content = $"Steam 创意工坊 ({_workshopMods.Count})";
            ((ComboBoxItem)ModSourceCombo.Items[2]).Content = $"游戏本地 Mods ({_localRimWorldMods.Count})";
            ((ComboBoxItem)ModSourceCombo.Items[3]).Content = $"开发工作区 ({_workspaceMods.Count})";
        }

        ApplyModCatalogFilter(autoSelectFirst);
        ScanProgressText.Text = $"已索引 {_allCatalogMods.Count} 个 Mod（开发 {_workspaceMods.Count} | 本地 {_localRimWorldMods.Count} | 工坊 {_workshopMods.Count}），可在上方搜 Mod 名或工坊 ID 切换";
    }

    private void OnModSourceOrSearchChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        ApplyModCatalogFilter(autoSelectFirst: false);
    }

    private void OnModSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ModSelectorCombo.Items.Count > 0)
        {
            ModSelectorCombo.SelectedIndex = 0;
            if (ModSelectorCombo.SelectedItem is ModInfo m)
                SelectMod(m);
        }
    }

    private void ApplyModCatalogFilter(bool autoSelectFirst)
    {
        if (ModSelectorCombo == null) return;

        var sourceTag = (ModSourceCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var q = ModSearchBox?.Text?.Trim() ?? string.Empty;

        IEnumerable<ModInfo> pool = sourceTag switch
        {
            "工坊" => _workshopMods,
            "本地" => _localRimWorldMods,
            "开发" => _workspaceMods,
            _ => _allCatalogMods
        };

        if (!string.IsNullOrEmpty(q))
        {
            pool = pool.Where(m =>
                m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.PackageId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (m.WorkshopId?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var list = pool.ToList();

        _suppressUiEvents = true;
        ModSelectorCombo.ItemsSource = list;
        if (_currentMod != null)
        {
            var existing = list.FirstOrDefault(m => m.RootPath.Equals(_currentMod.RootPath, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                ModSelectorCombo.SelectedItem = existing;
            else if (autoSelectFirst && list.Count > 0)
                ModSelectorCombo.SelectedIndex = 0;
        }
        else if (autoSelectFirst && list.Count > 0)
        {
            ModSelectorCombo.SelectedIndex = 0;
        }
        _suppressUiEvents = false;

        if (autoSelectFirst && _currentMod == null && ModSelectorCombo.SelectedItem is ModInfo first)
        {
            SelectMod(first);
        }
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            var target = Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0]);
            if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target))
            {
                LoadModOrWorkspace(target);
            }
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            OnRescan(sender, e);
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择单个 RimWorld Mod 文件夹，或包含多个 Mod 的父目录"
        };
        if (dlg.ShowDialog() == true)
        {
            LoadModOrWorkspace(dlg.FolderName);
        }
    }

    private void LoadModOrWorkspace(string folderPath)
    {
        var mods = ModMetadataReader.DiscoverModsInParentDirectory(folderPath, "开发");
        if (mods.Count == 0)
        {
            MessageBox.Show($"在 '{folderPath}' 中未找到包含 About/About.xml 的 RimWorld Mod。", "未发现 Mod",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _settings.LastModOrWorkspacePath = folderPath;
        AppSettingsStore.Save(_settings);

        _ = RefreshAllModSourcesAsync(autoSelectFirst: false).ContinueWith(_ =>
        {
            Dispatcher.Invoke(() =>
            {
                SelectMod(mods[0]);
                ApplyModCatalogFilter(autoSelectFirst: false);
            });
        });
    }

    private void OnModSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (ModSelectorCombo.SelectedItem is ModInfo mod)
            SelectMod(mod);
    }

    private void SelectMod(ModInfo mod)
    {
        // Load full metadata (including LoadFolders.xml and Dependencies) on demand
        var fullMod = ModMetadataReader.ReadModInfo(mod.RootPath);
        fullMod.SourceKind = mod.SourceKind;
        fullMod.WorkshopId = mod.WorkshopId;
        _currentMod = fullMod;
        mod = fullMod;
        _suppressUiEvents = true;

        var versions = mod.LoadFolders.Keys
            .Concat(mod.SupportedVersions.Select(ModMetadataReader.NormalizeVersionKey))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(v => v)
            .ToList();
        if (versions.Count == 0) versions.Add("1.7");

        VersionCombo.ItemsSource = versions;
        var defVer = ModMetadataReader.PickDefaultVersion(mod);
        VersionCombo.SelectedItem = versions.FirstOrDefault(v => v.Equals(defVer, StringComparison.OrdinalIgnoreCase)) ?? versions[0];

        RebuildConditionalLoadFolderCheckboxes();
        _suppressUiEvents = false;

        _ = RunScanAsync();
    }

    private void RebuildConditionalLoadFolderCheckboxes()
    {
        LoadFoldersCondPanel.Children.Clear();
        if (_currentMod == null) return;
        var ver = VersionCombo.SelectedItem?.ToString() ?? "1.7";
        var condIds = ModMetadataReader.GetAvailableConditionalModIds(_currentMod, ver);

        foreach (var id in condIds)
        {
            var shortName = id.Contains('.') ? id[(id.LastIndexOf('.') + 1)..] : id;
            var cb = new CheckBox
            {
                Content = shortName,
                Tag = id,
                ToolTip = $"启用 LoadFolders.xml 条件目录: IfModActive=\"{id}\"",
                IsChecked = id.StartsWith("Ludeon.RimWorld.", StringComparison.OrdinalIgnoreCase),
                Margin = new Thickness(0, 0, 10, 0),
                FontSize = 11.5
            };
            cb.Checked += (_, _) => { if (!_suppressUiEvents) _ = RunScanAsync(); };
            cb.Unchecked += (_, _) => { if (!_suppressUiEvents) _ = RunScanAsync(); };
            LoadFoldersCondPanel.Children.Add(cb);
        }
    }

    private void OnVersionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        RebuildConditionalLoadFolderCheckboxes();
        _ = RunScanAsync();
    }

    private void OnRescan(object sender, RoutedEventArgs e)
    {
        _imageReader.ClearCaches();
        _ = RunScanAsync();
    }

    private async Task RunScanAsync()
    {
        if (_currentMod == null) return;

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        ScanProgressText.Text = $"正在扫描 {_currentMod.Name} ...";

        var activeConds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in LoadFoldersCondPanel.Children)
        {
            if (child is CheckBox cb && cb.IsChecked == true && cb.Tag is string pkgId)
                activeConds.Add(pkgId);
        }

        var options = new ScanOptions
        {
            ModRootPath = _currentMod.RootPath,
            SelectedVersion = VersionCombo.SelectedItem?.ToString(),
            ActiveConditionModIds = activeConds,
            RimWorldInstallPath = _settings.RimWorldInstallPath,
            ExtractedVanillaTexturesPath = _settings.ExtractedVanillaTexturesPath,
            WorkspaceModsParentPath = Directory.GetParent(_currentMod.RootPath)?.FullName,
            TargetLanguageKey = _settings.TargetLanguageKey,
            ScaleSettings = _settings.ScaleAudit
        };

        try
        {
            var sw = Stopwatch.StartNew();
            var result = await _scanner.ScanAsync(options, ct);
            sw.Stop();
            if (ct.IsCancellationRequested) return;

            _scanResult = result;
            ApplyScanResultToUi(result, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ScanProgressText.Text = $"扫描失败: {ex.Message}";
        }
    }

    private void ApplyScanResultToUi(ModScanResult result, long elapsedMs)
    {
        ContextStatusText.Text = result.ContextSummary;
        ErrCountText.Text = result.ErrorCount.ToString();
        WarnCountText.Text = result.WarningCount.ToString();
        DefCountText.Text = result.Defs.Count.ToString();
        TexCountText.Text = result.TotalModTextureFiles.ToString();
        ScanProgressText.Text = $"扫描完成 ({elapsedMs} ms) · 生效层级: {string.Join(" → ", result.ActiveLayerPaths)}";

        OrphanTexList.ItemsSource = result.OrphanTexturePaths;
        RefreshDefList();
        RefreshGlobalDiagnostics();
    }

    private void OnSearchOrFilterChanged(object sender, RoutedEventArgs e) => RefreshDefList();

    private void RefreshDefList()
    {
        if (_scanResult == null || DefListBox == null) return;
        var q = SearchBox.Text?.Trim() ?? string.Empty;
        var catTag = (CategoryFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";

        var items = _scanResult.Defs
            .Where(d =>
            {
                bool catMatch = catTag switch
                {
                    "Issues" => d.ErrorCount > 0 || d.WarningCount > 0,
                    "Weapon" => d.Category == DefCategory.Weapon,
                    "Apparel" => d.Category == DefCategory.Apparel,
                    "Item" => d.Category == DefCategory.Item,
                    "BuildingPlant" => d.Category is DefCategory.Building or DefCategory.Plant,
                    "Recipe" => d.Category == DefCategory.Recipe,
                    "Other" => d.Category is DefCategory.Other or DefCategory.Hediff or DefCategory.PawnKind,
                    _ => true
                };
                if (!catMatch) return false;
                if (string.IsNullOrEmpty(q)) return true;

                return (d.DefName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                    || d.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || d.DefType.Contains(q, StringComparison.OrdinalIgnoreCase);
            })
            .Select(d => new DefListItemVm { Def = d })
            .ToList();

        DefListBox.ItemsSource = items;
        if (items.Count > 0 && DefListBox.SelectedItem == null)
            DefListBox.SelectedIndex = 0;
    }

    private void OnGlobalDiagFilterChanged(object sender, RoutedEventArgs e) => RefreshGlobalDiagnostics();

    private void RefreshGlobalDiagnostics()
    {
        if (_scanResult == null || GlobalDiagList == null) return;
        bool showErr = DiagShowErr.IsChecked == true;
        bool showWarn = DiagShowWarn.IsChecked == true;
        bool showInfo = DiagShowInfo.IsChecked == true;

        var filtered = _scanResult.Diagnostics
            .Where(d => (d.Severity == DiagnosticSeverity.Error && showErr)
                     || (d.Severity == DiagnosticSeverity.Warning && showWarn)
                     || (d.Severity == DiagnosticSeverity.Info && showInfo))
            .OrderByDescending(d => d.Severity)
            .Select(d => new DiagItemVm { Item = d })
            .ToList();

        GlobalDiagList.ItemsSource = filtered;
    }

    private void OnGlobalDiagDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GlobalDiagList.SelectedItem is DiagItemVm vm && !string.IsNullOrWhiteSpace(vm.Item.DefName) && _scanResult != null)
        {
            var target = _scanResult.Defs.FirstOrDefault(d => string.Equals(d.DefName, vm.Item.DefName, StringComparison.OrdinalIgnoreCase));
            if (target != null)
                SelectDefInList(target);
        }
    }

    private void SelectDefInList(DefRecord def)
    {
        if (DefListBox.ItemsSource is IEnumerable<DefListItemVm> list)
        {
            var match = list.FirstOrDefault(x => ReferenceEquals(x.Def, def));
            if (match != null)
            {
                DefListBox.SelectedItem = match;
                DefListBox.ScrollIntoView(match);
                return;
            }
        }
        DisplayDef(def);
    }

    private void OnDefSelected(object sender, SelectionChangedEventArgs e)
    {
        if (DefListBox.SelectedItem is DefListItemVm vm)
            DisplayDef(vm.Def);
    }

    private void DisplayDef(DefRecord def)
    {
        _selectedDef = def;
        _overrideTexture = null;

        DetailTitleText.Text = string.IsNullOrWhiteSpace(def.Label) ? (def.DefName ?? "(unnamed)") : $"{def.Label}  ({def.DefName})";
        DetailSubText.Text = $"{def.DefType} · 分类: {def.Category} · 层级: {def.SourceLayer} · 文件: {Path.GetFileName(def.SourceFile)}:{def.SourceLine}";
        InheritanceText.Text = "继承链：" + string.Join("  →  ", def.InheritanceChain);

        DefDiagList.ItemsSource = def.Diagnostics.Count > 0
            ? def.Diagnostics.Select(d => new DiagItemVm { Item = d }).ToList()
            : new List<DiagItemVm>
            {
                new() { Item = new DiagnosticItem(DiagnosticSeverity.Info, "OK", "PASS", "✅ 当前 Def 未检出错误或警告") }
            };

        DefTextureList.ItemsSource = def.ResolvedTextures.Select(t => new TextureItemVm { Texture = t }).ToList();

        var sb = new StringBuilder();
        if (def.Translations.Count > 0)
        {
            sb.AppendLine("【已覆盖翻译】");
            foreach (var kv in def.Translations)
                sb.AppendLine($"  • {kv.Key}: {kv.Value}");
        }
        else
        {
            sb.AppendLine("【已覆盖翻译】无");
        }

        sb.AppendLine();
        if (def.References.Count > 0)
        {
            sb.AppendLine("【跨 Def 引用】");
            foreach (var r in def.References)
            {
                var icon = r.IsResolved ? "✅" : "❌";
                sb.AppendLine($"  {icon} {r.FieldName} → {r.TargetDefName} ({r.ResolutionSource})");
            }
        }
        else
        {
            sb.AppendLine("【跨 Def 引用】无");
        }

        RefsAndTransText.Text = sb.ToString().TrimEnd();
        RawXmlBox.Text = def.RawXml;

        // Auto-select best preview mode for apparel
        _suppressUiEvents = true;
        if (def.Apparel != null && !string.IsNullOrWhiteSpace(def.Apparel.WornGraphicPath))
            ModePawnRadio.IsChecked = true;
        else
            ModeGridRadio.IsChecked = true;
        _suppressUiEvents = false;

        ResetTweakSlidersToDef();
        UpdatePreview();
    }

    private void OnDefTextureSelected(object sender, SelectionChangedEventArgs e)
    {
        if (DefTextureList.SelectedItem is TextureItemVm vm)
        {
            _overrideTexture = vm.Texture;
            UpdatePreview();
        }
    }

    private void OnPreviewControlChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        GridOptionsPanel.Visibility = ModeGridRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PawnOptionsPanel.Visibility = ModePawnRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ConfigureTweakSlidersForCurrentMode();
        UpdatePreview();
    }

    private void OnTweakSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        UpdateSliderValueLabels();
        UpdatePreview();
    }

    private void OnResetTweak(object sender, RoutedEventArgs e)
    {
        ResetTweakSlidersToDef();
        UpdatePreview();
    }

    private PreviewEditMode GetActiveEditMode()
    {
        if (ModePawnRadio.IsChecked == true && _selectedDef != null)
        {
            if (_selectedDef.Apparel != null) return PreviewEditMode.WornApparel;
            if (_selectedDef.Category == DefCategory.Weapon) return PreviewEditMode.HeldWeapon;
        }
        return PreviewEditMode.GroundGraphic;
    }

    private void ResetTweakSlidersToDef()
    {
        _suppressUiEvents = true;
        GridOptionsPanel.Visibility = ModeGridRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PawnOptionsPanel.Visibility = ModePawnRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ConfigureTweakSlidersForCurrentMode();
        _suppressUiEvents = false;
    }

    private void ConfigureTweakSlidersForCurrentMode()
    {
        if (_selectedDef == null) return;
        var mode = GetActiveEditMode();

        if (mode == PreviewEditMode.WornApparel)
        {
            var dir = GetSelectedDirection();
            var dd = _selectedDef.Apparel?.DrawData;
            var dirData = dir switch
            {
                "north" => dd?.DataNorth,
                "east" => dd?.DataEast,
                "west" => dd?.DataWest,
                _ => dd?.DataSouth
            };

            TweakModeHintText.Text = $"实时试调（只读）— apparel.drawData ({dir})";
            Slider1Label.Text = "穿戴缩放";
            Slider1.Minimum = 0.5; Slider1.Maximum = 2.0; Slider1.Value = dirData?.Scale ?? dd?.DefaultScale ?? 1.0;
            Slider2Row.Visibility = Visibility.Collapsed;
            Slider3Label.Text = "偏移 X";
            Slider3.Minimum = -0.6; Slider3.Maximum = 0.6; Slider3.Value = dirData?.Offset.X ?? 0.0;
            Slider4Label.Text = "偏移 Z";
            Slider4.Minimum = -0.6; Slider4.Maximum = 0.6; Slider4.Value = dirData?.Offset.Z ?? 0.0;
        }
        else if (mode == PreviewEditMode.HeldWeapon)
        {
            TweakModeHintText.Text = "实时试调（只读）— 持握武器 drawSize & equippedAngleOffset";
            Slider1Label.Text = "武器缩放";
            Slider1.Minimum = 0.3; Slider1.Maximum = 2.5; Slider1.Value = _selectedDef.Graphic?.DrawSize.X ?? 1.0;
            Slider2Row.Visibility = Visibility.Collapsed;
            Slider3Label.Text = "持握角度";
            Slider3.Minimum = -180; Slider3.Maximum = 180; Slider3.Value = _selectedDef.EquippedAngleOffset;
            Slider4Label.Text = "持握距离";
            Slider4.Minimum = -0.5; Slider4.Maximum = 0.5; Slider4.Value = _selectedDef.EquippedDistanceOffset;
        }
        else
        {
            TweakModeHintText.Text = ModeUiRadio.IsChecked == true
                ? "实时试调（只读）— uiIconScale"
                : "实时试调（只读）— graphicData.drawSize & 3D drawOffset (x, 0, z)";
            Slider1Label.Text = ModeUiRadio.IsChecked == true ? "UI 缩放" : "drawSize X";
            Slider1.Minimum = 0.2; Slider1.Maximum = 3.0;
            Slider1.Value = ModeUiRadio.IsChecked == true
                ? _selectedDef.UiIconScale
                : (_selectedDef.Graphic?.DrawSize.X ?? 1.0);
            Slider2Row.Visibility = ModeUiRadio.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
            Slider2Label.Text = "drawSize Y";
            Slider2.Minimum = 0.2; Slider2.Maximum = 3.0; Slider2.Value = _selectedDef.Graphic?.DrawSize.Y ?? 1.0;
            Slider3Label.Text = "偏移 X";
            Slider3.Minimum = -1.0; Slider3.Maximum = 1.0; Slider3.Value = _selectedDef.Graphic?.DrawOffset.X ?? 0.0;
            Slider4Label.Text = "偏移 Z";
            Slider4.Minimum = -1.0; Slider4.Maximum = 1.0; Slider4.Value = _selectedDef.Graphic?.DrawOffset.Z ?? 0.0;
        }

        UpdateSliderValueLabels();
    }

    private void UpdateSliderValueLabels()
    {
        Slider1Val.Text = Slider1.Value.ToString("0.00");
        Slider2Val.Text = Slider2.Value.ToString("0.00");
        Slider3Val.Text = GetActiveEditMode() == PreviewEditMode.HeldWeapon
            ? $"{Slider3.Value:0}°"
            : Slider3.Value.ToString("0.00");
        Slider4Val.Text = Slider4.Value.ToString("0.00");
    }

    private void UpdatePreview()
    {
        if (_selectedDef == null) return;

        var viewMode = ModePawnRadio.IsChecked == true
            ? PreviewViewMode.PawnOverlay
            : ModeUiRadio.IsChecked == true
                ? PreviewViewMode.UiIcon
                : PreviewViewMode.SingleGrid;

        var editMode = GetActiveEditMode();
        var req = new PreviewRenderRequest
        {
            ViewMode = viewMode,
            Def = _selectedDef,
            OverrideTexture = _overrideTexture,
            Direction = GetSelectedDirection(),
            BodyType = GetSelectedBodyType(),
            ShowReferencePawnInGrid = ShowRefPawnCheck.IsChecked == true,
            ShowAlphaBBox = ShowAlphaBoxCheck.IsChecked == true,
            BackdropOpacity = BackdropOpacitySlider.Value,
            ForegroundOpacity = ForegroundOpacitySlider.Value,
            AlienPreset = GetSelectedAlienPreset(),
            ExtractedVanillaTexturesPath = _settings.ExtractedVanillaTexturesPath
        };

        if (editMode == PreviewEditMode.WornApparel)
        {
            req.WornScale = Slider1.Value;
            req.WornOffset = new Vec3(Slider3.Value, 0, Slider4.Value);
        }
        else if (editMode == PreviewEditMode.HeldWeapon)
        {
            req.DrawSize = new Vec2(Slider1.Value, Slider1.Value);
            req.EquippedAngleOffset = Slider3.Value;
            req.EquippedDistanceOffset = Slider4.Value;
        }
        else if (viewMode == PreviewViewMode.UiIcon)
        {
            req.UiIconScale = Slider1.Value;
        }
        else
        {
            req.DrawSize = new Vec2(Slider1.Value, Slider2.Value);
            req.DrawOffset = new Vec3(Slider3.Value, 0, Slider4.Value);
            req.UiIconScale = _selectedDef.UiIconScale;
        }

        PreviewCanvas.Render(req);

        // Update metrics summary
        var primaryTex = _overrideTexture ?? _selectedDef.ResolvedTextures.FirstOrDefault(t => t.Exists);
        if (primaryTex?.Metrics is { HasVisiblePixels: true } m)
        {
            double effW = req.DrawSize.X * m.FillW;
            double effH = req.DrawSize.Y * m.FillH;
            MetricsSummaryText.Text = $"像素: {m.PixelWidth}×{m.PixelHeight} | 有效占比: {m.FillW:P0}×{m.FillH:P0} | 估算世界尺寸: {effW:0.00}×{effH:0.00} 格 | 偏心: ({m.CenterOffsetX:+0.00;-0.00}, {m.CenterOffsetY:+0.00;-0.00})";
        }
        else
        {
            MetricsSummaryText.Text = "像素：当前 Def 无本地 PNG 贴图数据";
        }
    }

    private void OnCopyXmlSnippet(object sender, RoutedEventArgs e)
    {
        if (_selectedDef == null) return;
        var mode = GetActiveEditMode();
        string snippet = mode switch
        {
            PreviewEditMode.WornApparel => XmlSnippetGenerator.GenerateWornApparelDrawDataSnippet(
                GetSelectedDirection(), Slider1.Value, new Vec3(Slider3.Value, 0, Slider4.Value)),
            PreviewEditMode.HeldWeapon => XmlSnippetGenerator.GenerateHeldWeaponSnippet(
                new Vec2(Slider1.Value, Slider1.Value), Slider3.Value, Slider4.Value),
            _ => XmlSnippetGenerator.GenerateGroundGraphicSnippet(
                ModeUiRadio.IsChecked == true ? (_selectedDef.Graphic?.DrawSize ?? Vec2.One) : new Vec2(Slider1.Value, Slider2.Value),
                new Vec3(Slider3.Value, 0, Slider4.Value),
                ModeUiRadio.IsChecked == true ? Slider1.Value : _selectedDef.UiIconScale)
        };

        Clipboard.SetText(snippet);
        ScanProgressText.Text = "已复制合法 XML 片段到剪贴板！";
    }

    private void OnSaveToModFile(object sender, RoutedEventArgs e)
    {
        if (_selectedDef == null) return;
        var mode = GetActiveEditMode();
        if (_settings.ConfirmBeforeXmlWrite)
        {
            var confirm = MessageBox.Show(
                $"确认将「{_selectedDef.DefName}」的当前参数直接写入原 Mod 文件？\n\n{_selectedDef.SourceFile}\n\n（可在 ⚙️ 总设置中调整备份与确认选项）",
                "确认写入原 Mod XML",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        var res = mode switch
        {
            PreviewEditMode.WornApparel => RimLens.Core.Xml.DefXmlWriter.SaveWornApparelDrawData(
                _selectedDef, GetSelectedDirection(), Slider1.Value, new Vec3(Slider3.Value, 0, Slider4.Value), _settings.CreateXmlBackup),
            PreviewEditMode.HeldWeapon => RimLens.Core.Xml.DefXmlWriter.SaveHeldWeaponTransform(
                _selectedDef, new Vec2(Slider1.Value, Slider1.Value), Slider3.Value, Slider4.Value, _settings.CreateXmlBackup),
            _ => RimLens.Core.Xml.DefXmlWriter.SaveGroundGraphicTransform(
                _selectedDef,
                ModeUiRadio.IsChecked == true ? (_selectedDef.Graphic?.DrawSize ?? Vec2.One) : new Vec2(Slider1.Value, Slider2.Value),
                new Vec3(Slider3.Value, 0, Slider4.Value),
                ModeUiRadio.IsChecked == true ? Slider1.Value : _selectedDef.UiIconScale,
                _settings.CreateXmlBackup)
        };

        if (res.Success)
        {
            ScanProgressText.Text = $"💾 {res.Message}";
            MessageBox.Show($"{res.Message}\n\n备份：{res.BackupPath ?? "已存在"}", "写入成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(res.Message, "写入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnOpenDefXmlFile(object sender, RoutedEventArgs e)
    {
        if (_selectedDef != null && File.Exists(_selectedDef.SourceFile))
        {
            Process.Start(new ProcessStartInfo(_selectedDef.SourceFile) { UseShellExecute = true });
        }
    }

    private void OnOpenDefTexFolder(object sender, RoutedEventArgs e)
    {
        var tex = _overrideTexture ?? _selectedDef?.ResolvedTextures.FirstOrDefault(t => t.Exists);
        var dir = tex?.FullFilePath != null ? Path.GetDirectoryName(tex.FullFilePath) : null;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
    }

    private void OnSelectRimWorldDir(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择环世界安装目录（包含 Data/Core）" };
        if (dlg.ShowDialog() == true)
        {
            var inst = SteamRimWorldLocator.InspectInstallation(dlg.FolderName);
            if (inst == null || !inst.IsValid)
            {
                MessageBox.Show("所选目录中未找到 Data/Core，请确认这是 RimWorld 游戏根目录。", "无效目录",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _settings.RimWorldInstallPath = inst.RootPath;
            AppSettingsStore.Save(_settings);
            UpdateContextStatusBanner();
            _ = RefreshAllModSourcesAsync(autoSelectFirst: _currentMod == null);
            _ = RunScanAsync();
        }
    }

    private void OnClearRimWorldDir(object sender, RoutedEventArgs e)
    {
        _settings.RimWorldInstallPath = null;
        AppSettingsStore.Save(_settings);
        UpdateContextStatusBanner();
        _ = RunScanAsync();
    }

    private void OnSelectExtractedTextures(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择解包后的原版 Textures 目录（可选，取消可清空）" };
        if (dlg.ShowDialog() == true)
        {
            _settings.ExtractedVanillaTexturesPath = dlg.FolderName;
            AppSettingsStore.Save(_settings);
            UpdatePreview();
            _ = RunScanAsync();
        }
    }

    private void OnManageAlienPresets(object sender, RoutedEventArgs e)
    {
        var dlg = new AlienPresetDialog(_settings.AlienPresets) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _settings.AlienPresets = dlg.ResultPresets;
            AppSettingsStore.Save(_settings);
            RefreshBackdropPresetCombo();
            UpdatePreview();
        }
    }

    private void RefreshBackdropPresetCombo()
    {
        _suppressUiEvents = true;
        var items = new List<object> { "内置原版比例底图（默认）" };
        items.AddRange(_settings.AlienPresets);
        BackdropPresetCombo.ItemsSource = items;
        BackdropPresetCombo.DisplayMemberPath = string.Empty;
        BackdropPresetCombo.SelectedIndex = 0;
        _suppressUiEvents = false;
    }

    private AlienBackdropPreset? GetSelectedAlienPreset() =>
        BackdropPresetCombo.SelectedItem as AlienBackdropPreset;

    private string GetSelectedDirection() =>
        (DirectionCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "south";

    private string GetSelectedBodyType() =>
        (BodyTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Male";

    private void UpdateContextStatusBanner()
    {
        if (!string.IsNullOrWhiteSpace(_settings.RimWorldInstallPath))
            ContextStatusText.Text = $"游戏目录已配置: {_settings.RimWorldInstallPath}";
        else
            ContextStatusText.Text = "独立模式（未关联游戏目录）";
    }

    private void OnOpenGlobalSettings(object sender, RoutedEventArgs e)
    {
        var dlg = new GlobalSettingsWindow(_settings) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            UpdateContextStatusBanner();
            _ = RefreshAllModSourcesAsync(autoSelectFirst: _currentMod == null);
            _ = RunScanAsync();
        }
    }

    private void OnSwitchToSimpleMode(object sender, RoutedEventArgs e)
    {
        var simple = new SimpleModeWindow();
        Application.Current.MainWindow = simple;
        simple.Show();
        Close();
    }

    private void OnOpenDressUpStudio(object sender, RoutedEventArgs e)
    {
        if (_scanResult == null || _scanResult.Defs.Count == 0)
        {
            MessageBox.Show("请先在上方选择一个 Mod 再打开 RPG 换装室。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var win = new DressUpStudioWindow(
            _scanResult,
            _imageReader,
            _settings,
            RefreshBackdropPresetCombo,
            _selectedDef)
        {
            Owner = this
        };
        win.Show();
    }

    private void OnOpenComparisonWall(object sender, RoutedEventArgs e)
    {
        if (_scanResult == null || _scanResult.Defs.Count == 0)
        {
            MessageBox.Show("请先打开并扫描一个 Mod。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var win = new ComparisonWallWindow(_scanResult.Defs, _imageReader, def => SelectDefInList(def))
        {
            Owner = this
        };
        win.Show();
    }

    private void OnExportReport(object sender, RoutedEventArgs e)
    {
        if (_scanResult == null)
        {
            MessageBox.Show("请先扫描一个 Mod 再导出报告。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "导出 RimLens 体检报告",
            FileName = $"{_scanResult.ModInfo.Name}_RimLens_Report.md",
            Filter = "Markdown 报告 (*.md)|*.md|CSV 表格 (*.csv)|*.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            var content = dlg.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                ? ReportExporter.ToCsv(_scanResult)
                : ReportExporter.ToMarkdown(_scanResult);
            File.WriteAllText(dlg.FileName, content, Encoding.UTF8);
            ScanProgressText.Text = $"体检报告已导出至 {dlg.FileName}";
        }
    }
}
