using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using RimLens.App.Services;
using RimLens.Core.Analysis;
using RimLens.Core.Models;

namespace RimLens.App.Views;

public partial class DressUpStudioWindow : Window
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
        public required List<string> LayerDefNames { get; init; }
        public required List<string> ThingCategories { get; init; }
        public required string LayerBadge { get; init; }
        public required int DefaultDrawOrder { get; init; }
        public BitmapSource? Thumbnail { get; init; }
        public string DisplayTitle => string.IsNullOrWhiteSpace(Def.Label) ? (Def.DefName ?? "(未命名)") : Def.Label;
    }

    private sealed class EquippedLayerState
    {
        public required DefRecord Def { get; init; }
        public required string LayerTag { get; init; }
        public required bool IsWeapon { get; init; }
        public required bool IsHeadgear { get; init; }
        public bool RenderBehindHead { get; set; }
        public int DrawOrder { get; set; }
        public bool IsVisible { get; set; } = true;
        public double Scale { get; set; } = 1.0;
        public double OffsetX { get; set; }
        public double OffsetZ { get; set; }
        public double AngleDeg { get; set; }
        public Rect LastHitRect { get; set; }

        public string DisplayTitle => string.IsNullOrWhiteSpace(Def.Label) ? (Def.DefName ?? "(未命名)") : Def.Label;
        public string TransformSummary => IsWeapon
            ? $"层级 {DrawOrder} | 缩放 {Scale:0.00}× | {AngleDeg:0}°"
            : $"层级 {DrawOrder} | 缩放 {Scale:0.00}× | ({OffsetX:+0.00;-0.00}, {OffsetZ:+0.00;-0.00})";
    }

    private readonly ModScanResult _scanResult;
    private readonly WpfImageMetricsReader _imageReader;
    private readonly AppUserSettings _settings;
    private readonly Action _onPresetsChanged;
    private readonly List<WardrobeItemVm> _allWardrobeItems = new();

    // Stored in UI order: index 0 = topmost (outermost), last index = bottommost (innermost)
    private readonly ObservableCollection<EquippedLayerState> _wornLayers = new();
    private List<EquippedLayerState>? _savedOutfitSnapshot;
    private EquippedLayerState? _selectedLayer;
    private static readonly string[] DirCycle = ["south", "west", "north", "east"];

    private string _direction = "south";
    private double _lastPxPerTile = 160.0;
    private bool _isDraggingOnCanvas;
    private Point _dragStartPoint;
    private double _dragStartOffsetX;
    private double _dragStartOffsetZ;

    private Point _wardrobeDragStart;
    private WardrobeItemVm? _wardrobeDragItem;
    private bool _wardrobeDragged;

    public DressUpStudioWindow(
        ModScanResult scanResult,
        WpfImageMetricsReader imageReader,
        AppUserSettings settings,
        Action onPresetsChanged,
        DefRecord? initialDef = null)
    {
        InitializeComponent();
        _scanResult = scanResult;
        _imageReader = imageReader;
        _settings = settings;
        _onPresetsChanged = onPresetsChanged;

        WornLayersListBox.ItemsSource = _wornLayers;
        BuildWardrobeItems(scanResult.Defs);
        PopulateBodyTypesAndBackdrops();

        SizeChanged += (_, _) => RedrawStage();
        Loaded += (_, _) =>
        {
            FilterWardrobe();
            if (initialDef != null)
            {
                var found = _allWardrobeItems.FirstOrDefault(w => ReferenceEquals(w.Def, initialDef));
                if (found != null)
                    AddOrSelectEquipment(found);
            }
            UpdateLayerUi();
            RedrawStage();
        };
    }

    private void PopulateBodyTypesAndBackdrops()
    {
        var bodyTypes = _scanResult.DiscoveredBodyTypes.Count > 0
            ? _scanResult.DiscoveredBodyTypes
            : TextureAuditor.BodyTypes.ToList();

        BodyCombo.ItemsSource = bodyTypes;
        BodyCombo.SelectedIndex = 0;

        RefreshBackdropCombo(preferAutoDiscoveredAlien: true);
    }

    private void RefreshBackdropCombo(bool preferAutoDiscoveredAlien = false)
    {
        var items = new List<object>();

        // 1. Auto-discovered body/head textures from the current Mod (alien races!)
        foreach (var autoPreset in _scanResult.DiscoveredBackdrops)
            items.Add(autoPreset);

        // 2. Built-in vanilla humanlike reference
        const string defaultLabel = "内置原版小人（默认）";
        items.Add(defaultLabel);

        // 3. User-saved custom alien presets
        foreach (var saved in _settings.AlienPresets)
            items.Add(saved);

        BackdropCombo.ItemsSource = items;
        if (preferAutoDiscoveredAlien && _scanResult.DiscoveredBackdrops.Count > 0)
            BackdropCombo.SelectedIndex = 0;
        else
            BackdropCombo.SelectedItem = defaultLabel;
    }

    private void BuildWardrobeItems(List<DefRecord> defs)
    {
        var usedLayerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedCategoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasWeapons = false;

        foreach (var def in defs)
        {
            bool isWeapon = false;
            int drawOrder;
            string badge;
            List<string> layers;

            if (def.Apparel != null && !string.IsNullOrWhiteSpace(def.Apparel.WornGraphicPath))
            {
                drawOrder = def.Apparel.ResolvedDrawOrder;
                layers = def.Apparel.Layers.Count > 0
                    ? def.Apparel.Layers
                    : new List<string> { def.Apparel.PrimaryLayerDefName };
                foreach (var l in layers) usedLayerNames.Add(l);

                badge = $"{def.Apparel.PrimaryLayerDefName} ({drawOrder})";
            }
            else if (def.Category == DefCategory.Weapon)
            {
                isWeapon = true;
                hasWeapons = true;
                drawOrder = 600;
                layers = new List<string> { "__WEAPON__" };
                badge = "武器 (600)";
            }
            else
            {
                continue;
            }

            var thumbTex = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_single" && t.Exists)
                ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "worn_south" && t.Exists)
                ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.EndsWith("_south", StringComparison.OrdinalIgnoreCase) && t.Exists)
                ?? def.ResolvedTextures.FirstOrDefault(t => t.Exists);

            if (thumbTex == null) continue;

            foreach (var c in def.ThingCategories) usedCategoryNames.Add(c);

            _allWardrobeItems.Add(new WardrobeItemVm
            {
                Def = def,
                IsWeapon = isWeapon,
                LayerDefNames = layers,
                ThingCategories = def.ThingCategories,
                LayerBadge = badge,
                DefaultDrawOrder = drawOrder,
                Thumbnail = _imageReader.LoadBitmap(thumbTex.FullFilePath)
            });
        }

        // Populate dynamic ApparelLayerDef filter dropdown sorted by real game drawOrder
        var layerOptions = new List<FilterOption> { new("ALL", $"全部装备 ({_allWardrobeItems.Count})") };
        var orderedLayers = usedLayerNames
            .Select(name => _scanResult.ApparelLayers.TryGetValue(name, out var info)
                ? info
                : new ApparelLayerInfo(name, name, 250))
            .OrderBy(i => i.DrawOrder)
            .ThenBy(i => i.DefName, StringComparer.OrdinalIgnoreCase);

        foreach (var info in orderedLayers)
        {
            var labelText = info.Label.Equals(info.DefName, StringComparison.OrdinalIgnoreCase)
                ? $"{info.DefName} (层级 {info.DrawOrder})"
                : $"{info.DefName} · {info.Label} (层级 {info.DrawOrder})";
            layerOptions.Add(new FilterOption(info.DefName, labelText));
        }
        if (hasWeapons)
            layerOptions.Add(new FilterOption("__WEAPON__", "武器 · Weapons (层级 600)"));

        LayerFilterCombo.ItemsSource = layerOptions;
        LayerFilterCombo.SelectedIndex = 0;

        // Populate dynamic ThingCategoryDef filter dropdown from real game/Mod categories
        var catOptions = new List<FilterOption> { new("ALL", "全部种类 (ThingCategoryDef)") };
        foreach (var catDefName in usedCategoryNames.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            string display = _scanResult.ThingCategories.TryGetValue(catDefName, out var ci) &&
                             !ci.Label.Equals(catDefName, StringComparison.OrdinalIgnoreCase)
                ? $"{ci.Label} ({catDefName})"
                : catDefName;
            catOptions.Add(new FilterOption(catDefName, display));
        }
        CategoryFilterCombo.ItemsSource = catOptions;
        CategoryFilterCombo.SelectedIndex = 0;
    }

    private void OnWardrobeFilterChanged(object sender, RoutedEventArgs e) => FilterWardrobe();

    private void FilterWardrobe()
    {
        if (WardrobeListBox == null) return;
        var q = WardrobeSearchBox?.Text?.Trim() ?? string.Empty;
        var selectedLayer = (LayerFilterCombo?.SelectedItem as FilterOption)?.Key ?? "ALL";
        var selectedCat = (CategoryFilterCombo?.SelectedItem as FilterOption)?.Key ?? "ALL";

        var filtered = _allWardrobeItems.Where(item =>
        {
            if (selectedLayer != "ALL" && !item.LayerDefNames.Contains(selectedLayer, StringComparer.OrdinalIgnoreCase))
                return false;

            if (selectedCat != "ALL" && !item.ThingCategories.Contains(selectedCat, StringComparer.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrEmpty(q))
            {
                return item.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (item.Def.DefName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
            }
            return true;
        }).ToList();

        WardrobeListBox.ItemsSource = filtered;
    }

    // ---- Drag from Wardrobe onto Pawn OR Single-Click to Stack-Equip ----

    private void OnWardrobeMouseDown(object sender, MouseButtonEventArgs e)
    {
        _wardrobeDragStart = e.GetPosition(null);
        _wardrobeDragged = false;
        _wardrobeDragItem = FindAncestorDataContext<WardrobeItemVm>(e.OriginalSource as DependencyObject);
    }

    private void OnWardrobeMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _wardrobeDragItem == null)
            return;

        var diff = e.GetPosition(null) - _wardrobeDragStart;
        if (Math.Abs(diff.X) > 8 || Math.Abs(diff.Y) > 8)
        {
            _wardrobeDragged = true;
            var data = new DataObject("RimLensWardrobeItem", _wardrobeDragItem);
            DragDrop.DoDragDrop(WardrobeListBox, data, DragDropEffects.Copy);
        }
    }

    private void OnWardrobeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_wardrobeDragged && _wardrobeDragItem != null)
        {
            AddOrSelectEquipment(_wardrobeDragItem);
        }
        _wardrobeDragItem = null;
    }

    private void OnStageDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("RimLensWardrobeItem") ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnStageDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("RimLensWardrobeItem") is WardrobeItemVm item)
        {
            AddOrSelectEquipment(item);
        }
    }

    private void AddOrSelectEquipment(WardrobeItemVm item)
    {
        // If already worn, just select it instead of duplicating
        var existing = _wornLayers.FirstOrDefault(l => ReferenceEquals(l.Def, item.Def));
        if (existing != null)
        {
            _selectedLayer = existing;
            WornLayersListBox.SelectedItem = existing;
            UpdateLayerUi();
            RedrawStage();
            return;
        }

        // Character Editor smart conflict replacement: remove conflicting apparel (same layer AND same bodyPartGroup) or existing weapon
        if (SmartReplaceCheck.IsChecked == true)
        {
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var cur = _wornLayers[i];
                bool conflict = item.IsWeapon
                    ? cur.IsWeapon
                    : (!cur.IsWeapon && item.Def.Apparel != null && cur.Def.Apparel != null && item.Def.Apparel.ConflictsWith(cur.Def.Apparel));
                if (conflict)
                    _wornLayers.RemoveAt(i);
            }
        }

        var partsSummary = item.Def.Apparel is { BodyPartGroups.Count: > 0 }
            ? $" · {string.Join(",", item.Def.Apparel.BodyPartGroups.Take(2))}"
            : string.Empty;

        var layer = new EquippedLayerState
        {
            Def = item.Def,
            LayerTag = item.LayerBadge + partsSummary,
            IsWeapon = item.IsWeapon,
            IsHeadgear = item.Def.Apparel?.IsHeadgear ?? false,
            RenderBehindHead = item.Def.Apparel?.ShellRenderedBehindHead ?? false,
            DrawOrder = item.DefaultDrawOrder
        };
        ResetLayerFromDef(layer);

        // Insert sorted by DrawOrder descending (UI index 0 = outermost drawn last)
        int insertIdx = 0;
        while (insertIdx < _wornLayers.Count && _wornLayers[insertIdx].DrawOrder > layer.DrawOrder)
            insertIdx++;

        _wornLayers.Insert(insertIdx, layer);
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
            var dirData = _direction switch
            {
                "north" => dd?.DataNorth,
                "east" => dd?.DataEast,
                "west" => dd?.DataWest,
                _ => dd?.DataSouth
            };
            layer.Scale = dirData?.Scale ?? dd?.DefaultScale ?? 1.0;
            layer.OffsetX = dirData?.Offset.X ?? 0.0;
            layer.OffsetZ = dirData?.Offset.Z ?? 0.0;
            layer.AngleDeg = 0;
        }
    }

    // ---- Multi-Layer Panel Actions ----

    private void OnWornLayerSelected(object sender, SelectionChangedEventArgs e)
    {
        _selectedLayer = WornLayersListBox.SelectedItem as EquippedLayerState;
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnLayerVisibilityChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RedrawStage();
    }

    private void OnMoveLayerUp(object sender, RoutedEventArgs e)
    {
        if (_selectedLayer == null) return;
        int idx = _wornLayers.IndexOf(_selectedLayer);
        if (idx > 0)
        {
            var above = _wornLayers[idx - 1];
            (_selectedLayer.DrawOrder, above.DrawOrder) = (Math.Max(_selectedLayer.DrawOrder, above.DrawOrder + 1), above.DrawOrder);
            _wornLayers.Move(idx, idx - 1);
            WornLayersListBox.SelectedItem = _selectedLayer;
            WornLayersListBox.Items.Refresh();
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
            (_selectedLayer.DrawOrder, below.DrawOrder) = (Math.Min(_selectedLayer.DrawOrder, below.DrawOrder - 1), below.DrawOrder);
            _wornLayers.Move(idx, idx + 1);
            WornLayersListBox.SelectedItem = _selectedLayer;
            WornLayersListBox.Items.Refresh();
            RedrawStage();
        }
    }

    private void OnResetSelectedLayer(object sender, RoutedEventArgs e)
    {
        if (_selectedLayer == null) return;
        ResetLayerFromDef(_selectedLayer);
        WornLayersListBox.Items.Refresh();
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnRemoveSelectedLayer(object sender, RoutedEventArgs e)
    {
        if (_selectedLayer == null) return;
        _wornLayers.Remove(_selectedLayer);
        _selectedLayer = _wornLayers.FirstOrDefault();
        WornLayersListBox.SelectedItem = _selectedLayer;
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnClearAllLayers(object sender, RoutedEventArgs e)
    {
        _wornLayers.Clear();
        _selectedLayer = null;
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnCopySelectedXml(object sender, RoutedEventArgs e)
    {
        if (_selectedLayer == null)
        {
            MessageBox.Show("请先在右侧选中一件已穿戴的装备。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string xml = _selectedLayer.IsWeapon
            ? XmlSnippetGenerator.GenerateHeldWeaponSnippet(new Vec2(_selectedLayer.Scale, _selectedLayer.Scale), _selectedLayer.AngleDeg, _selectedLayer.OffsetX)
            : XmlSnippetGenerator.GenerateWornApparelDrawDataSnippet(_direction, _selectedLayer.Scale, new Vec3(_selectedLayer.OffsetX, 0, _selectedLayer.OffsetZ));

        Clipboard.SetText(xml);
        ActiveTransformText.Text = $"✅ 已复制 {_selectedLayer.Def.DefName} 的合法 XML 片段到剪贴板！";
    }

    // ---- Direct Mouse Drag & Wheel Scale on Canvas ----

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(StageCanvas);

        // Hit-test from outermost (index 0) to innermost
        foreach (var layer in _wornLayers)
        {
            if (layer.IsVisible && layer.LastHitRect.Contains(pos))
            {
                _selectedLayer = layer;
                WornLayersListBox.SelectedItem = layer;
                break;
            }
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
        double dxPx = pos.X - _dragStartPoint.X;
        double dyPx = pos.Y - _dragStartPoint.Y;

        _selectedLayer.OffsetX = Math.Clamp(_dragStartOffsetX + dxPx / _lastPxPerTile, -1.5, 1.5);
        _selectedLayer.OffsetZ = Math.Clamp(_dragStartOffsetZ - dyPx / _lastPxPerTile, -1.5, 1.5);

        WornLayersListBox.Items.Refresh();
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingOnCanvas)
        {
            _isDraggingOnCanvas = false;
            StageCanvas.ReleaseMouseCapture();
        }
    }

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_selectedLayer == null) return;

        if (_selectedLayer.IsWeapon && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            double stepDeg = e.Delta > 0 ? 5.0 : -5.0;
            _selectedLayer.AngleDeg = ((_selectedLayer.AngleDeg + stepDeg + 180) % 360 + 360) % 360 - 180;
        }
        else
        {
            double factor = e.Delta > 0 ? 1.04 : 1.0 / 1.04;
            _selectedLayer.Scale = Math.Clamp(_selectedLayer.Scale * factor, 0.3, 2.8);
        }

        WornLayersListBox.Items.Refresh();
        UpdateLayerUi();
        RedrawStage();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key is Key.A or Key.Left) { RotateDirection(-1); e.Handled = true; }
        else if (e.Key is Key.D or Key.Right) { RotateDirection(+1); e.Handled = true; }
    }

    private void OnRotateLeft(object sender, RoutedEventArgs e) => RotateDirection(-1);
    private void OnRotateRight(object sender, RoutedEventArgs e) => RotateDirection(+1);

    private void RotateDirection(int step)
    {
        int idx = Array.IndexOf(DirCycle, _direction);
        if (idx < 0) idx = 0;
        idx = (idx + step + DirCycle.Length) % DirCycle.Length;
        SetDirection(_direction = DirCycle[idx]);
    }

    private void OnDirClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string dir) return;
        SetDirection(dir);
    }

    private void SetDirection(string dir)
    {
        _direction = dir;
        var normalStyle = (Style)FindResource(typeof(Button));
        var accentStyle = (Style)FindResource("AccentButton");
        BtnSouth.Style = dir == "south" ? accentStyle : normalStyle;
        BtnNorth.Style = dir == "north" ? accentStyle : normalStyle;
        BtnEast.Style = dir == "east" ? accentStyle : normalStyle;
        BtnWest.Style = dir == "west" ? accentStyle : normalStyle;
        RedrawStage();
    }

    private void OnRandomOutfit(object sender, RoutedEventArgs e)
    {
        if (_allWardrobeItems.Count == 0) return;
        _wornLayers.Clear();
        var rng = Random.Shared;

        // Pick one non-conflicting random apparel per distinct primary layer (OnSkin, Middle, Shell, Belt, Overhead, EyeCover, custom...)
        var apparelByLayer = _allWardrobeItems
            .Where(w => !w.IsWeapon && w.Def.Apparel != null)
            .GroupBy(w => w.Def.Apparel!.PrimaryLayerDefName, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.First().DefaultDrawOrder);

        foreach (var group in apparelByLayer)
        {
            var list = group.ToList();
            var pick = list[rng.Next(list.Count)];
            bool conflicts = _wornLayers.Any(l => !l.IsWeapon && l.Def.Apparel != null && pick.Def.Apparel!.ConflictsWith(l.Def.Apparel));
            if (!conflicts)
                AddOrSelectEquipment(pick);
        }

        var weapons = _allWardrobeItems.Where(w => w.IsWeapon).ToList();
        if (weapons.Count > 0)
            AddOrSelectEquipment(weapons[rng.Next(weapons.Count)]);
    }

    private void OnSaveOutfitSnapshot(object sender, RoutedEventArgs e)
    {
        _savedOutfitSnapshot = _wornLayers.Select(l => new EquippedLayerState
        {
            Def = l.Def,
            LayerTag = l.LayerTag,
            IsWeapon = l.IsWeapon,
            IsHeadgear = l.IsHeadgear,
            RenderBehindHead = l.RenderBehindHead,
            DrawOrder = l.DrawOrder,
            IsVisible = l.IsVisible,
            Scale = l.Scale,
            OffsetX = l.OffsetX,
            OffsetZ = l.OffsetZ,
            AngleDeg = l.AngleDeg
        }).ToList();
        ActiveTransformText.Text = $"📌 已保存当前套装（共 {_savedOutfitSnapshot.Count} 件装备与偏移）";
    }

    private void OnRestoreOutfitSnapshot(object sender, RoutedEventArgs e)
    {
        if (_savedOutfitSnapshot == null || _savedOutfitSnapshot.Count == 0)
        {
            ActiveTransformText.Text = "尚未保存过套装快照";
            return;
        }
        _wornLayers.Clear();
        foreach (var l in _savedOutfitSnapshot)
        {
            _wornLayers.Add(new EquippedLayerState
            {
                Def = l.Def,
                LayerTag = l.LayerTag,
                IsWeapon = l.IsWeapon,
                IsHeadgear = l.IsHeadgear,
                RenderBehindHead = l.RenderBehindHead,
                DrawOrder = l.DrawOrder,
                IsVisible = l.IsVisible,
                Scale = l.Scale,
                OffsetX = l.OffsetX,
                OffsetZ = l.OffsetZ,
                AngleDeg = l.AngleDeg
            });
        }
        _selectedLayer = _wornLayers.FirstOrDefault();
        WornLayersListBox.SelectedItem = _selectedLayer;
        UpdateLayerUi();
        RedrawStage();
        ActiveTransformText.Text = $"📂 已恢复套装（共 {_wornLayers.Count} 件装备）";
    }

    private void OnStageOptionChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RedrawStage();
    }

    private void OnManagePresets(object sender, RoutedEventArgs e)
    {
        var dlg = new AlienPresetDialog(_settings.AlienPresets) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _settings.AlienPresets = dlg.ResultPresets;
            AppSettingsStore.Save(_settings);
            RefreshBackdropCombo(preferAutoDiscoveredAlien: false);
            _onPresetsChanged();
            RedrawStage();
        }
    }

    private void UpdateLayerUi()
    {
        WornCountHeader.Text = $"已穿戴图层 ({_wornLayers.Count})";
        if (_selectedLayer == null)
        {
            ActiveTransformText.Text = "把左侧装备拖到小人身上（可叠穿多件：内衬 + 盔甲 + 外套/围巾 + 帽子 + 武器）";
        }
        else if (_selectedLayer.IsWeapon)
        {
            ActiveTransformText.Text = $"当前选中: {_selectedLayer.DisplayTitle} | 大小 {_selectedLayer.Scale:0.00}× | 角度 {_selectedLayer.AngleDeg:0}° | 偏移 {_selectedLayer.OffsetX:+0.00;-0.00}";
        }
        else
        {
            ActiveTransformText.Text = $"当前选中: {_selectedLayer.DisplayTitle} ({_direction}) | 大小 {_selectedLayer.Scale:0.00}× | 偏移 X:{_selectedLayer.OffsetX:+0.00;-0.00} Z:{_selectedLayer.OffsetZ:+0.00;-0.00}";
        }
    }

    // ---- Stage Rendering with Real Alien Body Baseline + Multi-Layer Stack ----

    private void RedrawStage()
    {
        StageCanvas.Children.Clear();
        if (StageCanvas.ActualWidth < 40 || StageCanvas.ActualHeight < 40)
            return;

        double cx = StageCanvas.ActualWidth / 2.0;
        double cy = StageCanvas.ActualHeight / 2.0 + 14;
        _lastPxPerTile = Math.Clamp(Math.Min(StageCanvas.ActualWidth, StageCanvas.ActualHeight) / 2.35, 110, 260);

        DrawSubtleGrid(cx, cy, _lastPxPerTile);

        string bodyType = BodyCombo.SelectedItem?.ToString() ?? "Male";
        bool flipH = _direction == "west";
        string lookupDir = flipH ? "east" : _direction;
        bool showBaseline = ShowBaselineCheck.IsChecked == true;

        bool hideAllApparel = NakedPreviewCheck?.IsChecked == true;
        double equipOpacity = EquipOpacitySlider.Value;

        // 0. Character Editor / RimWorld RenderAsPack: packs render BEHIND body in South view!
        if (!hideAllApparel && _direction == "south")
        {
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var layer = _wornLayers[i];
                if (layer.IsVisible && !layer.IsWeapon && layer.Def.Apparel?.IsRenderAsPack == true)
                    DrawSingleWornLayer(layer, cx, cy, bodyType, flipH, equipOpacity);
            }
        }

        // 1. Draw BODY base first (RimWorld renders: Pack(South) -> Body -> Body Apparel (<350) -> Head -> Headgear/Accessories (>=350) -> Pack(North) -> Weapon)
        var activePreset = BackdropCombo.SelectedItem as AlienBackdropPreset;
        bool hasCustomBody = activePreset != null && DrawAlienBodyOnly(activePreset, cx, cy, _lastPxPerTile, bodyType, lookupDir, flipH, showBaseline);
        bool hasExtractedBody = !hasCustomBody && !string.IsNullOrWhiteSpace(_settings.ExtractedVanillaTexturesPath) &&
                                DrawExtractedVanillaBodyOnly(_settings.ExtractedVanillaTexturesPath, cx, cy, _lastPxPerTile, bodyType, lookupDir, flipH, showBaseline);
        if (!hasCustomBody && !hasExtractedBody)
        {
            DrawFriendlyPawnBodyOnly(cx, cy, _lastPxPerTile, bodyType, _direction);
        }

        // 2. Draw worn layers BELOW Head (DrawOrder < 350 or shellRenderedBehindHead, innermost to outermost)
        if (!hideAllApparel)
        {
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var layer = _wornLayers[i];
                bool isSouthPack = _direction == "south" && !layer.IsWeapon && layer.Def.Apparel?.IsRenderAsPack == true;
                if (layer.IsVisible && !isSouthPack && IsBelowHead(layer))
                    DrawSingleWornLayer(layer, cx, cy, bodyType, flipH, equipOpacity);
            }
        }

        // 3. Draw HEAD base RIGHT BETWEEN body apparel and headgear/eye covers!
        bool hasCustomHead = activePreset != null && DrawAlienHeadOnly(activePreset, cx, cy, _lastPxPerTile, lookupDir, flipH, showBaseline);
        bool hasExtractedHead = !hasCustomHead && !string.IsNullOrWhiteSpace(_settings.ExtractedVanillaTexturesPath) &&
                                DrawExtractedVanillaHeadOnly(_settings.ExtractedVanillaTexturesPath, cx, cy, _lastPxPerTile, lookupDir, flipH);
        if (!hasCustomHead && !hasExtractedHead && !hasCustomBody)
        {
            DrawFriendlyPawnHeadOnly(cx, cy, _lastPxPerTile, _direction);
        }

        // 4. Draw worn layers ABOVE Head (Overhead=400, EyeCover=500, custom >=350, Weapon=600)
        if (!hideAllApparel)
        {
            for (int i = _wornLayers.Count - 1; i >= 0; i--)
            {
                var layer = _wornLayers[i];
                bool isSouthPack = _direction == "south" && !layer.IsWeapon && layer.Def.Apparel?.IsRenderAsPack == true;
                if (layer.IsVisible && !isSouthPack && !IsBelowHead(layer))
                    DrawSingleWornLayer(layer, cx, cy, bodyType, flipH, equipOpacity);
            }
        }

        // Draw selection highlight on top of everything so it's never occluded
        if (!hideAllApparel && _selectedLayer != null && _selectedLayer.IsVisible && !_selectedLayer.LastHitRect.IsEmpty)
        {
            DrawSelectionBox(_selectedLayer.LastHitRect);
        }
    }

    private static bool IsBelowHead(EquippedLayerState layer) =>
        !layer.IsWeapon && !layer.IsHeadgear && (layer.DrawOrder < 350 || layer.RenderBehindHead);

    private void DrawSingleWornLayer(EquippedLayerState layer, double cx, double cy, string bodyType, bool flipH, double equipOpacity)
    {
        layer.LastHitRect = Rect.Empty;
        if (layer.IsWeapon)
        {
            var tex = layer.Def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_single" && t.Exists)
                ?? layer.Def.ResolvedTextures.FirstOrDefault(t => t.Exists);
            if (tex == null || !tex.Exists) return;
            var bmp = _imageReader.LoadBitmap(tex.FullFilePath);
            if (bmp == null) return;

            double w = layer.Scale * _lastPxPerTile;
            double h = w;
            double handX = _direction switch { "east" => 0.25, "west" => -0.25, _ => 0.22 };
            double ex = cx + (handX + layer.OffsetX) * _lastPxPerTile;
            double ey = cy + 0.05 * _lastPxPerTile - layer.OffsetZ * _lastPxPerTile;
            AddImage(bmp, ex, ey, w, h, equipOpacity, flipH, layer.AngleDeg);
            layer.LastHitRect = new Rect(ex - w / 2, ey - h / 2, w, h);
        }
        else
        {
            var tex = PickWornTexture(layer.Def, bodyType, _direction, out bool mirror);
            if (tex == null || !tex.Exists) return;
            var bmp = _imageReader.LoadBitmap(tex.FullFilePath);
            if (bmp == null) return;

            double w = 1.5 * layer.Scale * _lastPxPerTile;
            double h = w;
            double anchorY = layer.IsHeadgear ? -0.34 * _lastPxPerTile : 0.0;
            double ex = cx + layer.OffsetX * _lastPxPerTile;
            double ey = cy + anchorY - layer.OffsetZ * _lastPxPerTile;
            AddImage(bmp, ex, ey, w, h, equipOpacity, mirror, 0);
            layer.LastHitRect = new Rect(ex - w / 2, ey - h / 2, w, h);
        }
    }

    private bool DrawAlienBodyOnly(
        AlienBackdropPreset preset,
        double cx, double cy, double pxPerTile,
        string bodyType, string lookupDir, bool flipH, bool showBaseline)
    {
        var bodyPath = ResolvePng(preset.BodyTexturePrefixOrFile, bodyType, lookupDir);
        if (bodyPath == null || _imageReader.LoadBitmap(bodyPath) is not { } bBmp)
            return false;

        double bw = preset.BodyDrawSizeX * pxPerTile;
        double bh = preset.BodyDrawSizeY * pxPerTile;
        AddImage(bBmp, cx, cy, bw, bh, 1.0, flipH, 0);
        if (showBaseline)
            DrawTextureBaselineGuide(bodyPath, cx, cy, bw, bh, Color.FromArgb(200, 52, 211, 153));
        return true;
    }

    private bool DrawAlienHeadOnly(
        AlienBackdropPreset preset,
        double cx, double cy, double pxPerTile,
        string lookupDir, bool flipH, bool showBaseline)
    {
        var headPath = ResolvePng(preset.HeadTexturePrefixOrFile, null, lookupDir);
        if (headPath == null || _imageReader.LoadBitmap(headPath) is not { } hBmp)
            return false;

        double hw = preset.HeadDrawSizeX * pxPerTile;
        double hh = preset.HeadDrawSizeY * pxPerTile;
        double hx = cx + preset.HeadOffsetX * pxPerTile;
        double hy = cy - preset.HeadOffsetY * pxPerTile;
        AddImage(hBmp, hx, hy, hw, hh, 1.0, flipH, 0);
        if (showBaseline)
            DrawTextureBaselineGuide(headPath, hx, hy, hw, hh, Color.FromArgb(180, 251, 191, 36));
        return true;
    }

    private void DrawTextureBaselineGuide(string pngPath, double cx, double cy, double drawW, double drawH, Color color)
    {
        var metrics = _imageReader.ReadMetrics(pngPath);
        if (metrics == null || !metrics.HasVisiblePixels || metrics.PixelWidth <= 0 || metrics.PixelHeight <= 0)
            return;

        double left = (cx - drawW / 2.0) + (double)metrics.ContentMinX / metrics.PixelWidth * drawW;
        double top = (cy - drawH / 2.0) + (double)metrics.ContentMinY / metrics.PixelHeight * drawH;
        double w = metrics.FillW * drawW;
        double h = metrics.FillH * drawH;

        var rect = new Rectangle
        {
            Width = Math.Max(2, w),
            Height = Math.Max(2, h),
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 1.4,
            StrokeDashArray = new DoubleCollection { 5, 3 },
            IsHitTestVisible = false
        };
        Canvas.SetLeft(rect, left);
        Canvas.SetTop(rect, top);
        StageCanvas.Children.Add(rect);

        // Center baseline crosshair of the alien body/head
        double midX = left + w / 2.0;
        double midY = top + h / 2.0;
        var brush = new SolidColorBrush(Color.FromArgb(140, color.R, color.G, color.B));
        StageCanvas.Children.Add(new Line { X1 = midX, Y1 = top - 10, X2 = midX, Y2 = top + h + 10, Stroke = brush, StrokeThickness = 1, IsHitTestVisible = false });
        StageCanvas.Children.Add(new Line { X1 = left - 10, Y1 = midY, X2 = left + w + 10, Y2 = midY, Stroke = brush, StrokeThickness = 1, IsHitTestVisible = false });
    }

    private bool DrawExtractedVanillaBodyOnly(string root, double cx, double cy, double pxPerTile, string bodyType, string lookupDir, bool flipH, bool showBaseline)
    {
        var texRoot = Directory.Exists(System.IO.Path.Combine(root, "Textures")) ? System.IO.Path.Combine(root, "Textures") : root;
        var bodyPath = System.IO.Path.Combine(texRoot, "Things", "Pawn", "Humanlike", "Bodies", $"Naked_{bodyType}_{lookupDir}.png");
        if (!File.Exists(bodyPath) || _imageReader.LoadBitmap(bodyPath) is not { } bBmp)
            return false;

        double size = 1.5 * pxPerTile;
        AddImage(bBmp, cx, cy, size, size, 1.0, flipH, 0);
        if (showBaseline)
            DrawTextureBaselineGuide(bodyPath, cx, cy, size, size, Color.FromArgb(200, 52, 211, 153));
        return true;
    }

    private bool DrawExtractedVanillaHeadOnly(string root, double cx, double cy, double pxPerTile, string lookupDir, bool flipH)
    {
        var texRoot = Directory.Exists(System.IO.Path.Combine(root, "Textures")) ? System.IO.Path.Combine(root, "Textures") : root;
        var headPath = System.IO.Path.Combine(texRoot, "Things", "Pawn", "Humanlike", "Heads", "Male", $"Male_Average_Normal_{lookupDir}.png");
        if (!File.Exists(headPath) || _imageReader.LoadBitmap(headPath) is not { } hBmp)
            return false;

        double size = 1.5 * pxPerTile;
        AddImage(hBmp, cx, cy - 0.34 * pxPerTile, size, size, 1.0, flipH, 0);
        return true;
    }

    private void DrawSelectionBox(Rect r)
    {
        var rect = new Rectangle
        {
            Width = Math.Max(4, r.Width),
            Height = Math.Max(4, r.Height),
            Stroke = new SolidColorBrush(Color.FromArgb(230, 79, 163, 255)),
            StrokeThickness = 1.8,
            StrokeDashArray = new DoubleCollection { 6, 3 },
            IsHitTestVisible = false
        };
        Canvas.SetLeft(rect, r.Left);
        Canvas.SetTop(rect, r.Top);
        StageCanvas.Children.Add(rect);
    }

    private void DrawFriendlyPawnBodyOnly(double cx, double cy, double pxPerTile, string bodyType, string direction)
    {
        var bodyFill = new SolidColorBrush(Color.FromRgb(218, 180, 146));
        var outline = new SolidColorBrush(Color.FromRgb(58, 45, 36));

        (double bw, double bh) = bodyType switch
        {
            "Thin" => (0.36, 0.62),
            "Female" => (0.42, 0.62),
            "Hulk" => (0.64, 0.72),
            "Fat" => (0.66, 0.66),
            _ => (0.48, 0.64)
        };
        if (direction is "east" or "west") bw *= 0.78;

        double torsoW = bw * pxPerTile;
        double torsoH = bh * pxPerTile;
        var torso = new Rectangle
        {
            Width = torsoW, Height = torsoH,
            RadiusX = torsoW * 0.42, RadiusY = torsoW * 0.35,
            Fill = bodyFill, Stroke = outline, StrokeThickness = 2.0,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(torso, cx - torsoW / 2.0);
        Canvas.SetTop(torso, cy - torsoH / 2.0 + 0.12 * pxPerTile);
        StageCanvas.Children.Add(torso);
    }

    private void DrawFriendlyPawnHeadOnly(double cx, double cy, double pxPerTile, string direction)
    {
        var skinFill = new SolidColorBrush(Color.FromRgb(234, 198, 164));
        var outline = new SolidColorBrush(Color.FromRgb(58, 45, 36));

        double headD = 0.48 * pxPerTile;
        double headCy = cy - 0.34 * pxPerTile;
        var head = new Ellipse
        {
            Width = headD, Height = headD,
            Fill = skinFill, Stroke = outline, StrokeThickness = 2.0,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(head, cx - headD / 2.0);
        Canvas.SetTop(head, headCy - headD / 2.0);
        StageCanvas.Children.Add(head);

        if (direction != "north")
        {
            double eyeY = headCy + 0.03 * pxPerTile;
            var eyeBrush = new SolidColorBrush(Color.FromRgb(30, 30, 34));
            if (direction == "south")
            {
                DrawEye(cx - 0.08 * pxPerTile, eyeY, eyeBrush);
                DrawEye(cx + 0.08 * pxPerTile, eyeY, eyeBrush);
            }
            else if (direction == "east") DrawEye(cx + 0.13 * pxPerTile, eyeY, eyeBrush);
            else if (direction == "west") DrawEye(cx - 0.13 * pxPerTile, eyeY, eyeBrush);
        }
    }

    private void DrawEye(double x, double y, Brush brush)
    {
        var e = new Ellipse { Width = 6, Height = 7, Fill = brush, IsHitTestVisible = false };
        Canvas.SetLeft(e, x - 3);
        Canvas.SetTop(e, y - 3.5);
        StageCanvas.Children.Add(e);
    }

    private void DrawSubtleGrid(double cx, double cy, double pxPerTile)
    {
        var brush = new SolidColorBrush(Color.FromArgb(28, 148, 163, 184));
        int cols = (int)Math.Ceiling(StageCanvas.ActualWidth / (2 * pxPerTile)) + 1;
        int rows = (int)Math.Ceiling(StageCanvas.ActualHeight / (2 * pxPerTile)) + 1;
        for (int i = -cols; i <= cols; i++)
        {
            double x = cx + i * pxPerTile;
            StageCanvas.Children.Add(new Line { X1 = x, Y1 = 0, X2 = x, Y2 = StageCanvas.ActualHeight, Stroke = brush, StrokeThickness = 1, IsHitTestVisible = false });
        }
        for (int j = -rows; j <= rows; j++)
        {
            double y = cy + j * pxPerTile;
            StageCanvas.Children.Add(new Line { X1 = 0, Y1 = y, X2 = StageCanvas.ActualWidth, Y2 = y, Stroke = brush, StrokeThickness = 1, IsHitTestVisible = false });
        }

        var box = new Rectangle
        {
            Width = 1.5 * pxPerTile,
            Height = 1.5 * pxPerTile,
            Stroke = new SolidColorBrush(Color.FromArgb(70, 148, 163, 184)),
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 4, 4 },
            IsHitTestVisible = false
        };
        Canvas.SetLeft(box, cx - 0.75 * pxPerTile);
        Canvas.SetTop(box, cy - 0.75 * pxPerTile);
        StageCanvas.Children.Add(box);
    }

    private static string? ResolvePng(string? prefixOrFile, string? bodyType, string dir)
    {
        if (string.IsNullOrWhiteSpace(prefixOrFile)) return null;
        if (File.Exists(prefixOrFile))
        {
            var fileDir = System.IO.Path.GetDirectoryName(prefixOrFile) ?? string.Empty;
            var stem = System.IO.Path.GetFileNameWithoutExtension(prefixOrFile);
            foreach (var sfx in new[] { "_south", "_north", "_east", "_west" })
            {
                if (stem.EndsWith(sfx, StringComparison.OrdinalIgnoreCase))
                {
                    var cand = System.IO.Path.Combine(fileDir, $"{stem[..^sfx.Length]}_{dir}.png");
                    if (File.Exists(cand)) return cand;
                }
            }
            return prefixOrFile;
        }
        if (!string.IsNullOrEmpty(bodyType) && File.Exists($"{prefixOrFile}_{bodyType}_{dir}.png"))
            return $"{prefixOrFile}_{bodyType}_{dir}.png";
        if (File.Exists($"{prefixOrFile}_{dir}.png"))
            return $"{prefixOrFile}_{dir}.png";
        return File.Exists($"{prefixOrFile}.png") ? $"{prefixOrFile}.png" : null;
    }

    private void AddImage(ImageSource bmp, double cx, double cy, double w, double h, double opacity, bool flipH, double angleDeg)
    {
        var img = new Image
        {
            Source = bmp,
            Width = Math.Max(1, w),
            Height = Math.Max(1, h),
            Stretch = Stretch.Fill,
            Opacity = opacity,
            RenderTransformOrigin = new Point(0.5, 0.5),
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var group = new TransformGroup();
        if (flipH) group.Children.Add(new ScaleTransform(-1, 1));
        if (Math.Abs(angleDeg) > 0.01) group.Children.Add(new RotateTransform(angleDeg));
        img.RenderTransform = group;

        Canvas.SetLeft(img, cx - w / 2.0);
        Canvas.SetTop(img, cy - h / 2.0);
        StageCanvas.Children.Add(img);
    }

    private static ResolvedTextureFile? PickWornTexture(DefRecord def, string bodyType, string dir, out bool mirror)
    {
        mirror = false;
        bool isWest = dir == "west";
        string lookup = isWest ? "east" : dir;

        // 1. Exact selected bodyType (supports custom alien body types!)
        var exact = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"worn_{bodyType}_{dir}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (exact != null) return exact;
        if (isWest)
        {
            var eBody = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"worn_{bodyType}_east", StringComparison.OrdinalIgnoreCase) && t.Exists);
            if (eBody != null) { mirror = true; return eBody; }
        }

        // 2. Non-body-typed worn_{dir} (headgear, belts, capes, alien-only single-body apparel)
        var head = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals($"worn_{dir}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (head != null) return head;
        if (isWest)
        {
            var hEast = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.Equals("worn_east", StringComparison.OrdinalIgnoreCase) && t.Exists);
            if (hEast != null) { mirror = true; return hEast; }
        }

        // 3. Fallback to any available bodyType for the requested direction (helpful when trying humanlike clothes on an alien body!)
        var anyDir = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.StartsWith("worn_", StringComparison.OrdinalIgnoreCase) && t.LogicalKey.EndsWith($"_{lookup}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (anyDir != null)
        {
            mirror = isWest;
            return anyDir;
        }

        return null;
    }

    private static T? FindAncestorDataContext<T>(DependencyObject? current) where T : class
    {
        while (current != null)
        {
            if (current is FrameworkElement fe && fe.DataContext is T found)
                return found;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
