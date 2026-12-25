using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RimLens.App.Services;
using RimLens.Core.Models;

namespace RimLens.App.Controls;

public enum PreviewViewMode
{
    SingleGrid,
    PawnOverlay,
    UiIcon
}

public sealed class PreviewRenderRequest
{
    public PreviewViewMode ViewMode { get; set; } = PreviewViewMode.SingleGrid;
    public DefRecord? Def { get; set; }
    public ResolvedTextureFile? OverrideTexture { get; set; }
    public string Direction { get; set; } = "south"; // south, north, east, west
    public string BodyType { get; set; } = "Male";   // Male, Female, Thin, Hulk, Fat
    public bool ShowReferencePawnInGrid { get; set; } = true;
    public bool ShowAlphaBBox { get; set; } = true;

    // Live tweak parameters
    public Vec2 DrawSize { get; set; } = Vec2.One;
    public Vec3 DrawOffset { get; set; } = Vec3.Zero;
    public double UiIconScale { get; set; } = 1.0;
    public double WornScale { get; set; } = 1.0;
    public Vec3 WornOffset { get; set; } = Vec3.Zero;
    public double EquippedAngleOffset { get; set; }
    public double EquippedDistanceOffset { get; set; }

    // Onion-skin opacities
    public double BackdropOpacity { get; set; } = 0.85;
    public double ForegroundOpacity { get; set; } = 1.0;

    // Custom Alien / Extracted Vanilla backdrop
    public AlienBackdropPreset? AlienPreset { get; set; }
    public string? ExtractedVanillaTexturesPath { get; set; }
}

public partial class PreviewCanvasControl : UserControl
{
    private WpfImageMetricsReader? _imageReader;
    private PreviewRenderRequest? _lastRequest;
    private double _lastPxPerTile = 120.0;
    private bool _isDragging;
    private Point _dragStart;

    /// <summary>Fired when the user drags the preview sprite with left mouse (deltaX, deltaZ in RimWorld tiles).</summary>
    public event Action<double, double>? SpriteDragged;

    /// <summary>Fired when the user scrolls the mouse wheel (scaleFactor, isShiftPressed).</summary>
    public event Action<double, bool>? SpriteWheelScaled;

    public PreviewCanvasControl()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
        MouseLeftButtonDown += OnMouseLeftDown;
        MouseMove += OnMouseMoveDrag;
        MouseLeftButtonUp += OnMouseLeftUp;
        MouseWheel += OnMouseWheelZoom;
        Cursor = System.Windows.Input.Cursors.SizeAll;
    }

    private void OnMouseLeftDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_lastRequest?.Def == null) return;
        _isDragging = true;
        _dragStart = e.GetPosition(RenderCanvas);
        CaptureMouse();
    }

    private void OnMouseMoveDrag(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging) return;
        var pos = e.GetPosition(RenderCanvas);
        double dxTile = (pos.X - _dragStart.X) / _lastPxPerTile;
        double dzTile = -(pos.Y - _dragStart.Y) / _lastPxPerTile;
        _dragStart = pos;
        SpriteDragged?.Invoke(dxTile, dzTile);
    }

    private void OnMouseLeftUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            ReleaseMouseCapture();
        }
    }

    private void OnMouseWheelZoom(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (_lastRequest?.Def == null) return;
        double factor = e.Delta > 0 ? 1.04 : 1.0 / 1.04;
        bool shift = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);
        SpriteWheelScaled?.Invoke(factor, shift);
        e.Handled = true;
    }

    public void Initialize(WpfImageMetricsReader imageReader)
    {
        _imageReader = imageReader;
    }

    public void Render(PreviewRenderRequest request)
    {
        _lastRequest = request;
        Redraw();
    }

    public void Redraw()
    {
        RenderCanvas.Children.Clear();
        if (_lastRequest == null || _lastRequest.Def == null || ActualWidth < 20 || ActualHeight < 20)
        {
            EmptyHintText.Visibility = Visibility.Visible;
            OverlayHudText.Text = string.Empty;
            return;
        }

        EmptyHintText.Visibility = Visibility.Collapsed;
        var req = _lastRequest;
        double cx = ActualWidth / 2.0;
        double cy = ActualHeight / 2.0;

        if (req.ViewMode == PreviewViewMode.UiIcon)
        {
            DrawUiIconPreview(req, cx, cy);
            return;
        }

        if (req.ViewMode == PreviewViewMode.PawnOverlay)
        {
            DrawPawnOverlayPreview(req, cx, cy);
            return;
        }

        DrawSingleGridPreview(req, cx, cy);
    }

    private void DrawSingleGridPreview(PreviewRenderRequest req, double cx, double cy)
    {
        var def = req.Def!;
        double spanTiles = Math.Max(2.2, Math.Max(def.BuildingSize.X, def.BuildingSize.Y) + 1.2);
        spanTiles = Math.Max(spanTiles, Math.Max(req.DrawSize.X, req.DrawSize.Y) + 0.8);
        double pxPerTile = Math.Min(ActualWidth, ActualHeight) / spanTiles;
        pxPerTile = Math.Clamp(pxPerTile, 28, 180);
        _lastPxPerTile = pxPerTile;

        OverlayHudText.Text = $"单品网格 | 1 格 = {pxPerTile:0}px | drawSize = ({req.DrawSize.X:0.00}, {req.DrawSize.Y:0.00})";

        DrawTileGrid(cx, cy, pxPerTile);

        // Building footprint box if > 1x1
        if (def.BuildingSize.X > 1 || def.BuildingSize.Y > 1)
        {
            DrawDashedRect(cx, cy, def.BuildingSize.X * pxPerTile, def.BuildingSize.Y * pxPerTile,
                Color.FromArgb(140, 251, 191, 36), 1.5);
        }
        else
        {
            // Standard 1x1 tile frame
            DrawDashedRect(cx, cy, pxPerTile, pxPerTile, Color.FromArgb(110, 156, 163, 175), 1.0);
        }

        // Optional standard pawn reference outline (1.5 x 1.5 tile)
        if (req.ShowReferencePawnInGrid)
        {
            DrawBuiltInPawnSilhouette(cx, cy, pxPerTile, "Male", "south", 0.28);
        }

        var tex = req.OverrideTexture ?? PickGroundTexture(def);
        if (tex == null || !tex.Exists)
        {
            EmptyHintText.Text = "当前 Def 没有可用的本地地面贴图";
            EmptyHintText.Visibility = Visibility.Visible;
            return;
        }

        double w = req.DrawSize.X * pxPerTile;
        double h = req.DrawSize.Y * pxPerTile;
        // RimWorld +X is East (right), +Z is North (up -> negative screen Y)
        double drawCx = cx + req.DrawOffset.X * pxPerTile;
        double drawCy = cy - req.DrawOffset.Z * pxPerTile;

        var bmp = _imageReader?.LoadBitmap(tex.FullFilePath);
        if (bmp != null)
        {
            var img = new Image
            {
                Source = bmp,
                Width = w,
                Height = h,
                Stretch = Stretch.Fill,
                Opacity = req.ForegroundOpacity
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(img, drawCx - w / 2.0);
            Canvas.SetTop(img, drawCy - h / 2.0);
            RenderCanvas.Children.Add(img);
        }

        // Blue dashed box: drawSize frame
        DrawDashedRect(drawCx, drawCy, w, h, Color.FromArgb(200, 79, 163, 255), 1.3);

        // Green dashed box: Alpha content bounding box
        if (req.ShowAlphaBBox && tex.Metrics is { HasVisiblePixels: true } m)
        {
            double bx = (drawCx - w / 2.0) + (double)m.ContentMinX / m.PixelWidth * w;
            double by = (drawCy - h / 2.0) + (double)m.ContentMinY / m.PixelHeight * h;
            double bw = m.FillW * w;
            double bh = m.FillH * h;
            var rect = new Rectangle
            {
                Width = Math.Max(1, bw),
                Height = Math.Max(1, bh),
                Stroke = new SolidColorBrush(Color.FromArgb(220, 52, 211, 153)),
                StrokeThickness = 1.3,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            Canvas.SetLeft(rect, bx);
            Canvas.SetTop(rect, by);
            RenderCanvas.Children.Add(rect);
        }
    }

    private void DrawPawnOverlayPreview(PreviewRenderRequest req, double cx, double cy)
    {
        var def = req.Def!;
        double pxPerTile = Math.Min(ActualWidth, ActualHeight) / 2.4;
        pxPerTile = Math.Clamp(pxPerTile, 60, 190);
        _lastPxPerTile = pxPerTile;

        string backdropLabel = req.AlienPreset != null
            ? $"外星人预设: {req.AlienPreset.Name}"
            : !string.IsNullOrWhiteSpace(req.ExtractedVanillaTexturesPath)
                ? "外部原版贴图"
                : $"内置标准底图 ({req.BodyType})";

        OverlayHudText.Text = $"小人叠加 | 朝向: {req.Direction} | {backdropLabel} | 1.5×1.5 格基准";

        DrawTileGrid(cx, cy, pxPerTile);
        DrawDashedRect(cx, cy, 1.5 * pxPerTile, 1.5 * pxPerTile, Color.FromArgb(110, 156, 163, 175), 1.0);

        bool flipHorizontal = req.Direction.Equals("west", StringComparison.OrdinalIgnoreCase);
        string lookupDir = flipHorizontal ? "east" : req.Direction.ToLowerInvariant();

        // 1. Draw Backdrop (Alien preset > Extracted Vanilla > Built-in calibrated silhouette)
        bool drewCustomBackdrop = false;
        if (req.AlienPreset != null)
        {
            drewCustomBackdrop = DrawAlienBackdrop(req.AlienPreset, cx, cy, pxPerTile, req.BodyType, lookupDir, flipHorizontal, req.BackdropOpacity);
        }
        else if (!string.IsNullOrWhiteSpace(req.ExtractedVanillaTexturesPath))
        {
            drewCustomBackdrop = DrawExtractedVanillaPawn(req.ExtractedVanillaTexturesPath, cx, cy, pxPerTile, req.BodyType, lookupDir, flipHorizontal, req.BackdropOpacity);
        }

        if (!drewCustomBackdrop)
        {
            DrawBuiltInPawnSilhouette(cx, cy, pxPerTile, req.BodyType, req.Direction, req.BackdropOpacity);
        }

        // 2. Draw Foreground (Worn Apparel / Headgear / Held Weapon / Fallback Ground Graphic)
        if (def.Apparel != null)
        {
            var wornTex = PickWornTexture(def, req.BodyType, req.Direction, out bool mirror);
            if (wornTex != null && wornTex.Exists)
            {
                var bmp = _imageReader?.LoadBitmap(wornTex.FullFilePath);
                if (bmp != null)
                {
                    // RimWorld worn apparel & headgear base mesh is ~1.5 x 1.5 tiles
                    double baseTile = 1.5 * req.WornScale;
                    double w = baseTile * pxPerTile;
                    double h = baseTile * pxPerTile;
                    // Headgear sits at head anchor (~+0.34 tile north in RimWorld)
                    double anchorYOffset = def.Apparel.IsHeadgear ? -0.34 * pxPerTile : 0.0;
                    double drawCx = cx + req.WornOffset.X * pxPerTile;
                    double drawCy = cy + anchorYOffset - req.WornOffset.Z * pxPerTile;

                    AddImageToCanvas(bmp, drawCx, drawCy, w, h, req.ForegroundOpacity, mirror, 0);
                    DrawDashedRect(drawCx, drawCy, w, h, Color.FromArgb(180, 79, 163, 255), 1.1);
                }
            }
            else
            {
                EmptyHintText.Text = $"未找到 {req.BodyType} / {req.Direction} 穿戴贴图";
                EmptyHintText.Visibility = Visibility.Visible;
            }
        }
        else if (def.Category == DefCategory.Weapon)
        {
            var wepTex = req.OverrideTexture ?? PickGroundTexture(def);
            if (wepTex != null && wepTex.Exists)
            {
                var bmp = _imageReader?.LoadBitmap(wepTex.FullFilePath);
                if (bmp != null)
                {
                    double w = req.DrawSize.X * pxPerTile;
                    double h = req.DrawSize.Y * pxPerTile;
                    double handX = req.Direction switch
                    {
                        "east" => 0.25,
                        "west" => -0.25,
                        _ => 0.22
                    };
                    double handY = 0.05;
                    double drawCx = cx + (handX + req.EquippedDistanceOffset) * pxPerTile;
                    double drawCy = cy + handY * pxPerTile;
                    AddImageToCanvas(bmp, drawCx, drawCy, w, h, req.ForegroundOpacity, flipHorizontal, req.EquippedAngleOffset);
                }
            }
        }
        else
        {
            var tex = req.OverrideTexture ?? PickGroundTexture(def);
            if (tex != null && tex.Exists)
            {
                var bmp = _imageReader?.LoadBitmap(tex.FullFilePath);
                if (bmp != null)
                {
                    double w = req.DrawSize.X * pxPerTile;
                    double h = req.DrawSize.Y * pxPerTile;
                    AddImageToCanvas(bmp, cx + req.DrawOffset.X * pxPerTile, cy - req.DrawOffset.Z * pxPerTile, w, h, req.ForegroundOpacity, false, 0);
                }
            }
        }
    }

    private void DrawUiIconPreview(PreviewRenderRequest req, double cx, double cy)
    {
        var def = req.Def!;
        var tex = def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "uiIcon")
                  ?? req.OverrideTexture
                  ?? PickGroundTexture(def);

        const double slotSize = 128.0; // 2x magnification of 64x64 RimWorld HUD slot
        OverlayHudText.Text = $"UI 图标预览 (2× 放大) | uiIconScale = {req.UiIconScale:0.00}";

        var slot = new Border
        {
            Width = slotSize,
            Height = slotSize,
            Background = new SolidColorBrush(Color.FromRgb(34, 38, 46)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(96, 165, 250)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6)
        };
        Canvas.SetLeft(slot, cx - slotSize / 2.0);
        Canvas.SetTop(slot, cy - slotSize / 2.0);
        RenderCanvas.Children.Add(slot);

        if (tex == null || !tex.Exists)
        {
            EmptyHintText.Text = "无可用 UI 图标贴图";
            EmptyHintText.Visibility = Visibility.Visible;
            return;
        }

        var bmp = _imageReader?.LoadBitmap(tex.FullFilePath);
        if (bmp != null)
        {
            double drawW = slotSize * 0.85 * req.UiIconScale;
            double drawH = drawW;
            if (bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
            {
                double aspect = (double)bmp.PixelWidth / bmp.PixelHeight;
                if (aspect > 1) drawH = drawW / aspect;
                else drawW = drawH * aspect;
            }
            AddImageToCanvas(bmp, cx, cy, drawW, drawH, 1.0, false, 0);
        }
    }

    private bool DrawAlienBackdrop(
        AlienBackdropPreset preset,
        double cx, double cy, double pxPerTile,
        string bodyType, string lookupDir, bool flipH, double opacity)
    {
        bool any = false;
        var bodyPath = ResolveDirectionalOrDirectPng(preset.BodyTexturePrefixOrFile, bodyType, lookupDir);
        if (bodyPath != null)
        {
            var bmp = _imageReader?.LoadBitmap(bodyPath);
            if (bmp != null)
            {
                AddImageToCanvas(bmp, cx, cy, preset.BodyDrawSizeX * pxPerTile, preset.BodyDrawSizeY * pxPerTile, opacity, flipH, 0);
                any = true;
            }
        }

        var headPath = ResolveDirectionalOrDirectPng(preset.HeadTexturePrefixOrFile, null, lookupDir);
        if (headPath != null)
        {
            var bmp = _imageReader?.LoadBitmap(headPath);
            if (bmp != null)
            {
                double hx = cx + preset.HeadOffsetX * pxPerTile;
                double hy = cy - preset.HeadOffsetY * pxPerTile;
                AddImageToCanvas(bmp, hx, hy, preset.HeadDrawSizeX * pxPerTile, preset.HeadDrawSizeY * pxPerTile, opacity, flipH, 0);
                any = true;
            }
        }

        return any;
    }

    private bool DrawExtractedVanillaPawn(
        string extractedRoot,
        double cx, double cy, double pxPerTile,
        string bodyType, string lookupDir, bool flipH, double opacity)
    {
        var texRoot = Directory.Exists(System.IO.Path.Combine(extractedRoot, "Textures"))
            ? System.IO.Path.Combine(extractedRoot, "Textures")
            : extractedRoot;

        var bodyPath = System.IO.Path.Combine(texRoot, "Things", "Pawn", "Humanlike", "Bodies", $"Naked_{bodyType}_{lookupDir}.png");
        if (!File.Exists(bodyPath))
            return false;

        var bodyBmp = _imageReader?.LoadBitmap(bodyPath);
        if (bodyBmp == null)
            return false;

        AddImageToCanvas(bodyBmp, cx, cy, 1.5 * pxPerTile, 1.5 * pxPerTile, opacity, flipH, 0);

        var headCandidates = new[]
        {
            System.IO.Path.Combine(texRoot, "Things", "Pawn", "Humanlike", "Heads", "Male", $"Male_Average_Normal_{lookupDir}.png"),
            System.IO.Path.Combine(texRoot, "Things", "Pawn", "Humanlike", "Heads", $"Male_Average_Normal_{lookupDir}.png")
        };
        var headPath = headCandidates.FirstOrDefault(File.Exists);
        if (headPath != null)
        {
            var headBmp = _imageReader?.LoadBitmap(headPath);
            if (headBmp != null)
            {
                AddImageToCanvas(headBmp, cx, cy - 0.34 * pxPerTile, 1.5 * pxPerTile, 1.5 * pxPerTile, opacity, flipH, 0);
            }
        }
        return true;
    }

    private static string? ResolveDirectionalOrDirectPng(string? prefixOrFile, string? bodyType, string dir)
    {
        if (string.IsNullOrWhiteSpace(prefixOrFile))
            return null;

        if (File.Exists(prefixOrFile))
        {
            // Try matching sibling directional variant first (e.g. replace _south.png with _{dir}.png)
            var fileDir = System.IO.Path.GetDirectoryName(prefixOrFile) ?? string.Empty;
            var nameNoExt = System.IO.Path.GetFileNameWithoutExtension(prefixOrFile);
            foreach (var suffix in new[] { "_south", "_north", "_east", "_west" })
            {
                if (nameNoExt.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    var stem = nameNoExt[..^suffix.Length];
                    var candidate = System.IO.Path.Combine(fileDir, $"{stem}_{dir}.png");
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
            return prefixOrFile;
        }

        // Prefix without extension
        if (!string.IsNullOrWhiteSpace(bodyType))
        {
            var bodyCand = $"{prefixOrFile}_{bodyType}_{dir}.png";
            if (File.Exists(bodyCand)) return bodyCand;
        }
        var dirCand = $"{prefixOrFile}_{dir}.png";
        if (File.Exists(dirCand)) return dirCand;

        var directCand = $"{prefixOrFile}.png";
        return File.Exists(directCand) ? directCand : null;
    }

    /// <summary>
    /// Draws a RimWorld-calibrated 1.5x1.5 tile humanlike silhouette for all 5 vanilla body types and 4 directions.
    /// </summary>
    private void DrawBuiltInPawnSilhouette(double cx, double cy, double pxPerTile, string bodyType, string direction, double opacity)
    {
        var fill = new SolidColorBrush(Color.FromArgb((byte)(opacity * 115), 148, 163, 184));
        var stroke = new SolidColorBrush(Color.FromArgb((byte)(opacity * 210), 203, 213, 225));

        (double bw, double bh) = bodyType switch
        {
            "Thin" => (0.36, 0.62),
            "Female" => (0.42, 0.62),
            "Hulk" => (0.64, 0.72),
            "Fat" => (0.66, 0.66),
            _ => (0.48, 0.64) // Male
        };

        bool isSide = direction.Equals("east", StringComparison.OrdinalIgnoreCase) ||
                      direction.Equals("west", StringComparison.OrdinalIgnoreCase);
        if (isSide)
            bw *= 0.78;

        // Torso capsule
        double torsoW = bw * pxPerTile;
        double torsoH = bh * pxPerTile;
        var torso = new Rectangle
        {
            Width = torsoW,
            Height = torsoH,
            RadiusX = torsoW * 0.42,
            RadiusY = torsoW * 0.35,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = 1.4
        };
        Canvas.SetLeft(torso, cx - torsoW / 2.0);
        Canvas.SetTop(torso, cy - torsoH / 2.0 + 0.12 * pxPerTile);
        RenderCanvas.Children.Add(torso);

        // Head circle (~0.48 tile diameter, centered at ~0.34 tile above body center)
        double headD = 0.48 * pxPerTile;
        double headCy = cy - 0.34 * pxPerTile;
        var head = new Ellipse
        {
            Width = headD,
            Height = headD,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = 1.4
        };
        Canvas.SetLeft(head, cx - headD / 2.0);
        Canvas.SetTop(head, headCy - headD / 2.0);
        RenderCanvas.Children.Add(head);

        // Direction indicator (eyes / facing tick)
        if (!direction.Equals("north", StringComparison.OrdinalIgnoreCase))
        {
            double eyeY = headCy + 0.03 * pxPerTile;
            var eyeBrush = new SolidColorBrush(Color.FromArgb((byte)(opacity * 220), 30, 41, 59));
            if (direction.Equals("south", StringComparison.OrdinalIgnoreCase))
            {
                DrawDot(cx - 0.08 * pxPerTile, eyeY, 3.5, eyeBrush);
                DrawDot(cx + 0.08 * pxPerTile, eyeY, 3.5, eyeBrush);
            }
            else if (direction.Equals("east", StringComparison.OrdinalIgnoreCase))
            {
                DrawDot(cx + 0.13 * pxPerTile, eyeY, 3.5, eyeBrush);
            }
            else if (direction.Equals("west", StringComparison.OrdinalIgnoreCase))
            {
                DrawDot(cx - 0.13 * pxPerTile, eyeY, 3.5, eyeBrush);
            }
        }
    }

    private void DrawDot(double x, double y, double size, Brush brush)
    {
        var e = new Ellipse { Width = size, Height = size, Fill = brush };
        Canvas.SetLeft(e, x - size / 2.0);
        Canvas.SetTop(e, y - size / 2.0);
        RenderCanvas.Children.Add(e);
    }

    private void DrawTileGrid(double cx, double cy, double pxPerTile)
    {
        var gridBrush = new SolidColorBrush(Color.FromArgb(45, 148, 163, 184));
        var axisBrush = new SolidColorBrush(Color.FromArgb(95, 79, 163, 255));

        int halfCols = (int)Math.Ceiling(ActualWidth / (2 * pxPerTile)) + 1;
        int halfRows = (int)Math.Ceiling(ActualHeight / (2 * pxPerTile)) + 1;

        for (int i = -halfCols; i <= halfCols; i++)
        {
            double x = cx + i * pxPerTile;
            RenderCanvas.Children.Add(new Line
            {
                X1 = x, Y1 = 0, X2 = x, Y2 = ActualHeight,
                Stroke = i == 0 ? axisBrush : gridBrush,
                StrokeThickness = i == 0 ? 1.1 : 0.7
            });
        }
        for (int j = -halfRows; j <= halfRows; j++)
        {
            double y = cy + j * pxPerTile;
            RenderCanvas.Children.Add(new Line
            {
                X1 = 0, Y1 = y, X2 = ActualWidth, Y2 = y,
                Stroke = j == 0 ? axisBrush : gridBrush,
                StrokeThickness = j == 0 ? 1.1 : 0.7
            });
        }
    }

    private void DrawDashedRect(double cx, double cy, double w, double h, Color color, double thickness)
    {
        var rect = new Rectangle
        {
            Width = Math.Max(1, w),
            Height = Math.Max(1, h),
            Stroke = new SolidColorBrush(color),
            StrokeThickness = thickness,
            StrokeDashArray = new DoubleCollection { 5, 3 }
        };
        Canvas.SetLeft(rect, cx - w / 2.0);
        Canvas.SetTop(rect, cy - h / 2.0);
        RenderCanvas.Children.Add(rect);
    }

    private void AddImageToCanvas(ImageSource bmp, double cx, double cy, double w, double h, double opacity, bool flipH, double angleDeg)
    {
        var img = new Image
        {
            Source = bmp,
            Width = Math.Max(1, w),
            Height = Math.Max(1, h),
            Stretch = Stretch.Fill,
            Opacity = Math.Clamp(opacity, 0.0, 1.0),
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        var group = new TransformGroup();
        if (flipH) group.Children.Add(new ScaleTransform(-1, 1));
        if (Math.Abs(angleDeg) > 0.01) group.Children.Add(new RotateTransform(angleDeg));
        img.RenderTransform = group;

        Canvas.SetLeft(img, cx - w / 2.0);
        Canvas.SetTop(img, cy - h / 2.0);
        RenderCanvas.Children.Add(img);
    }

    private static ResolvedTextureFile? PickGroundTexture(DefRecord def) =>
        def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_single" && t.Exists)
        ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey == "graphic_south" && t.Exists)
        ?? def.ResolvedTextures.FirstOrDefault(t => t.LogicalKey.StartsWith("stack:", StringComparison.OrdinalIgnoreCase) && t.Exists)
        ?? def.ResolvedTextures.FirstOrDefault(t => t.Exists);

    private static ResolvedTextureFile? PickWornTexture(DefRecord def, string bodyType, string direction, out bool mirror)
    {
        mirror = false;
        var dir = direction.ToLowerInvariant();
        bool isWest = dir == "west";

        // 1. Exact body + direction
        var exact = def.ResolvedTextures.FirstOrDefault(t =>
            t.LogicalKey.Equals($"worn_{bodyType}_{dir}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (exact != null) return exact;

        // 2. West mirrors East if _west missing
        if (isWest)
        {
            var eastBody = def.ResolvedTextures.FirstOrDefault(t =>
                t.LogicalKey.Equals($"worn_{bodyType}_east", StringComparison.OrdinalIgnoreCase) && t.Exists);
            if (eastBody != null) { mirror = true; return eastBody; }
        }

        // 3. Headgear / non-body-typed worn_{dir}
        var headExact = def.ResolvedTextures.FirstOrDefault(t =>
            t.LogicalKey.Equals($"worn_{dir}", StringComparison.OrdinalIgnoreCase) && t.Exists);
        if (headExact != null) return headExact;

        if (isWest)
        {
            var headEast = def.ResolvedTextures.FirstOrDefault(t =>
                t.LogicalKey.Equals("worn_east", StringComparison.OrdinalIgnoreCase) && t.Exists);
            if (headEast != null) { mirror = true; return headEast; }
        }

        return null;
    }
}
