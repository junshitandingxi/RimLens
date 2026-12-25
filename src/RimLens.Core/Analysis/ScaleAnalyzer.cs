using RimLens.Core.Models;

namespace RimLens.Core.Analysis;

public static class ScaleAnalyzer
{
    public static void Analyze(
        IReadOnlyList<DefRecord> modDefs,
        IImageMetricsReader? metricsReader,
        List<DiagnosticItem> globalDiagnostics,
        ScaleAuditSettings? settings = null)
    {
        if (metricsReader == null)
            return;
        settings ??= new ScaleAuditSettings();

        foreach (var def in modDefs)
        {
            foreach (var tex in def.ResolvedTextures)
            {
                if (!tex.Exists || string.IsNullOrEmpty(tex.FullFilePath))
                    continue;
                tex.Metrics = metricsReader.ReadMetrics(tex.FullFilePath);
            }

            // 1. Ground/Item/Weapon graphicData scale analysis
            var primaryGraphic = def.ResolvedTextures.FirstOrDefault(t =>
                t.LogicalKey.StartsWith("graphic_", StringComparison.OrdinalIgnoreCase) ||
                t.LogicalKey.StartsWith("stack:", StringComparison.OrdinalIgnoreCase));

            if (def.Graphic != null && primaryGraphic?.Metrics is { HasVisiblePixels: true } m)
            {
                var ds = def.Graphic.DrawSize;
                var effW = ds.X * m.FillW;
                var effH = ds.Y * m.FillH;
                var effMax = Math.Max(effW, effH);

                // Aspect ratio distortion check
                if (ds.Y > 0.001 && m.AspectRatio > 0.001)
                {
                    var drawAspect = ds.X / ds.Y;
                    var ratioDiff = Math.Abs(drawAspect - m.AspectRatio) / Math.Max(drawAspect, m.AspectRatio);
                    if (ratioDiff > settings.MaxAspectDistortionRatio)
                    {
                        AddDiag(def, globalDiagnostics, DiagnosticSeverity.Warning, "Scale", "ASPECT_DISTORTION",
                            $"贴图宽高比 ({m.PixelWidth}x{m.PixelHeight}, {m.AspectRatio:0.00}) 与 drawSize ({ds.X:0.00}, {ds.Y:0.00}) 不匹配，游戏内可能拉伸/压扁");
                    }
                }

                // Off-center check
                if (Math.Abs(m.CenterOffsetX) > settings.MaxCenterOffsetRatio || Math.Abs(m.CenterOffsetY) > settings.MaxCenterOffsetRatio)
                {
                    AddDiag(def, globalDiagnostics, DiagnosticSeverity.Warning, "Scale", "TEX_OFF_CENTER",
                        $"主贴图有效像素偏离画布中心 (ΔX={m.CenterOffsetX:+0.00;-0.00}, ΔY={m.CenterOffsetY:+0.00;-0.00})，建议检查留白或 drawOffset");
                }

                // World size too small or too large (for non-buildings / non-plants)
                if (def.Category is DefCategory.Item or DefCategory.Weapon or DefCategory.Apparel)
                {
                    if (effMax < settings.MinEffectiveWorldTile)
                    {
                        AddDiag(def, globalDiagnostics, DiagnosticSeverity.Warning, "Scale", "TEX_TOO_SMALL",
                            $"地面有效显示尺寸偏小 ({effW:0.00}×{effH:0.00} 格，有效占比 {m.FillW:P0}×{m.FillH:P0})，游戏里可能显得过小");
                    }
                    else if (effMax > settings.MaxEffectiveWorldTile)
                    {
                        AddDiag(def, globalDiagnostics, DiagnosticSeverity.Warning, "Scale", "TEX_TOO_LARGE",
                            $"地面有效显示尺寸偏大 ({effW:0.00}×{effH:0.00} 格，drawSize={ds.X:0.00}×{ds.Y:0.00})，游戏里可能超出格线显得过大");
                    }
                }
            }

            // 2. Worn apparel multi-body / multi-direction size consistency
            if (def.Apparel != null)
            {
                var wornList = def.ResolvedTextures
                    .Where(t => t.LogicalKey.StartsWith("worn_", StringComparison.OrdinalIgnoreCase) &&
                                t.Metrics is { HasVisiblePixels: true })
                    .ToList();

                if (wornList.Count >= 2)
                {
                    var heights = wornList.Select(t => t.Metrics!.FillH).ToList();
                    var minH = heights.Min();
                    var maxH = heights.Max();
                    if (maxH > 0.001 && (maxH - minH) / maxH > settings.MaxWornHeightVariance)
                    {
                        AddDiag(def, globalDiagnostics, DiagnosticSeverity.Warning, "Scale", "WORN_SIZE_VARIANCE",
                            $"服装不同方向/体型贴图有效高度差异较大（最小 {minH:P0} ~ 最大 {maxH:P0}），穿在小人身上切换朝向或体型时可能忽大忽小");
                    }
                }
            }
        }
    }

    private static void AddDiag(
        DefRecord def,
        List<DiagnosticItem> global,
        DiagnosticSeverity sev,
        string cat,
        string code,
        string msg)
    {
        var d = new DiagnosticItem(sev, cat, code, msg, def.DefName, def.SourceFile, def.SourceLine);
        def.Diagnostics.Add(d);
        global.Add(d);
    }
}
