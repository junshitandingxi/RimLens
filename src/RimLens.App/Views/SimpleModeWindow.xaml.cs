using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using RimLens.App.Services;
using RimLens.Core.Analysis;
using RimLens.Core.Discovery;
using RimLens.Core.Models;

namespace RimLens.App.Views;

public partial class SimpleModeWindow : Window
{
    private sealed class FilterOption(string key, string label)
    {
        public string Key { get; } = key;
        public string Label { get; } = label;
        public override string ToString() => Label;
    }

    private sealed class WardrobeItemVm
    {
        public required DefRecord Def { get; init; }
        public required bool IsWeapon { get; init; }
        public required bool IsHair { get; init; }
        public required List<string> LayerDefNames { get; init; }
        public required List<string> ThingCategories { get; init; }
        public required string ShortLayerLabel { get; init; }
        public required int DefaultDrawOrder { get; init; }
        public BitmapSource? Thumbnail { get; init; }
        public string DisplayTitle => string.IsNullOrWhiteSpace(Def.Label) ? (Def.DefName ?? "(未命名)") : Def.Label;
    }

    private sealed class EquippedLayerState
    {
        public required DefRecord Def { get; init; }
        public required string PrimarySlotId { get; init; }
        public required List<string> CoveredSlotIds { get; init; }
        public required string LayerTag { get; init; }
        public required bool IsWeapon { get; init; }
        public required bool IsHair { get; init; }
        public required bool IsHeadgear { get; init; }
        public bool RenderBehindHead { get; set; }
        public int DrawOrder { get; set; }
        public bool IsVisible { get; set; } = true;
        public double Scale { get; set; } = 1.0;
        public double OffsetX { get; set; }
        public double OffsetZ { get; set; }
        public double AngleDeg { get; set; }
        public BitmapSource? Thumbnail { get; init; }
        public Rect LastHitRect { get; set; }

        public string DisplayTitle => string.IsNullOrWhiteSpace(Def.Label) ? (Def.DefName ?? "(未命名)") : Def.Label;
        public string TransformSummary => IsWeapon
            ? $"{LayerTag} · {Scale:0.00}× · {AngleDeg:0}°"
            : $"{LayerTag} · {Scale:0.00}×";
    }

    private readonly WpfImageMetricsReader _imageReader = new();
    private readonly ModScanner _scanner;
    private readonly AppUserSettings _settings;

    private List<ModInfo> _allCatalogMods = new();
    private List<ModInfo> _workspaceMods = new();
    private List<ModInfo> _localRimWorldMods = new();
    private List<ModInfo> _workshopMods = new();
    private readonly List<ModScanResult> _loadedModResults = new();
    private ModInfo? _currentMod;
    private ModScanResult? _scanResult;
    private CancellationTokenSource? _scanCts;
    private bool _suppressUiEvents;

    private readonly List<WardrobeItemVm> _allWardrobeItems = new();
    private readonly List<WardrobeItemVm> _allAnimalItems = new();
    private readonly List<WardrobeItemVm> _allMechItems = new();
    private DynamicRpgSlotLayout _rpgLayout = new();
    private readonly ObservableCollection<EquippedLayerState> _wornLayers = new();
    private List<EquippedLayerState>? _savedOutfitSnapshot;
    private EquippedLayerState? _selectedLayer;

    private string _entityMode = "Human"; // Human / Animal / Mech
    private DefRecord? _activeCreature;
    private int _activeLifeStageIndex;
    private double _creatureDrawSize = 1.5;
    private bool _creatureSelected;
    private Rect _creatureHitRect = Rect.Empty;

    private static readonly string[] DirCycle = ["south", "west", "north", "east"];
    private string _direction = "south";
    private double _lastPxPerTile = 165.0;
    private bool _isDraggingOnCanvas;
    private Point _dragStartPoint;
    private double _dragStartOffsetX;
    private double _dragStartOffsetZ;

    private Point _wardrobeDragStart;
    private WardrobeItemVm? _wardrobeDragItem;
    private bool _wardrobeDragged;

    public SimpleModeWindow()
    {
        InitializeComponent();
        _scanner = new ModScanner(_imageReader);
        _settings = AppSettingsStore.Load();
        WornLayersListBox.ItemsSource = _wornLayers;

        SizeChanged += (_, _) => RedrawStage();
        Loaded += OnWindowLoaded;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_settings.RimWorldInstallPath))
        {
            var detected = SteamRimWorldLocator.AutoDetect();
            if (detected != null)
            {
                _settings.RimWorldInstallPath = detected.RootPath;
                AppSettingsStore.Save(_settings);
            }
        }

        ApplyUserSettingsToUi();
        _ = RefreshAllModSourcesAsync(autoSelectFirst: true);
    }

    private void ApplyUserSettingsToUi()
    {
        _suppressUiEvents = true;
        ShowRulerCheck.IsChecked = _settings.DefaultShowRuler;
        ShowBaselineCheck.IsChecked = _settings.DefaultShowBaseline;
        SmartReplaceCheck.IsChecked = _settings.DefaultSmartReplace;
        EquipOpacitySlider.Value = Math.Clamp(_settings.DefaultEquipOpacity, 0.25, 1.0);
        _suppressUiEvents = false;
    }

    private void OnOpenGlobalSettings(object sender, RoutedEventArgs e)
    {
        var prevRw = _settings.RimWorldInstallPath;
        var prevWs = _settings.LastModOrWorkspacePath;
        var dlg = new GlobalSettingsWindow(_settings) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            ApplyUserSettingsToUi();
            if (_scanResult != null) PopulateBodyTypesAndBackdrops(_scanResult);
            RedrawStage();
            if (!string.Equals(prevRw, _settings.RimWorldInstallPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(prevWs, _settings.LastModOrWorkspacePath, StringComparison.OrdinalIgnoreCase))
            {
                _ = RefreshAllModSourcesAsync(autoSelectFirst: false);
            }
        }
    }

    private void OnSwitchToProMode(object sender, RoutedEventArgs e)
    {
        var pro = new MainWindow();
        Application.Current.MainWindow = pro;
        pro.Show();
        Close();
    }

    private void OnOpenTextureWall(object sender, RoutedEventArgs e)
    {
        if (_scanResult == null || _scanResult.Defs.Count == 0)
        {
            MessageBox.Show("请先在顶部选一个 Mod。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var win = new ComparisonWallWindow(_scanResult.Defs, _imageReader) { Owner = this };
        win.Show();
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
            var target = Directory.Exists(paths[0]) ? paths[0] : System.IO.Path.GetDirectoryName(paths[0]);
            if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target))
                LoadFolder(target);
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择 Mod 文件夹或开发目录" };
        if (dlg.ShowDialog() == true)
            LoadFolder(dlg.FolderName);
    }

    private void LoadFolder(string folderPath)
    {
        var mods = ModMetadataReader.DiscoverModsInParentDirectory(folderPath, "开发");
        if (mods.Count == 0)
        {
            MessageBox.Show("该文件夹里没有找到环世界 Mod。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _settings.LastModOrWorkspacePath = folderPath;
        AppSettingsStore.Save(_settings);

        _ = RefreshAllModSourcesAsync(autoSelectFirst: false).ContinueWith(_ =>
        {
            Dispatcher.Invoke(() =>
            {
                SelectAndScanMod(mods[0]);
                ApplyModCatalogFilter(autoSelectFirst: false);
            });
        });
    }

    private async Task RefreshAllModSourcesAsync(bool autoSelectFirst)
    {
        StatusPillText.Text = "正在发现 Mod...";
        var wsPath = _settings.LastModOrWorkspacePath;
        var rwPath = _settings.RimWorldInstallPath;

        var (ws, local, shop) = await Task.Run(() =>
        {
            var w = !string.IsNullOrWhiteSpace(wsPath) && Directory.Exists(wsPath)
                ? ModMetadataReader.DiscoverModsInParentDirectory(wsPath, "开发")
                : new List<ModInfo>();
            var inst = SteamRimWorldLocator.InspectInstallation(rwPath);
            var l = !string.IsNullOrWhiteSpace(inst?.ModsPath)
                ? ModMetadataReader.DiscoverModsInParentDirectory(inst.ModsPath, "本地")
                : new List<ModInfo>();
            var s = !string.IsNullOrWhiteSpace(inst?.WorkshopPath)
                ? ModMetadataReader.DiscoverModsInParentDirectory(inst.WorkshopPath, "工坊")
                : new List<ModInfo>();
            return (w, l, s);
        });

        _workspaceMods = ws;
        _localRimWorldMods = local;
        _workshopMods = shop;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _allCatalogMods = new List<ModInfo>();
        foreach (var m in _workspaceMods.Concat(_localRimWorldMods).Concat(_workshopMods))
        {
            if (seen.Add(m.RootPath))
                _allCatalogMods.Add(m);
        }

        if (ModSourceCombo.Items.Count >= 4)
        {
            ((ComboBoxItem)ModSourceCombo.Items[0]).Content = $"全部 Mod ({_allCatalogMods.Count})";
            ((ComboBoxItem)ModSourceCombo.Items[1]).Content = $"Steam 创意工坊 ({_workshopMods.Count})";
            ((ComboBoxItem)ModSourceCombo.Items[2]).Content = $"游戏本地 ({_localRimWorldMods.Count})";
            ((ComboBoxItem)ModSourceCombo.Items[3]).Content = $"开发目录 ({_workspaceMods.Count})";
        }

        ApplyModCatalogFilter(autoSelectFirst);
        StatusPillText.Text = $"已就绪 · 共 {_allCatalogMods.Count} 个 Mod";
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
                SelectAndScanMod(m);
        }
    }

    private void ApplyModCatalogFilter(bool autoSelectFirst)
    {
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
                (m.WorkshopId?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var list = pool.ToList();
        _suppressUiEvents = true;
        ModSelectorCombo.ItemsSource = list;
        if (_currentMod != null)
        {
            var existing = list.FirstOrDefault(m => m.RootPath.Equals(_currentMod.RootPath, StringComparison.OrdinalIgnoreCase));
            if (existing != null) ModSelectorCombo.SelectedItem = existing;
            else if (autoSelectFirst && list.Count > 0) ModSelectorCombo.SelectedIndex = 0;
        }
        else if (autoSelectFirst && list.Count > 0)
        {
            ModSelectorCombo.SelectedIndex = 0;
        }
        _suppressUiEvents = false;

        if (autoSelectFirst && _currentMod == null && ModSelectorCombo.SelectedItem is ModInfo first)
            SelectAndScanMod(first);
    }

    private void OnModSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (ModSelectorCombo.SelectedItem is ModInfo m)
        {
            // If only 0 or 1 mod is loaded, switching dropdown replaces it; if user already stacked 2+ mods,
            // dropdown only previews selection until they click "+ 叠加 Mod" (avoiding accidentally wiping their multi-mod session!)
            if (_loadedModResults.Count <= 1)
                SelectAndScanMod(m, appendToSession: false);
            else
                StatusPillText.Text = $"已选「{m.Name}」，点 [+ 叠加 Mod] 即可加入当前多 Mod 会话";
        }
    }

    private void OnAddModToSession(object sender, RoutedEventArgs e)
    {
        if (ModSelectorCombo.SelectedItem is ModInfo m)
            SelectAndScanMod(m, appendToSession: true);
    }

    private async void SelectAndScanMod(ModInfo mod, bool appendToSession = false)
    {
        _currentMod = mod;
        if (appendToSession && _loadedModResults.Any(r => r.ModInfo.RootPath.Equals(mod.RootPath, StringComparison.OrdinalIgnoreCase)))
        {
            StatusPillText.Text = $"「{mod.Name}」已在当前会话中加载";
            return;
        }

        StatusPillText.Text = appendToSession ? $"正在叠加加载 {mod.Name}..." : $"正在加载 {mod.Name}...";

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        var opts = new ScanOptions
        {
            ModRootPath = mod.RootPath,
            RimWorldInstallPath = _settings.RimWorldInstallPath,
            ExtractedVanillaTexturesPath = _settings.ExtractedVanillaTexturesPath,
            WorkspaceModsParentPath = Directory.GetParent(mod.RootPath)?.FullName,
            TargetLanguageKey = _settings.TargetLanguageKey,
            ScaleSettings = _settings.ScaleAudit
        };

        try
        {
            var res = await _scanner.ScanAsync(opts, ct);
            if (ct.IsCancellationRequested) return;

            if (!appendToSession)
            {
                _loadedModResults.Clear();
                _wornLayers.Clear();
                _selectedLayer = null;
            }
            _loadedModResults.Add(res);
            RebuildMergedSessionView();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusPillText.Text = $"加载失败: {ex.Message}";
        }
    }

    private void RebuildMergedSessionView()
    {
        RebuildLoadedModsPills();

        if (_loadedModResults.Count == 0)
        {
            _scanResult = null;
            _allWardrobeItems.Clear();
            WardrobeListBox.ItemsSource = null;
            _wornLayers.Clear();
            _selectedLayer = null;
            UpdateLayerUi();
            RedrawStage();
            StatusPillText.Text = "未加载任何 Mod";
            return;
        }

        var merged = new ModScanResult
        {
            ModInfo = _loadedModResults[0].ModInfo
        };
        var bodySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in _loadedModResults)
        {
            merged.Defs.AddRange(r.Defs);
            merged.DiscoveredBackdrops.AddRange(r.DiscoveredBackdrops);
            foreach (var bt in r.DiscoveredBodyTypes)
                if (bodySet.Add(bt)) merged.DiscoveredBodyTypes.Add(bt);
            foreach (var kv in r.ApparelLayers)
                merged.ApparelLayers[kv.Key] = kv.Value;
            foreach (var kv in r.ThingCategories)
                merged.ThingCategories[kv.Key] = kv.Value;
        }

        _scanResult = merged;
        _rpgLayout = RpgSlotMatcher.BuildDynamicLayout(merged);
        PopulateBodyTypesAndBackdrops(merged);
        BuildWardrobeItems(merged);
        FilterWardrobe();
        UpdateLayerUi();
        RedrawStage();
        StatusPillText.Text = $"已同时加载 {_loadedModResults.Count} 个 Mod · {_allWardrobeItems.Count} 件装备 · {_rpgLayout.Slots.Count} 个动态 RPG 槽位";
    }

    private void RebuildLoadedModsPills()
    {
        if (LoadedModsPillsPanel == null) return;
        LoadedModsPillsPanel.Children.Clear();

        foreach (var r in _loadedModResults)
        {
            var captured = r;
            var pill = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(27, 46, 75)),
                BorderBrush = (Brush)FindResource("AccentBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 2, 6, 2),
                Margin = new Thickness(0, 0, 6, 0)
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = $"📦 {r.ModInfo.Name}",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(224, 242, 254)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var closeBtn = new Button
            {
                Content = "×",
                Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(6, 0, 0, 0),
                FontSize = 11,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = $"从当前会话移除 {r.ModInfo.Name}"
            };
            closeBtn.Click += (_, _) =>
            {
                _loadedModResults.Remove(captured);
                RebuildMergedSessionView();
            };
            sp.Children.Add(closeBtn);
            pill.Child = sp;
            LoadedModsPillsPanel.Children.Add(pill);
        }
    }

    private void PopulateBodyTypesAndBackdrops(ModScanResult res)
    {
        _suppressUiEvents = true;
        BodyCombo.ItemsSource = res.DiscoveredBodyTypes.Count > 0
            ? res.DiscoveredBodyTypes
            : TextureAuditor.BodyTypes.ToList();
        BodyCombo.SelectedIndex = 0;

        var items = new List<object>();
        items.AddRange(res.DiscoveredBackdrops);
        const string defaultLabel = "内置原版小人";
        items.Add(defaultLabel);
        items.AddRange(_settings.AlienPresets);
        items.AddRange(_settings.GlobalRaceLibrary);

        BackdropCombo.ItemsSource = items;
        BackdropCombo.SelectedIndex = res.DiscoveredBackdrops.Count > 0 ? 0 : items.IndexOf(defaultLabel);
        _suppressUiEvents = false;
    }

    private async void OnScanGlobalRaceLibrary(object sender, RoutedEventArgs e)
    {
        if (_allCatalogMods.Count == 0)
        {
            MessageBox.Show("尚未索引到任何 Mod，请稍候或先打开目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        StatusPillText.Text = $"正在多线程扫描全部 {_allCatalogMods.Count} 个 Mod 提取种族体型库...";
        var snapshot = _allCatalogMods.ToList();
        var races = await Task.Run(() => AlienBodyDiscoverer.ScanGlobalRaceLibrary(snapshot));

        _settings.GlobalRaceLibrary = races;
        AppSettingsStore.Save(_settings);

        if (_scanResult != null)
            PopulateBodyTypesAndBackdrops(_scanResult);

        StatusPillText.Text = $"✅ 已从 {snapshot.Count} 个 Mod 中收录 {races.Count} 套种族体型底图到标准库！";
        MessageBox.Show($"扫描完成！共从 {snapshot.Count} 个 Mod 中提取并保存了 {races.Count} 套成年种族体型底图到你的标准库。\n\n现在随时可以在“底图”下拉框里直接切换任意种族底图，也可以点 [+ 自建种族] 添加自己画的新种族。",
            "全局种族体型库已更新", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BuildWardrobeItems(ModScanResult res)
    {
        _allWardrobeItems.Clear();
        _allAnimalItems.Clear();
        _allMechItems.Clear();
        var usedLayerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedCategoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasWeapons = false;
        bool hasHair = false;

        foreach (var def in res.Defs)
        {
            if (def.PawnKind != null && def.PawnKind.LifeStages.Count > 0)
            {
                var adultIdx = def.PawnKind.LifeStages.Count - 1;
                var adultStage = def.PawnKind.LifeStages[adultIdx];
                var thumb = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == $"stage{adultIdx}_body_south" && t.Exists)
                    ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.EndsWith("_south", StringComparison.OrdinalIgnoreCase) && t.Exists)
                    ?? def.ResolvedTextures.FirstOrDefault(t => t.Exists);
                if (thumb != null)
                {
                    var creatureVm = new WardrobeItemVm
                    {
                        Def = def,
                        IsWeapon = false,
                        IsHair = false,
                        LayerDefNames = new List<string>(),
                        ThingCategories = new List<string>(),
                        ShortLayerLabel = $"{adultStage.BodyDrawSize.X:0.##}格",
                        DefaultDrawOrder = 0,
                        Thumbnail = _imageReader.LoadBitmap(thumb.FullFilePath)
                    };
                    if (def.PawnKind.KindCategory == PawnKindCategory.Mechanoid)
                        _allMechItems.Add(creatureVm);
                    else
                        _allAnimalItems.Add(creatureVm);
                }
                continue;
            }
            bool isWeapon = false;
            bool isHair = false;
            int drawOrder;
            string shortLabel;
            List<string> layers;

            if (def.Category == DefCategory.Hair)
            {
                isHair = true;
                hasHair = true;
                bool isBeard = def.DefType.Equals("BeardDef", StringComparison.OrdinalIgnoreCase);
                drawOrder = isBeard ? 370 : 380; // Above Head (350), below Overhead Helmets (400)
                layers = new List<string> { "__HAIR__" };
                shortLabel = isBeard ? "胡须" : "发型";
            }
            else if (def.Apparel != null && !string.IsNullOrWhiteSpace(def.Apparel.WornGraphicPath))
            {
                drawOrder = def.Apparel.ResolvedDrawOrder;
                layers = def.Apparel.Layers.Count > 0 ? def.Apparel.Layers : new List<string> { def.Apparel.PrimaryLayerDefName };
                foreach (var l in layers) usedLayerNames.Add(l);
                shortLabel = def.Apparel.PrimaryLayerDefName;
            }
            else if (def.Category == DefCategory.Weapon)
            {
                isWeapon = true;
                hasWeapons = true;
                drawOrder = 600;
                layers = new List<string> { "__WEAPON__" };
                shortLabel = "武器";
            }
            else
            {
                continue;
            }

            var thumbTex = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_single" && t.Exists)
                ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_south" && t.Exists)
                ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "worn_south" && t.Exists)
                ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.EndsWith("_south", StringComparison.OrdinalIgnoreCase) && t.Exists)
                ?? def.ResolvedTextures.FirstOrDefault(t => t.Exists);
            if (thumbTex == null) continue;

            foreach (var c in def.ThingCategories) usedCategoryNames.Add(c);

            _allWardrobeItems.Add(new WardrobeItemVm
            {
                Def = def,
                IsWeapon = isWeapon,
                IsHair = isHair,
                LayerDefNames = layers,
                ThingCategories = def.ThingCategories,
                ShortLayerLabel = shortLabel,
                DefaultDrawOrder = drawOrder,
                Thumbnail = _imageReader.LoadBitmap(thumbTex.FullFilePath)
            });
        }

        _suppressUiEvents = true;
        var layerOpts = new List<FilterOption> { new("ALL", $"全部装备与发型 ({_allWardrobeItems.Count})") };
        if (hasHair) layerOpts.Add(new FilterOption("__HAIR__", "💇 发型 / 胡须 (HairDef)"));
        foreach (var info in usedLayerNames
            .Select(n => res.ApparelLayers.TryGetValue(n, out var i) ? i : new ApparelLayerInfo(n, n, 250))
            .OrderBy(i => i.DrawOrder))
        {
            layerOpts.Add(new FilterOption(info.DefName, $"{info.Label} · 层级 {info.DrawOrder}"));
        }
        if (hasWeapons) layerOpts.Add(new FilterOption("__WEAPON__", "🔫 武器"));
        LayerFilterCombo.ItemsSource = layerOpts;
        LayerFilterCombo.SelectedIndex = 0;

        var catOpts = new List<FilterOption> { new("ALL", "全部种类") };
        foreach (var cat in usedCategoryNames.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            var label = res.ThingCategories.TryGetValue(cat, out var ci) ? ci.Label : cat;
            catOpts.Add(new FilterOption(cat, label));
        }
        CategoryFilterCombo.ItemsSource = catOpts;
        CategoryFilterCombo.SelectedIndex = 0;

        BtnEntityAnimal.Content = _allAnimalItems.Count > 0 ? $"🐾 动物({_allAnimalItems.Count})" : "🐾 动物";
        BtnEntityMech.Content = _allMechItems.Count > 0 ? $"🤖 机械({_allMechItems.Count})" : "🤖 机械族";
        MechSelectorCombo.ItemsSource = _allMechItems.Select(m => new FilterOption(m.Def.DefName ?? m.DisplayTitle, $"{m.DisplayTitle} ({m.ShortLayerLabel})")).ToList();
        if (_allMechItems.Count > 0) MechSelectorCombo.SelectedIndex = 0;

        if (_entityMode == "Animal" && _allAnimalItems.Count > 0)
            SelectCreature(_allAnimalItems[0].Def);
        else if (_entityMode == "Mech" && _allMechItems.Count > 0)
            SelectCreature(_allMechItems[0].Def);
        else
            _activeCreature = null;

        _suppressUiEvents = false;
    }

    private void OnEntityModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string mode) return;
        _entityMode = mode;

        var normal = (Style)FindResource(typeof(Button));
        var accent = (Style)FindResource("AccentButton");
        BtnEntityHuman.Style = mode == "Human" ? accent : normal;
        BtnEntityAnimal.Style = mode == "Animal" ? accent : normal;
        BtnEntityMech.Style = mode == "Mech" ? accent : normal;

        bool isHuman = mode == "Human";
        bool isAnimal = mode == "Animal";
        bool isMech = mode == "Mech";

        HumanStageControls.Visibility = isHuman ? Visibility.Visible : Visibility.Collapsed;
        CreatureStageControls.Visibility = !isHuman ? Visibility.Visible : Visibility.Collapsed;
        WardrobeFilterStack.Visibility = isAnimal ? Visibility.Collapsed : Visibility.Visible;
        MechPickerRow.Visibility = isMech ? Visibility.Visible : Visibility.Collapsed;

        LeftPanelTitle.Text = isAnimal ? "动物列表" : isMech ? "机械族装备衣柜" : "装备衣柜";
        LeftPanelSub.Text = isAnimal
            ? "点选动物 · 滚轮直接调大小 · 可直接写入原 Mod"
            : isMech
                ? "上方选机械体 · 拖下方装备/武器给机械族试穿 · 点本体滚轮调大小"
                : "拖到小人身上或点一下就能穿上";

        if (isAnimal)
        {
            _creatureSelected = true;
            if (_allAnimalItems.Count > 0) SelectCreature(_allAnimalItems[0].Def);
            else _activeCreature = null;
        }
        else if (isMech)
        {
            _creatureSelected = true;
            if (MechSelectorCombo.SelectedIndex >= 0 && MechSelectorCombo.SelectedIndex < _allMechItems.Count)
                SelectCreature(_allMechItems[MechSelectorCombo.SelectedIndex].Def);
            else if (_allMechItems.Count > 0)
                SelectCreature(_allMechItems[0].Def);
            else
                _activeCreature = null;
        }
        else
        {
            _creatureSelected = false;
        }

        FilterWardrobe();
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnMechSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || _entityMode != "Mech") return;
        if (MechSelectorCombo.SelectedIndex >= 0 && MechSelectorCombo.SelectedIndex < _allMechItems.Count)
            SelectCreature(_allMechItems[MechSelectorCombo.SelectedIndex].Def);
    }

    private void SelectCreature(DefRecord def)
    {
        _activeCreature = def;
        _creatureSelected = true;
        _selectedLayer = null;
        WornLayersListBox.SelectedItem = null;

        var stages = def.PawnKind?.LifeStages ?? new List<LifeStageGraphicInfo>();
        _suppressUiEvents = true;
        var stageOpts = new List<FilterOption>();
        for (int i = 0; i < stages.Count; i++)
        {
            string stageName = stages.Count == 3
                ? i switch { 0 => "幼年", 1 => "少年", _ => "成年" }
                : stages[i].Label;
            stageOpts.Add(new FilterOption(i.ToString(), $"{stageName} ({stages[i].BodyDrawSize.X:0.##}格)"));
        }
        LifeStageCombo.ItemsSource = stageOpts;
        _activeLifeStageIndex = Math.Max(0, stages.Count - 1);
        if (stageOpts.Count > 0) LifeStageCombo.SelectedIndex = _activeLifeStageIndex;
        _creatureDrawSize = stages.Count > 0 ? stages[_activeLifeStageIndex].BodyDrawSize.X : 1.5;
        _suppressUiEvents = false;

        UpdateLayerUi();
        RedrawStage();
    }

    private void OnLifeStageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || _activeCreature?.PawnKind == null) return;
        if (LifeStageCombo.SelectedIndex >= 0 && LifeStageCombo.SelectedIndex < _activeCreature.PawnKind.LifeStages.Count)
        {
            _activeLifeStageIndex = LifeStageCombo.SelectedIndex;
            _creatureDrawSize = _activeCreature.PawnKind.LifeStages[_activeLifeStageIndex].BodyDrawSize.X;
            UpdateLayerUi();
            RedrawStage();
        }
    }

    private void OnWardrobeFilterChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        FilterWardrobe();
    }

    private void FilterWardrobe()
    {
        var q = WardrobeSearchBox?.Text?.Trim() ?? string.Empty;
        if (_entityMode == "Animal")
        {
            WardrobeListBox.ItemsSource = _allAnimalItems
                .Where(i => string.IsNullOrEmpty(q) || i.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return;
        }

        var layerKey = (LayerFilterCombo?.SelectedItem as FilterOption)?.Key ?? "ALL";
        var catKey = (CategoryFilterCombo?.SelectedItem as FilterOption)?.Key ?? "ALL";

        WardrobeListBox.ItemsSource = _allWardrobeItems.Where(i =>
        {
            if (layerKey != "ALL" && !i.LayerDefNames.Contains(layerKey, StringComparer.OrdinalIgnoreCase)) return false;
            if (catKey != "ALL" && !i.ThingCategories.Contains(catKey, StringComparer.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(q) && !i.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }).ToList();
    }

    // ---- Drag / Click Equip + Multi-Layer + Character Editor Controls ----

    private void OnWardrobeMouseDown(object sender, MouseButtonEventArgs e)
    {
        _wardrobeDragStart = e.GetPosition(null);
        _wardrobeDragged = false;
        _wardrobeDragItem = FindAncestorDataContext<WardrobeItemVm>(e.OriginalSource as DependencyObject);
    }

    private void OnWardrobeMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _wardrobeDragItem == null) return;
        var diff = e.GetPosition(null) - _wardrobeDragStart;
        if (Math.Abs(diff.X) > 8 || Math.Abs(diff.Y) > 8)
        {
            _wardrobeDragged = true;
            DragDrop.DoDragDrop(WardrobeListBox, new DataObject("RimLensSimpleItem", _wardrobeDragItem), DragDropEffects.Copy);
        }
    }

    private void OnWardrobeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_wardrobeDragged && _wardrobeDragItem != null)
        {
            if (_entityMode == "Animal") SelectCreature(_wardrobeDragItem.Def);
            else AddOrSelectEquipment(_wardrobeDragItem);
        }
        _wardrobeDragItem = null;
    }

    private void OnStageDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("RimLensSimpleItem") ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnStageDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("RimLensSimpleItem") is WardrobeItemVm item) AddOrSelectEquipment(item);
    }

    private void AddOrSelectEquipment(WardrobeItemVm item)
    {
        var existing = _wornLayers.FirstOrDefault(l => ReferenceEquals(l.Def, item.Def));
        if (existing != null)
        {
            _selectedLayer = existing;
            WornLayersListBox.SelectedItem = existing;
            UpdateLayerUi();
            RedrawStage();
            return;
        }

        if (SmartReplaceCheck.IsChecked == true)
        {
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var cur = _wornLayers[i];
                bool conflict = item.IsWeapon
                    ? cur.IsWeapon
                    : item.IsHair
                        ? (cur.IsHair && cur.Def.DefType.Equals(item.Def.DefType, StringComparison.OrdinalIgnoreCase))
                        : (!cur.IsWeapon && !cur.IsHair && item.Def.Apparel != null && cur.Def.Apparel != null && item.Def.Apparel.ConflictsWith(cur.Def.Apparel));
                if (conflict) _wornLayers.RemoveAt(i);
            }
        }

        var covered = _rpgLayout.GetAllCoveredSlotIds(item.Def).ToList();
        var primary = covered.FirstOrDefault() ?? RpgSlotMatcher.MatchSlotId(item.Def);
        if (covered.Count == 0) covered.Add(primary);

        var layer = new EquippedLayerState
        {
            Def = item.Def,
            PrimarySlotId = primary,
            CoveredSlotIds = covered,
            LayerTag = item.ShortLayerLabel,
            IsWeapon = item.IsWeapon,
            IsHair = item.IsHair,
            IsHeadgear = item.Def.Apparel?.IsHeadgear ?? false,
            RenderBehindHead = item.Def.Apparel?.ShellRenderedBehindHead ?? false,
            DrawOrder = item.DefaultDrawOrder,
            Thumbnail = item.Thumbnail
        };
        ResetLayerFromDef(layer);

        int idx = 0;
        while (idx < _wornLayers.Count && _wornLayers[idx].DrawOrder > layer.DrawOrder) idx++;
        _wornLayers.Insert(idx, layer);
        _creatureSelected = false;
        _selectedLayer = layer;
        WornLayersListBox.SelectedItem = layer;
        UpdateLayerUi();
        RedrawStage();
    }

    private void ResetLayerFromDef(EquippedLayerState layer)
    {
        if (layer.IsWeapon)
        {
            layer.Scale = layer.Def.Graphic?.DrawSize.X ?? 1.0;
            layer.OffsetX = layer.Def.EquippedDistanceOffset;
            layer.OffsetZ = 0;
            layer.AngleDeg = layer.Def.EquippedAngleOffset;
        }
        else
        {
            var dd = layer.Def.Apparel?.DrawData;
            var d = _direction switch { "north" => dd?.DataNorth, "east" => dd?.DataEast, "west" => dd?.DataWest, _ => dd?.DataSouth };
            layer.Scale = d?.Scale ?? dd?.DefaultScale ?? 1.0;
            layer.OffsetX = d?.Offset.X ?? 0.0;
            layer.OffsetZ = d?.Offset.Z ?? 0.0;
            layer.AngleDeg = 0;
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key is Key.A or Key.Left) { RotateDirection(-1); e.Handled = true; }
        else if (e.Key is Key.D or Key.Right) { RotateDirection(+1); e.Handled = true; }
    }

    private void OnRotateLeft(object sender, RoutedEventArgs e) => RotateDirection(-1);
    private void OnRotateRight(object sender, RoutedEventArgs e) => RotateDirection(+1);
    private void OnDirClick(object sender, RoutedEventArgs e) { if (sender is Button b && b.Tag is string d) SetDirection(d); }

    private void RotateDirection(int step)
    {
        int idx = (Array.IndexOf(DirCycle, _direction) + step + DirCycle.Length) % DirCycle.Length;
        SetDirection(DirCycle[idx]);
    }

    private void SetDirection(string dir)
    {
        _direction = dir;
        var normal = (Style)FindResource(typeof(Button));
        var accent = (Style)FindResource("AccentButton");
        BtnSouth.Style = dir == "south" ? accent : normal;
        BtnNorth.Style = dir == "north" ? accent : normal;
        BtnEast.Style = dir == "east" ? accent : normal;
        BtnWest.Style = dir == "west" ? accent : normal;
        RedrawStage();
    }

    private void OnRandomOutfit(object sender, RoutedEventArgs e)
    {
        if (_allWardrobeItems.Count == 0) return;
        _wornLayers.Clear();
        var rng = Random.Shared;
        var hairs = _allWardrobeItems.Where(w => w.IsHair).ToList();
        if (hairs.Count > 0) AddOrSelectEquipment(hairs[rng.Next(hairs.Count)]);

        foreach (var grp in _allWardrobeItems.Where(w => !w.IsWeapon && !w.IsHair && w.Def.Apparel != null)
                     .GroupBy(w => w.Def.Apparel!.PrimaryLayerDefName, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.First().DefaultDrawOrder))
        {
            var list = grp.ToList();
            var pick = list[rng.Next(list.Count)];
            if (!_wornLayers.Any(l => !l.IsWeapon && !l.IsHair && l.Def.Apparel != null && pick.Def.Apparel!.ConflictsWith(l.Def.Apparel)))
                AddOrSelectEquipment(pick);
        }
        var weps = _allWardrobeItems.Where(w => w.IsWeapon).ToList();
        if (weps.Count > 0) AddOrSelectEquipment(weps[rng.Next(weps.Count)]);
    }

    private void OnSaveOutfitSnapshot(object sender, RoutedEventArgs e)
    {
        _savedOutfitSnapshot = _wornLayers.Select(l => new EquippedLayerState
        {
            Def = l.Def, PrimarySlotId = l.PrimarySlotId, CoveredSlotIds = new List<string>(l.CoveredSlotIds),
            LayerTag = l.LayerTag, IsWeapon = l.IsWeapon, IsHair = l.IsHair, IsHeadgear = l.IsHeadgear,
            RenderBehindHead = l.RenderBehindHead, DrawOrder = l.DrawOrder, IsVisible = l.IsVisible,
            Scale = l.Scale, OffsetX = l.OffsetX, OffsetZ = l.OffsetZ, AngleDeg = l.AngleDeg, Thumbnail = l.Thumbnail
        }).ToList();
        ActiveTransformText.Text = $"📌 已保存套装（{_savedOutfitSnapshot.Count} 件）";
    }

    private void OnRestoreOutfitSnapshot(object sender, RoutedEventArgs e)
    {
        if (_savedOutfitSnapshot == null || _savedOutfitSnapshot.Count == 0) return;
        _wornLayers.Clear();
        foreach (var l in _savedOutfitSnapshot)
        {
            _wornLayers.Add(new EquippedLayerState
            {
                Def = l.Def, PrimarySlotId = l.PrimarySlotId, CoveredSlotIds = new List<string>(l.CoveredSlotIds),
                LayerTag = l.LayerTag, IsWeapon = l.IsWeapon, IsHair = l.IsHair, IsHeadgear = l.IsHeadgear,
                RenderBehindHead = l.RenderBehindHead, DrawOrder = l.DrawOrder, IsVisible = l.IsVisible,
                Scale = l.Scale, OffsetX = l.OffsetX, OffsetZ = l.OffsetZ, AngleDeg = l.AngleDeg, Thumbnail = l.Thumbnail
            });
        }
        _selectedLayer = _wornLayers.FirstOrDefault();
        WornLayersListBox.SelectedItem = _selectedLayer;
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnWornLayerSelected(object sender, SelectionChangedEventArgs e) { _selectedLayer = WornLayersListBox.SelectedItem as EquippedLayerState; UpdateLayerUi(); RedrawStage(); }
    private void OnLayerVisibilityChanged(object sender, RoutedEventArgs e) { if (IsLoaded) RedrawStage(); }
    private void OnStageOptionChanged(object sender, RoutedEventArgs e) { if (!_suppressUiEvents && IsLoaded) RedrawStage(); }

    private void OnMoveLayerUp(object sender, RoutedEventArgs e)
    {
        if (_selectedLayer == null) return;
        int idx = _wornLayers.IndexOf(_selectedLayer);
        if (idx > 0)
        {
            var above = _wornLayers[idx - 1];
            _selectedLayer.DrawOrder = Math.Max(_selectedLayer.DrawOrder, above.DrawOrder + 1);
            _wornLayers.Move(idx, idx - 1);
            WornLayersListBox.SelectedItem = _selectedLayer;
            RedrawStage();
        }
    }

    private void OnMoveLayerDown(object sender, RoutedEventArgs e)
    {
        if (_selectedLayer == null) return;
        int idx = _wornLayers.IndexOf(_selectedLayer);
        if (idx >= 0 && idx < _wornLayers.Count - 1)
        {
            var below = _wornLayers[idx + 1];
            _selectedLayer.DrawOrder = Math.Min(_selectedLayer.DrawOrder, below.DrawOrder - 1);
            _wornLayers.Move(idx, idx + 1);
            WornLayersListBox.SelectedItem = _selectedLayer;
            RedrawStage();
        }
    }

    private void OnResetSelectedLayer(object sender, RoutedEventArgs e)
    {
        if (_creatureSelected && _activeCreature?.PawnKind != null && _activeLifeStageIndex < _activeCreature.PawnKind.LifeStages.Count)
        {
            _creatureDrawSize = _activeCreature.PawnKind.LifeStages[_activeLifeStageIndex].BodyDrawSize.X;
            UpdateLayerUi();
            RedrawStage();
            return;
        }
        if (_selectedLayer == null) return;
        ResetLayerFromDef(_selectedLayer);
        WornLayersListBox.Items.Refresh();
        UpdateLayerUi();
        RedrawStage();
    }
    private void OnRemoveSelectedLayer(object sender, RoutedEventArgs e) { if (_selectedLayer == null) return; _wornLayers.Remove(_selectedLayer); _selectedLayer = _wornLayers.FirstOrDefault(); WornLayersListBox.SelectedItem = _selectedLayer; UpdateLayerUi(); RedrawStage(); }
    private void OnClearAllLayers(object sender, RoutedEventArgs e) { _wornLayers.Clear(); _selectedLayer = null; UpdateLayerUi(); RedrawStage(); }

    private void OnManagePresets(object sender, RoutedEventArgs e)
    {
        var dlg = new AlienPresetDialog(_settings.AlienPresets) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _settings.AlienPresets = dlg.ResultPresets;
            AppSettingsStore.Save(_settings);
            if (_scanResult != null) PopulateBodyTypesAndBackdrops(_scanResult);
            RedrawStage();
        }
    }

    private void OnCopySelectedXml(object sender, RoutedEventArgs e)
    {
        if (_creatureSelected && _activeCreature != null)
        {
            var snippet = XmlSnippetGenerator.GeneratePawnKindLifeStageSnippet(_activeLifeStageIndex, new Vec2(_creatureDrawSize, _creatureDrawSize));
            Clipboard.SetText(snippet);
            ActiveTransformText.Text = $"📋 已复制「{_activeCreature.Label}」阶段 {_activeLifeStageIndex + 1} 的 drawSize ({_creatureDrawSize:0.##})";
            return;
        }
        if (_selectedLayer == null)
        {
            MessageBox.Show("请先选中一件已穿戴的装备，或在动物/机械族模式下选中生物本体。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string xml = _selectedLayer.IsWeapon
            ? XmlSnippetGenerator.GenerateHeldWeaponSnippet(new Vec2(_selectedLayer.Scale, _selectedLayer.Scale), _selectedLayer.AngleDeg, _selectedLayer.OffsetX)
            : XmlSnippetGenerator.GenerateWornApparelDrawDataSnippet(_direction, _selectedLayer.Scale, new Vec3(_selectedLayer.OffsetX, 0, _selectedLayer.OffsetZ));
        Clipboard.SetText(xml);
        ActiveTransformText.Text = $"📋 已复制「{_selectedLayer.DisplayTitle}」的 XML 参数到剪贴板";
    }

    private void OnSaveSelectedToModFile(object sender, RoutedEventArgs e)
    {
        if (_creatureSelected && _activeCreature != null)
        {
            if (_settings.ConfirmBeforeXmlWrite)
            {
                var c = MessageBox.Show(
                    $"确认将「{_activeCreature.Label}」第 {_activeLifeStageIndex + 1} 阶段的 drawSize={_creatureDrawSize:0.##} 直接写入原 Mod 文件？\n\n{_activeCreature.SourceFile}",
                    "确认写入原 Mod XML", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (c != MessageBoxResult.Yes) return;
            }
            var r = RimLens.Core.Xml.DefXmlWriter.SavePawnKindLifeStageDrawSize(
                _activeCreature, _activeLifeStageIndex, new Vec2(_creatureDrawSize, _creatureDrawSize), _settings.CreateXmlBackup);
            if (r.Success)
            {
                ActiveTransformText.Text = $"💾 {r.Message}";
                MessageBox.Show($"{r.Message}\n\n备份文件：{r.BackupPath ?? "已关闭或已存在"}", "写入成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(r.Message, "写入失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return;
        }
        if (_selectedLayer == null)
        {
            MessageBox.Show("请先选中一件已穿戴的装备。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_selectedLayer.IsHair)
        {
            MessageBox.Show("HairDef 发型在环世界里使用头部公共锚点，不支持单独写 drawData；如需调整请改贴图留白或头部偏移。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_settings.ConfirmBeforeXmlWrite)
        {
            var confirm = MessageBox.Show(
                $"确认将「{_selectedLayer.DisplayTitle}」的当前缩放与偏移直接写入原 Mod 文件？\n\n目标文件：\n{_selectedLayer.Def.SourceFile}\n\n（可在 ⚙️ 总设置中关闭备份或关闭二次确认）",
                "确认写入原 Mod XML",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        var res = _selectedLayer.IsWeapon
            ? RimLens.Core.Xml.DefXmlWriter.SaveHeldWeaponTransform(_selectedLayer.Def, new Vec2(_selectedLayer.Scale, _selectedLayer.Scale), _selectedLayer.AngleDeg, _selectedLayer.OffsetX, _settings.CreateXmlBackup)
            : RimLens.Core.Xml.DefXmlWriter.SaveWornApparelDrawData(_selectedLayer.Def, _direction, _selectedLayer.Scale, new Vec3(_selectedLayer.OffsetX, 0, _selectedLayer.OffsetZ), _settings.CreateXmlBackup);

        if (res.Success)
        {
            ActiveTransformText.Text = $"💾 {res.Message}";
            MessageBox.Show($"{res.Message}\n\n备份文件：{res.BackupPath ?? "已存在"}", "写入成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(res.Message, "写入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(StageCanvas);
        bool hitLayer = false;
        if (_entityMode != "Animal")
        {
            foreach (var layer in _wornLayers)
            {
                if (layer.IsVisible && layer.LastHitRect.Contains(pos))
                {
                    _selectedLayer = layer;
                    _creatureSelected = false;
                    WornLayersListBox.SelectedItem = layer;
                    hitLayer = true;
                    break;
                }
            }
        }

        if (!hitLayer && _entityMode != "Human" && _activeCreature != null && _creatureHitRect.Contains(pos))
        {
            _creatureSelected = true;
            _selectedLayer = null;
            WornLayersListBox.SelectedItem = null;
            UpdateLayerUi();
            RedrawStage();
            return;
        }

        if (_selectedLayer == null) return;
        _isDraggingOnCanvas = true;
        _dragStartPoint = pos;
        _dragStartOffsetX = _selectedLayer.OffsetX;
        _dragStartOffsetZ = _selectedLayer.OffsetZ;
        StageCanvas.CaptureMouse();
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingOnCanvas || _selectedLayer == null) return;
        var pos = e.GetPosition(StageCanvas);
        _selectedLayer.OffsetX = Math.Clamp(_dragStartOffsetX + (pos.X - _dragStartPoint.X) / _lastPxPerTile, -1.5, 1.5);
        _selectedLayer.OffsetZ = Math.Clamp(_dragStartOffsetZ - (pos.Y - _dragStartPoint.Y) / _lastPxPerTile, -1.5, 1.5);
        WornLayersListBox.Items.Refresh();
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e) { if (_isDraggingOnCanvas) { _isDraggingOnCanvas = false; StageCanvas.ReleaseMouseCapture(); } }

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_entityMode != "Human" && _creatureSelected && _activeCreature != null)
        {
            double mult = 1.0 + _settings.WheelScaleStepPercent / 100.0;
            _creatureDrawSize = Math.Clamp(_creatureDrawSize * (e.Delta > 0 ? mult : 1.0 / mult), 0.3, 6.0);
            UpdateLayerUi();
            RedrawStage();
            return;
        }
        if (_selectedLayer == null) return;
        if (_selectedLayer.IsWeapon && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            double stepDeg = _settings.WheelRotateStepDeg;
            _selectedLayer.AngleDeg = ((_selectedLayer.AngleDeg + (e.Delta > 0 ? stepDeg : -stepDeg) + 180) % 360 + 360) % 360 - 180;
        }
        else
        {
            double mult = 1.0 + _settings.WheelScaleStepPercent / 100.0;
            _selectedLayer.Scale = Math.Clamp(_selectedLayer.Scale * (e.Delta > 0 ? mult : 1.0 / mult), 0.3, 2.8);
        }
        WornLayersListBox.Items.Refresh();
        UpdateLayerUi();
        RedrawStage();
    }

    private void UpdateLayerUi()
    {
        WornCountHeader.Text = $"RPG 装备栏 ({_wornLayers.Count})";
        RebuildRpgSlotsGrid();
        if (_entityMode != "Human" && _creatureSelected && _activeCreature != null)
        {
            ActiveTransformText.Text = $"正在调整本体「{_activeCreature.Label}」· drawSize = {_creatureDrawSize:0.00} 格（滚轮直接缩放 · 可直接写入原 Mod）";
            return;
        }
        ActiveTransformText.Text = _selectedLayer == null
            ? (_entityMode == "Animal" ? "请从左侧点选一只动物，用滚轮直接调大小" : "🖱️ 拖左侧装备或发型到舞台上 · 左键拖动贴合 · 滚轮放大缩小")
            : $"正在调整「{_selectedLayer.DisplayTitle}」· 大小 {_selectedLayer.Scale:0.00}× · 拖动挪位置 · 滚轮调大小";
    }

    private void RebuildRpgSlotsGrid()
    {
        if (RpgSlotsPanel == null) return;
        RpgSlotsPanel.Children.Clear();

        var accent = (Brush)FindResource("AccentBrush");
        var normalBorder = (Brush)FindResource("BorderBrush");
        var cardBg = (Brush)FindResource("BgCardBrush");
        var dimText = (Brush)FindResource("TextSecondaryBrush");

        foreach (var slot in _rpgLayout.Slots)
        {
            // Primary items in this slot
            var primaryMatches = _wornLayers.Where(l => l.PrimarySlotId.Equals(slot.SlotId, StringComparison.OrdinalIgnoreCase)).ToList();
            var primaryWorn = primaryMatches.FirstOrDefault(l => ReferenceEquals(l, _selectedLayer)) ?? primaryMatches.FirstOrDefault();

            // Secondary covered item (e.g. a full-body battlesuit also covering Legs/Hands — Sandy RPG ghost coverage!)
            var ghostCover = primaryWorn == null
                ? _wornLayers.FirstOrDefault(l => l.CoveredSlotIds.Contains(slot.SlotId, StringComparer.OrdinalIgnoreCase))
                : null;

            var activeItem = primaryWorn ?? ghostCover;
            bool isGhost = primaryWorn == null && ghostCover != null;
            bool isSelected = activeItem != null && ReferenceEquals(activeItem, _selectedLayer);
            string countSuffix = primaryMatches.Count > 1 ? $" (+{primaryMatches.Count - 1})" : string.Empty;

            var border = new Border
            {
                Width = 82,
                Height = 64,
                Margin = new Thickness(3),
                Padding = new Thickness(4),
                CornerRadius = new CornerRadius(8),
                Background = primaryWorn != null
                    ? new SolidColorBrush(Color.FromRgb(26, 36, 54))
                    : isGhost
                        ? new SolidColorBrush(Color.FromRgb(22, 28, 40))
                        : cardBg,
                BorderBrush = isSelected
                    ? accent
                    : primaryWorn != null
                        ? new SolidColorBrush(Color.FromRgb(59, 130, 246))
                        : isGhost
                            ? new SolidColorBrush(Color.FromRgb(71, 85, 105))
                            : normalBorder,
                BorderThickness = new Thickness(isSelected ? 1.8 : 1.0),
                Cursor = Cursors.Hand,
                ToolTip = primaryWorn != null
                    ? $"{slot.DisplayName}：{primaryWorn.DisplayTitle}{countSuffix}\n左键选中调整 · 右键脱下"
                    : isGhost
                        ? $"{slot.DisplayName}（已被「{ghostCover!.DisplayTitle}」覆盖）\n左键选中该装备 · 右键脱下"
                        : $"{slot.DisplayName}（空槽位）\n左键点击可筛选该层级的装备"
            };

            var dock = new DockPanel();
            dock.Children.Add(new TextBlock
            {
                Text = primaryWorn != null
                    ? (primaryWorn.DisplayTitle + countSuffix)
                    : isGhost
                        ? $"覆盖:{slot.DisplayName}"
                        : slot.DisplayName,
                FontSize = 9.5,
                Foreground = primaryWorn != null ? Brushes.White : dimText,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            DockPanel.SetDock(dock.Children[0], Dock.Bottom);

            if (activeItem?.Thumbnail != null)
            {
                dock.Children.Add(new Image
                {
                    Source = activeItem.Thumbnail,
                    Width = 36,
                    Height = 36,
                    Opacity = isGhost ? 0.35 : 1.0,
                    Stretch = Stretch.Uniform
                });
            }
            else
            {
                dock.Children.Add(new TextBlock
                {
                    Text = slot.EmptyIcon,
                    FontSize = 18,
                    Opacity = 0.45,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            border.Child = dock;

            if (activeItem != null)
            {
                var captured = activeItem;
                border.MouseLeftButtonDown += (_, _) =>
                {
                    _selectedLayer = captured;
                    WornLayersListBox.SelectedItem = captured;
                    UpdateLayerUi();
                    RedrawStage();
                };
                border.MouseRightButtonDown += (_, _) =>
                {
                    _wornLayers.Remove(captured);
                    if (ReferenceEquals(_selectedLayer, captured))
                        _selectedLayer = _wornLayers.FirstOrDefault();
                    WornLayersListBox.SelectedItem = _selectedLayer;
                    UpdateLayerUi();
                    RedrawStage();
                };
            }
            else if (!string.IsNullOrEmpty(slot.LayerDefName))
            {
                // Clicking an empty slot filters the left wardrobe to items that fit this slot!
                var targetLayer = slot.LayerDefName;
                border.MouseLeftButtonDown += (_, _) =>
                {
                    if (LayerFilterCombo.ItemsSource is IEnumerable<FilterOption> opts)
                    {
                        var match = opts.FirstOrDefault(o => o.Key.Equals(targetLayer, StringComparison.OrdinalIgnoreCase));
                        if (match != null) LayerFilterCombo.SelectedItem = match;
                    }
                };
            }

            RpgSlotsPanel.Children.Add(border);
        }
    }

    // ---- Stage Rendering ----

    private void RedrawStage()
    {
        StageCanvas.Children.Clear();
        if (StageCanvas.ActualWidth < 40 || StageCanvas.ActualHeight < 40) return;

        double cx = StageCanvas.ActualWidth / 2.0;
        double cy = StageCanvas.ActualHeight / 2.0 + 16;
        double viewSpan = _entityMode != "Human" ? Math.Max(2.5, _creatureDrawSize + 1.1) : 2.45;
        _lastPxPerTile = Math.Clamp(Math.Min(StageCanvas.ActualWidth, StageCanvas.ActualHeight) / viewSpan, 75, 260);

        string bodyType = BodyCombo.SelectedItem?.ToString() ?? "Male";
        bool flipH = _direction == "west";
        string lookupDir = flipH ? "east" : _direction;
        bool showBaseline = ShowBaselineCheck.IsChecked == true;
        bool showRuler = ShowRulerCheck?.IsChecked == true;
        bool hideAllApparel = NakedPreviewCheck.IsChecked == true;
        double equipOpacity = EquipOpacitySlider.Value;

        if (showRuler)
        {
            DrawCenterScaleRulers(cx, cy, _lastPxPerTile);
        }

        if (_entityMode != "Human")
        {
            DrawCreatureStage(cx, cy, _lastPxPerTile, bodyType, lookupDir, flipH, showBaseline, equipOpacity);
            return;
        }

        if (!hideAllApparel && _direction == "south")
        {
            var pre = BackdropCombo.SelectedItem as AlienBackdropPreset;
            double hx0 = cx + (pre?.HeadOffsetX ?? 0.0) * _lastPxPerTile;
            double hy0 = cy - (pre?.HeadOffsetY ?? _settings.DefaultHeadOffsetY) * _lastPxPerTile;
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var l = _wornLayers[i];
                if (l.IsVisible && !l.IsWeapon && l.Def.Apparel?.IsRenderAsPack == true)
                    DrawSingleWornLayer(l, cx, cy, hx0, hy0, bodyType, flipH, equipOpacity);
            }
        }

        var preset = BackdropCombo.SelectedItem as AlienBackdropPreset;
        double headAnchorX = cx + (preset?.HeadOffsetX ?? 0.0) * _lastPxPerTile;
        double headAnchorY = cy - (preset?.HeadOffsetY ?? _settings.DefaultHeadOffsetY) * _lastPxPerTile;

        // 0b. Body-attached background addons (e.g. tails/wings with BaseLayer < 0)
        if (preset?.Attachments.Count > 0)
            DrawPawnAttachments(preset.Attachments, attachToHead: false, behindOnly: true, cx, cy, _lastPxPerTile, lookupDir, flipH);

        bool hasBody = preset != null && DrawAlienBody(preset, cx, cy, _lastPxPerTile, bodyType, lookupDir, flipH, showBaseline);
        if (!hasBody) DrawFriendlyBody(cx, cy, _lastPxPerTile, bodyType, _direction);

        // 1b. Body-attached foreground addons (BaseLayer >= 0)
        if (preset?.Attachments.Count > 0)
            DrawPawnAttachments(preset.Attachments, attachToHead: false, behindOnly: false, cx, cy, _lastPxPerTile, lookupDir, flipH);

        if (!hideAllApparel)
        {
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var l = _wornLayers[i];
                bool isSouthPack = _direction == "south" && !l.IsWeapon && l.Def.Apparel?.IsRenderAsPack == true;
                if (l.IsVisible && !isSouthPack && IsBelowHead(l))
                    DrawSingleWornLayer(l, cx, cy, headAnchorX, headAnchorY, bodyType, flipH, equipOpacity);
            }
        }

        // 2b. Head-attached background addons (e.g. ears behind head)
        if (preset?.Attachments.Count > 0)
            DrawPawnAttachments(preset.Attachments, attachToHead: true, behindOnly: true, headAnchorX, headAnchorY, _lastPxPerTile, lookupDir, flipH);

        bool hasHead = preset != null && DrawAlienHead(preset, cx, cy, _lastPxPerTile, lookupDir, flipH, showBaseline);
        if (!hasHead && !hasBody) DrawFriendlyHead(cx, cy, _lastPxPerTile, _direction);

        // 3b. Head-attached foreground addons (ears, horns, nose, mouth — anchored to HEAD, NOT body!)
        if (preset?.Attachments.Count > 0)
            DrawPawnAttachments(preset.Attachments, attachToHead: true, behindOnly: false, headAnchorX, headAnchorY, _lastPxPerTile, lookupDir, flipH);

        if (!hideAllApparel)
        {
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var l = _wornLayers[i];
                bool isSouthPack = _direction == "south" && !l.IsWeapon && l.Def.Apparel?.IsRenderAsPack == true;
                if (l.IsVisible && !isSouthPack && !IsBelowHead(l))
                    DrawSingleWornLayer(l, cx, cy, headAnchorX, headAnchorY, bodyType, flipH, equipOpacity);
            }
        }

        if (!hideAllApparel && _selectedLayer != null && _selectedLayer.IsVisible && !_selectedLayer.LastHitRect.IsEmpty)
        {
            var r = _selectedLayer.LastHitRect;
            var box = new Rectangle
            {
                Width = Math.Max(4, r.Width), Height = Math.Max(4, r.Height),
                Stroke = new SolidColorBrush(Color.FromArgb(220, 56, 189, 248)),
                StrokeThickness = 1.8, StrokeDashArray = new DoubleCollection { 6, 3 }, IsHitTestVisible = false
            };
            Canvas.SetLeft(box, r.Left);
            Canvas.SetTop(box, r.Top);
            StageCanvas.Children.Add(box);
        }
    }

    private void DrawCreatureStage(double cx, double cy, double pxPerTile, string bodyType, string lookupDir, bool flipH, bool showBaseline, double equipOpacity)
    {
        _creatureHitRect = Rect.Empty;

        if (ShowHumanScaleRefCheck?.IsChecked == true)
        {
            double refX = cx - (_creatureDrawSize * 0.55 + 0.65) * pxPerTile;
            DrawFriendlyBody(refX, cy, pxPerTile, "Male", "south");
            DrawFriendlyHead(refX, cy, pxPerTile, "south");
            var refLabel = new TextBlock { Text = "人类身高参照 (1.5×)", FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(180, 148, 163, 184)), IsHitTestVisible = false };
            Canvas.SetLeft(refLabel, refX - 46);
            Canvas.SetTop(refLabel, cy + 0.55 * pxPerTile);
            StageCanvas.Children.Add(refLabel);
        }

        if (_activeCreature == null)
        {
            var empty = new TextBlock
            {
                Text = _entityMode == "Animal" ? "当前加载的 Mod 中没有动物 PawnKindDef（可点顶部 + 叠加 Mod 加载含动物的 Mod）" : "当前加载的 Mod 中没有机械族 PawnKindDef（可点顶部 + 叠加 Mod 加载含机械族的 Mod）",
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 13,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(empty, Math.Max(20, cx - 260));
            Canvas.SetTop(empty, cy - 12);
            StageCanvas.Children.Add(empty);
            return;
        }

        string variant = (CreatureVariantCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "body";
        string keyPrefix = $"stage{_activeLifeStageIndex}_{variant}";
        bool mirror = false;
        var tex = _activeCreature.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"{keyPrefix}_{_direction}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (tex == null && flipH)
        {
            tex = _activeCreature.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"{keyPrefix}_east", StringComparison.OrdinalIgnoreCase) && t.Exists);
            if (tex != null) mirror = true;
        }
        if (tex == null && variant != "body")
        {
            string bodyKey = $"stage{_activeLifeStageIndex}_body";
            tex = _activeCreature.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"{bodyKey}_{_direction}", StringComparison.OrdinalIgnoreCase) && t.Exists)
                  ?? _activeCreature.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"{bodyKey}_east", StringComparison.OrdinalIgnoreCase) && t.Exists);
            if (tex != null && flipH) mirror = true;
        }

        if (tex != null && _imageReader.LoadBitmap(tex.FullFilePath) is { } bmp)
        {
            double w = _creatureDrawSize * pxPerTile;
            double h = w;
            AddImage(bmp, cx, cy, w, h, 1.0, mirror, 0);
            _creatureHitRect = new Rect(cx - w / 2, cy - h / 2, w, h);
            if (showBaseline && tex.FullFilePath != null)
                DrawBaseline(tex.FullFilePath, cx, cy, w, h, Color.FromArgb(190, 16, 185, 129));

            if (_creatureSelected)
            {
                var box = new Rectangle
                {
                    Width = w, Height = h,
                    Stroke = new SolidColorBrush(Color.FromArgb(220, 56, 189, 248)),
                    StrokeThickness = 1.8, StrokeDashArray = new DoubleCollection { 6, 3 }, IsHitTestVisible = false
                };
                Canvas.SetLeft(box, _creatureHitRect.Left);
                Canvas.SetTop(box, _creatureHitRect.Top);
                StageCanvas.Children.Add(box);
            }
        }

        if (_entityMode == "Mech")
        {
            double mechHeadY = cy - _settings.DefaultHeadOffsetY * (_creatureDrawSize / 1.5) * pxPerTile;
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var l = _wornLayers[i];
                if (l.IsVisible)
                    DrawSingleWornLayer(l, cx, cy, cx, mechHeadY, bodyType, flipH, equipOpacity);
            }

            if (!_creatureSelected && _selectedLayer != null && _selectedLayer.IsVisible && !_selectedLayer.LastHitRect.IsEmpty)
            {
                var r = _selectedLayer.LastHitRect;
                var box = new Rectangle
                {
                    Width = Math.Max(4, r.Width), Height = Math.Max(4, r.Height),
                    Stroke = new SolidColorBrush(Color.FromArgb(220, 56, 189, 248)),
                    StrokeThickness = 1.8, StrokeDashArray = new DoubleCollection { 6, 3 }, IsHitTestVisible = false
                };
                Canvas.SetLeft(box, r.Left);
                Canvas.SetTop(box, r.Top);
                StageCanvas.Children.Add(box);
            }
        }
    }

    private void DrawCenterScaleRulers(double cx, double cy, double pxPerTile)
    {
        // Center crosshair axes
        var axisBrush = new SolidColorBrush(Color.FromArgb(75, 56, 189, 248));
        StageCanvas.Children.Add(new Line { X1 = 0, Y1 = cy, X2 = StageCanvas.ActualWidth, Y2 = cy, Stroke = axisBrush, StrokeThickness = 1, IsHitTestVisible = false });
        StageCanvas.Children.Add(new Line { X1 = cx, Y1 = 0, X2 = cx, Y2 = StageCanvas.ActualHeight, Stroke = axisBrush, StrokeThickness = 1, IsHitTestVisible = false });

        // 0.2-tile ruler ticks along center axes
        var tickBrush = new SolidColorBrush(Color.FromArgb(110, 148, 163, 184));
        for (int i = -10; i <= 10; i++)
        {
            if (i == 0) continue;
            double offset = i * 0.2 * pxPerTile;
            double len = (i % 5 == 0) ? 7 : 4;
            StageCanvas.Children.Add(new Line { X1 = cx + offset, Y1 = cy - len, X2 = cx + offset, Y2 = cy + len, Stroke = tickBrush, StrokeThickness = 1, IsHitTestVisible = false });
            StageCanvas.Children.Add(new Line { X1 = cx - len, Y1 = cy + offset, X2 = cx + len, Y2 = cy + offset, Stroke = tickBrush, StrokeThickness = 1, IsHitTestVisible = false });
        }

        // Concentric labeled scale guide boxes from user Global Settings (default: 0.8, 1.0, 1.2, 1.5)
        var palette = new[]
        {
            Color.FromArgb(95, 148, 163, 184),
            Color.FromArgb(145, 56, 189, 248),
            Color.FromArgb(115, 52, 211, 153),
            Color.FromArgb(130, 129, 140, 248),
            Color.FromArgb(120, 245, 158, 11)
        };
        var scales = _settings.ParseRulerScales();
        for (int idx = 0; idx < scales.Length; idx++)
        {
            double scale = scales[idx];
            var color = palette[idx % palette.Length];
            string label = Math.Abs(scale - 1.0) < 0.01
                ? "1.0× (标准1格)"
                : Math.Abs(scale - _settings.DefaultPawnCanvasTiles) < 0.01
                    ? $"{scale:0.##}× (人形画布)"
                    : $"{scale:0.##}×";

            double size = scale * pxPerTile;
            double left = cx - size / 2.0;
            double top = cy - size / 2.0;

            var rect = new Rectangle
            {
                Width = size,
                Height = size,
                Stroke = new SolidColorBrush(color),
                StrokeThickness = Math.Abs(scale - 1.0) < 0.01 ? 1.4 : 1.0,
                StrokeDashArray = new DoubleCollection { 5, 4 },
                IsHitTestVisible = false
            };
            Canvas.SetLeft(rect, left);
            Canvas.SetTop(rect, top);
            StageCanvas.Children.Add(rect);

            var tb = new TextBlock
            {
                Text = label,
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromArgb(205, color.R, color.G, color.B)),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(tb, left + 4);
            Canvas.SetTop(tb, top + 2);
            StageCanvas.Children.Add(tb);
        }
    }

    private static bool IsBelowHead(EquippedLayerState l) => !l.IsWeapon && !l.IsHair && !l.IsHeadgear && (l.DrawOrder < 350 || l.RenderBehindHead);

    private void DrawPawnAttachments(
        List<PawnAttachmentNode> attachments,
        bool attachToHead,
        bool behindOnly,
        double anchorX,
        double anchorY,
        double pxPerTile,
        string lookupDir,
        bool flipH)
    {
        foreach (var node in attachments.Where(a => a.AttachToHead == attachToHead && (behindOnly ? a.BaseLayer < 0 : a.BaseLayer >= 0)).OrderBy(a => a.BaseLayer))
        {
            var path = ResolvePng(node.TexPathOrFile, null, lookupDir);
            if (path == null || _imageReader.LoadBitmap(path) is not { } bmp) continue;

            Vec3 off = _direction switch
            {
                "north" => node.OffsetNorth,
                "east" => node.OffsetEast,
                "west" => node.HasWestOffset ? node.OffsetWest : new Vec3(-node.OffsetEast.X, node.OffsetEast.Y, node.OffsetEast.Z),
                _ => node.OffsetSouth
            };

            double w = _settings.DefaultPawnCanvasTiles * node.DrawSizeX * pxPerTile;
            double h = _settings.DefaultPawnCanvasTiles * node.DrawSizeY * pxPerTile;
            double ex = anchorX + off.X * pxPerTile;
            double ey = anchorY - off.Z * pxPerTile;
            AddImage(bmp, ex, ey, w, h, 1.0, flipH, 0);
        }
    }

    private void DrawSingleWornLayer(EquippedLayerState layer, double cx, double cy, double headAnchorX, double headAnchorY, string bodyType, bool flipH, double opacity)
    {
        layer.LastHitRect = Rect.Empty;
        if (layer.IsHair)
        {
            var tex = PickHairTexture(layer.Def, _direction, out bool mirror);
            if (tex == null || _imageReader.LoadBitmap(tex.FullFilePath) is not { } bmp) return;
            double w = _settings.DefaultPawnCanvasTiles * layer.Scale * _lastPxPerTile;
            double ex = headAnchorX + layer.OffsetX * _lastPxPerTile;
            double ey = headAnchorY - layer.OffsetZ * _lastPxPerTile;
            AddImage(bmp, ex, ey, w, w, opacity, mirror, 0);
            layer.LastHitRect = new Rect(ex - w / 2, ey - w / 2, w, w);
            return;
        }
        if (layer.IsWeapon)
        {
            var tex = layer.Def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_single" && t.Exists)
                ?? layer.Def.ResolvedTextures.FirstOrDefault(t => t.Exists);
            if (tex == null || _imageReader.LoadBitmap(tex.FullFilePath) is not { } bmp) return;
            double w = layer.Scale * _lastPxPerTile;
            double handX = _direction switch { "east" => 0.25, "west" => -0.25, _ => 0.22 };
            double ex = cx + (handX + layer.OffsetX) * _lastPxPerTile;
            double ey = cy + 0.05 * _lastPxPerTile - layer.OffsetZ * _lastPxPerTile;
            AddImage(bmp, ex, ey, w, w, opacity, flipH, layer.AngleDeg);
            layer.LastHitRect = new Rect(ex - w / 2, ey - w / 2, w, w);
        }
        else
        {
            var tex = PickWornTexture(layer.Def, bodyType, _direction, out bool mirror);
            if (tex == null || _imageReader.LoadBitmap(tex.FullFilePath) is not { } bmp) return;
            double w = _settings.DefaultPawnCanvasTiles * layer.Scale * _lastPxPerTile;
            double baseX = layer.IsHeadgear ? headAnchorX : cx;
            double baseY = layer.IsHeadgear ? headAnchorY : cy;
            double ex = baseX + layer.OffsetX * _lastPxPerTile;
            double ey = baseY - layer.OffsetZ * _lastPxPerTile;
            AddImage(bmp, ex, ey, w, w, opacity, mirror, 0);
            layer.LastHitRect = new Rect(ex - w / 2, ey - w / 2, w, w);
        }
    }

    private bool DrawAlienBody(AlienBackdropPreset preset, double cx, double cy, double px, string bodyType, string dir, bool flipH, bool showBaseline)
    {
        var path = ResolvePng(preset.BodyTexturePrefixOrFile, bodyType, dir);
        if (path == null || _imageReader.LoadBitmap(path) is not { } bmp) return false;
        double w = preset.BodyDrawSizeX * px, h = preset.BodyDrawSizeY * px;
        AddImage(bmp, cx, cy, w, h, 1.0, flipH, 0);
        if (showBaseline) DrawBaseline(path, cx, cy, w, h, Color.FromArgb(190, 16, 185, 129));
        return true;
    }

    private bool DrawAlienHead(AlienBackdropPreset preset, double cx, double cy, double px, string dir, bool flipH, bool showBaseline)
    {
        var path = ResolvePng(preset.HeadTexturePrefixOrFile, null, dir);
        if (path == null || _imageReader.LoadBitmap(path) is not { } bmp) return false;
        double w = preset.HeadDrawSizeX * px, h = preset.HeadDrawSizeY * px;
        double hx = cx + preset.HeadOffsetX * px, hy = cy - preset.HeadOffsetY * px;
        AddImage(bmp, hx, hy, w, h, 1.0, flipH, 0);
        if (showBaseline) DrawBaseline(path, hx, hy, w, h, Color.FromArgb(170, 245, 158, 11));
        return true;
    }

    private void DrawBaseline(string pngPath, double cx, double cy, double drawW, double drawH, Color color)
    {
        var m = _imageReader.ReadMetrics(pngPath);
        if (m == null || !m.HasVisiblePixels || m.PixelWidth <= 0 || m.PixelHeight <= 0) return;
        double left = (cx - drawW / 2) + (double)m.ContentMinX / m.PixelWidth * drawW;
        double top = (cy - drawH / 2) + (double)m.ContentMinY / m.PixelHeight * drawH;
        double w = m.FillW * drawW, h = m.FillH * drawH;
        var rect = new Rectangle { Width = Math.Max(2, w), Height = Math.Max(2, h), Stroke = new SolidColorBrush(color), StrokeThickness = 1.3, StrokeDashArray = new DoubleCollection { 5, 3 }, IsHitTestVisible = false };
        Canvas.SetLeft(rect, left); Canvas.SetTop(rect, top); StageCanvas.Children.Add(rect);
    }

    private void DrawFriendlyBody(double cx, double cy, double px, string bodyType, string dir)
    {
        (double bw, double bh) = bodyType switch { "Thin" => (0.36, 0.62), "Female" => (0.42, 0.62), "Hulk" => (0.64, 0.72), "Fat" => (0.66, 0.66), _ => (0.48, 0.64) };
        if (dir is "east" or "west") bw *= 0.78;
        var torso = new Rectangle
        {
            Width = bw * px, Height = bh * px, RadiusX = bw * px * 0.42, RadiusY = bw * px * 0.35,
            Fill = new SolidColorBrush(Color.FromRgb(218, 180, 146)), Stroke = new SolidColorBrush(Color.FromRgb(58, 45, 36)), StrokeThickness = 2, IsHitTestVisible = false
        };
        Canvas.SetLeft(torso, cx - bw * px / 2); Canvas.SetTop(torso, cy - bh * px / 2 + 0.12 * px);
        StageCanvas.Children.Add(torso);
    }

    private void DrawFriendlyHead(double cx, double cy, double px, string dir)
    {
        double d = 0.48 * px, hy = cy - 0.34 * px;
        var head = new Ellipse { Width = d, Height = d, Fill = new SolidColorBrush(Color.FromRgb(234, 198, 164)), Stroke = new SolidColorBrush(Color.FromRgb(58, 45, 36)), StrokeThickness = 2, IsHitTestVisible = false };
        Canvas.SetLeft(head, cx - d / 2); Canvas.SetTop(head, hy - d / 2);
        StageCanvas.Children.Add(head);
        if (dir != "north")
        {
            var eye = new SolidColorBrush(Color.FromRgb(30, 30, 34));
            double ey = hy + 0.03 * px;
            void Dot(double x) { var e = new Ellipse { Width = 6, Height = 7, Fill = eye, IsHitTestVisible = false }; Canvas.SetLeft(e, x - 3); Canvas.SetTop(e, ey - 3.5); StageCanvas.Children.Add(e); }
            if (dir == "south") { Dot(cx - 0.08 * px); Dot(cx + 0.08 * px); }
            else if (dir == "east") Dot(cx + 0.13 * px);
            else if (dir == "west") Dot(cx - 0.13 * px);
        }
    }

    private void AddImage(ImageSource bmp, double cx, double cy, double w, double h, double opacity, bool flipH, double angleDeg)
    {
        var img = new Image { Source = bmp, Width = Math.Max(1, w), Height = Math.Max(1, h), Stretch = Stretch.Fill, Opacity = opacity, RenderTransformOrigin = new Point(0.5, 0.5), IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var tg = new TransformGroup();
        if (flipH) tg.Children.Add(new ScaleTransform(-1, 1));
        if (Math.Abs(angleDeg) > 0.01) tg.Children.Add(new RotateTransform(angleDeg));
        img.RenderTransform = tg;
        Canvas.SetLeft(img, cx - w / 2); Canvas.SetTop(img, cy - h / 2);
        StageCanvas.Children.Add(img);
    }

    private static string? ResolvePng(string? prefixOrFile, string? bodyType, string dir)
    {
        if (string.IsNullOrWhiteSpace(prefixOrFile)) return null;
        if (File.Exists(prefixOrFile))
        {
            var d = System.IO.Path.GetDirectoryName(prefixOrFile) ?? string.Empty;
            var s = System.IO.Path.GetFileNameWithoutExtension(prefixOrFile);
            foreach (var sfx in new[] { "_south", "_north", "_east", "_west" })
                if (s.EndsWith(sfx, StringComparison.OrdinalIgnoreCase) && File.Exists(System.IO.Path.Combine(d, $"{s[..^sfx.Length]}_{dir}.png")))
                    return System.IO.Path.Combine(d, $"{s[..^sfx.Length]}_{dir}.png");
            return prefixOrFile;
        }
        if (!string.IsNullOrEmpty(bodyType) && File.Exists($"{prefixOrFile}_{bodyType}_{dir}.png")) return $"{prefixOrFile}_{bodyType}_{dir}.png";
        if (File.Exists($"{prefixOrFile}_{dir}.png")) return $"{prefixOrFile}_{dir}.png";
        return File.Exists($"{prefixOrFile}.png") ? $"{prefixOrFile}.png" : null;
    }

    private static ResolvedTextureFile? PickHairTexture(DefRecord def, string dir, out bool mirror)
    {
        mirror = false;
        bool isWest = dir == "west";
        var exact = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"graphic_{dir}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (exact != null) return exact;
        if (isWest && def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals("graphic_east", StringComparison.OrdinalIgnoreCase) && t.Exists) is { } e)
        {
            mirror = true;
            return e;
        }
        return def.ResolvedTextures.FirstOrDefault(t => t.Exists);
    }

    private static ResolvedTextureFile? PickWornTexture(DefRecord def, string bodyType, string dir, out bool mirror)
    {
        mirror = false;
        bool isWest = dir == "west";
        string lookup = isWest ? "east" : dir;
        var exact = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"worn_{bodyType}_{dir}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (exact != null) return exact;
        if (isWest && def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"worn_{bodyType}_east", StringComparison.OrdinalIgnoreCase) && t.Exists) is { } eb) { mirror = true; return eb; }
        var head = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"worn_{dir}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (head != null) return head;
        if (isWest && def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals("worn_east", StringComparison.OrdinalIgnoreCase) && t.Exists) is { } he) { mirror = true; return he; }
        var any = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.StartsWith("worn_", StringComparison.OrdinalIgnoreCase) && t.LogicalKey.EndsWith($"_{lookup}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (any != null) { mirror = isWest; return any; }
        return null;
    }

    private static T? FindAncestorDataContext<T>(DependencyObject? current) where T : class
    {
        while (current != null)
        {
            if (current is FrameworkElement fe && fe.DataContext is T found) return found;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
