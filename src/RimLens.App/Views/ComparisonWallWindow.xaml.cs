using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RimLens.App.Services;
using RimLens.Core.Models;

namespace RimLens.App.Views;

public partial class ComparisonWallWindow : Window
{
    private readonly List<DefRecord> _defs;
    private readonly WpfImageMetricsReader _imageReader;
    private readonly Action<DefRecord>? _onSelectDef;

    public ComparisonWallWindow(List<DefRecord> defs, WpfImageMetricsReader imageReader, Action<DefRecord>? onSelectDef = null)
    {
        InitializeComponent();
        _defs = defs;
        _imageReader = imageReader;
        _onSelectDef = onSelectDef;
        Loaded += (_, _) => RebuildWall();
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e) => RebuildWall();

    private void OnZoomChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ZoomLabel != null)
            ZoomLabel.Text = $"{ZoomSlider.Value:0} px/格";
        if (IsLoaded)
            RebuildWall();
    }

    private void RebuildWall()
    {
        if (CardsPanel == null) return;
        CardsPanel.Children.Clear();

        double pxPerTile = ZoomSlider.Value;
        string catTag = (CategoryCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        bool onlyAnomaly = OnlyAnomalyCheck.IsChecked == true;

        var filtered = _defs.Where(d =>
        {
            bool catOk = catTag switch
            {
                "Weapon" => d.Category == DefCategory.Weapon,
                "Apparel" => d.Category == DefCategory.Apparel,
                "Animal" => d.PawnKind?.KindCategory == PawnKindCategory.Animal,
                "Mechanoid" => d.PawnKind?.KindCategory == PawnKindCategory.Mechanoid,
                "Item" => d.Category == DefCategory.Item,
                "BuildingPlant" => d.Category is DefCategory.Building or DefCategory.Plant,
                _ => true
            };
            if (!catOk) return false;

            var tex = PickPrimaryTexture(d);
            if (tex == null || !tex.Exists) return false;

            if (onlyAnomaly)
            {
                return d.Diagnostics.Any(diag => diag.Category == "Scale");
            }
            return true;
        });

        foreach (var def in filtered)
        {
            var tex = PickPrimaryTexture(def)!;
            var bmp = _imageReader.LoadBitmap(tex.FullFilePath);
            if (bmp == null) continue;

            bool hasScaleWarn = def.Diagnostics.Any(x => x.Category == "Scale");
            bool hasErr = def.ErrorCount > 0;

            var ds = def.Graphic?.DrawSize ?? Vec2.One;
            double drawW = Math.Clamp(ds.X * pxPerTile, 12, pxPerTile * 2.2);
            double drawH = Math.Clamp(ds.Y * pxPerTile, 12, pxPerTile * 2.2);
            double boxSize = Math.Max(pxPerTile * 1.45, Math.Max(drawW, drawH) + 12);

            var cardBorder = new Border
            {
                Width = Math.Max(156, boxSize + 16),
                Margin = new Thickness(6),
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(6),
                Background = (Brush)FindResource("BgPanelBrush"),
                BorderThickness = new Thickness(hasErr || hasScaleWarn ? 1.8 : 1.0),
                BorderBrush = hasErr
                    ? (Brush)FindResource("ErrorBrush")
                    : hasScaleWarn
                        ? (Brush)FindResource("WarningBrush")
                        : (Brush)FindResource("BorderBrush"),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var stack = new StackPanel();
            var canvas = new Canvas
            {
                Width = boxSize,
                Height = boxSize,
                Background = new SolidColorBrush(Color.FromRgb(17, 19, 24)),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            // 1x1 reference tile box
            var tileRect = new Rectangle
            {
                Width = pxPerTile,
                Height = pxPerTile,
                Stroke = new SolidColorBrush(Color.FromArgb(110, 148, 163, 184)),
                StrokeThickness = 1.0,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            Canvas.SetLeft(tileRect, (boxSize - pxPerTile) / 2.0);
            Canvas.SetTop(tileRect, (boxSize - pxPerTile) / 2.0);
            canvas.Children.Add(tileRect);

            var img = new Image
            {
                Source = bmp,
                Width = drawW,
                Height = drawH,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(img, (boxSize - drawW) / 2.0);
            Canvas.SetTop(img, (boxSize - drawH) / 2.0);
            canvas.Children.Add(img);

            stack.Children.Add(canvas);

            stack.Children.Add(new TextBlock
            {
                Text = def.DefName ?? def.Label,
                FontWeight = FontWeights.SemiBold,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 6, 0, 2)
            });

            string effText = tex.Metrics is { HasVisiblePixels: true } m
                ? $"有效 {ds.X * m.FillW:0.00}×{ds.Y * m.FillH:0.00} 格"
                : $"{bmp.PixelWidth}×{bmp.PixelHeight}px";

            stack.Children.Add(new TextBlock
            {
                Text = $"drawSize {ds.X:0.##}×{ds.Y:0.##} | {effText}",
                FontSize = 10.5,
                Foreground = hasScaleWarn
                    ? (Brush)FindResource("WarningBrush")
                    : (Brush)FindResource("TextSecondaryBrush")
            });

            cardBorder.Child = stack;
            cardBorder.MouseLeftButtonDown += (_, _) =>
            {
                _onSelectDef?.Invoke(def);
                Owner?.Activate();
            };

            CardsPanel.Children.Add(cardBorder);
        }
    }

    private static ResolvedTextureFile? PickPrimaryTexture(DefRecord def) =>
        def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_single" && t.Exists)
        ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_south" && t.Exists)
        ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.StartsWith("stack:", StringComparison.OrdinalIgnoreCase) && t.Exists)
        ?? def.ResolvedTextures.FirstOrDefault(t => t.Exists);
}
