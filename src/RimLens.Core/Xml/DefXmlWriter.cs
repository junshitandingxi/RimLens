using System.Xml.Linq;
using RimLens.Core.Models;

namespace RimLens.Core.Xml;

public sealed record XmlWriteResult(bool Success, string Message, string? BackupPath = null);

/// <summary>
/// Safely updates an existing Def's draw parameters directly in its source XML file while preserving
/// comments, formatting, and creating a one-time .rimlens.bak backup before modifying.
/// </summary>
public static class DefXmlWriter
{
    public static XmlWriteResult SaveWornApparelDrawData(
        DefRecord def,
        string direction,
        double scale,
        Vec3 offset,
        bool createBackup = true)
    {
        if (string.IsNullOrWhiteSpace(def.SourceFile) || !File.Exists(def.SourceFile))
            return new XmlWriteResult(false, "找不到该装备对应的源 XML 文件。");
        if (string.IsNullOrWhiteSpace(def.DefName))
            return new XmlWriteResult(false, "该装备缺少 defName，无法精确定位。");

        try
        {
            var doc = XDocument.Load(def.SourceFile, LoadOptions.PreserveWhitespace);
            var targetDef = FindDefElement(doc, def.DefType, def.DefName);
            if (targetDef == null)
                return new XmlWriteResult(false, $"在 {Path.GetFileName(def.SourceFile)} 中未找到 defName='{def.DefName}'。");

            string? backupPath = EnsureBackup(def.SourceFile, createBackup);

            var apparel = GetOrCreateChild(targetDef, "apparel", "    ");
            var drawData = GetOrCreateChild(apparel, "drawData", "      ");
            var dirTag = direction.ToLowerInvariant() switch
            {
                "north" => "dataNorth",
                "east" => "dataEast",
                "west" => "dataWest",
                _ => "dataSouth"
            };
            var dirElem = GetOrCreateChild(drawData, dirTag, "        ");

            SetChildValue(dirElem, "scale", XmlValueParser.FormatDouble(scale), "          ");
            SetChildValue(dirElem, "offset", XmlValueParser.FormatVec3(offset), "          ");

            doc.Save(def.SourceFile, SaveOptions.DisableFormatting);
            return new XmlWriteResult(true, $"已直接写入 {Path.GetFileName(def.SourceFile)} ({def.DefName} · {dirTag})", backupPath);
        }
        catch (Exception ex)
        {
            return new XmlWriteResult(false, $"写入 XML 失败: {ex.Message}");
        }
    }

    public static XmlWriteResult SaveHeldWeaponTransform(
        DefRecord def,
        Vec2 drawSize,
        double equippedAngleOffset,
        double equippedDistanceOffset,
        bool createBackup = true)
    {
        if (string.IsNullOrWhiteSpace(def.SourceFile) || !File.Exists(def.SourceFile))
            return new XmlWriteResult(false, "找不到该武器对应的源 XML 文件。");
        if (string.IsNullOrWhiteSpace(def.DefName))
            return new XmlWriteResult(false, "该武器缺少 defName，无法精确定位。");

        try
        {
            var doc = XDocument.Load(def.SourceFile, LoadOptions.PreserveWhitespace);
            var targetDef = FindDefElement(doc, def.DefType, def.DefName);
            if (targetDef == null)
                return new XmlWriteResult(false, $"在 {Path.GetFileName(def.SourceFile)} 中未找到 defName='{def.DefName}'。");

            string? backupPath = EnsureBackup(def.SourceFile, createBackup);

            var gd = GetOrCreateChild(targetDef, "graphicData", "    ");
            SetChildValue(gd, "drawSize", XmlValueParser.FormatVec2(drawSize), "      ");
            SetChildValue(targetDef, "equippedAngleOffset", XmlValueParser.FormatDouble(equippedAngleOffset), "    ");
            if (Math.Abs(equippedDistanceOffset) > 0.0005 || targetDef.Element("equippedDistanceOffset") != null)
            {
                SetChildValue(targetDef, "equippedDistanceOffset", XmlValueParser.FormatDouble(equippedDistanceOffset), "    ");
            }

            doc.Save(def.SourceFile, SaveOptions.DisableFormatting);
            return new XmlWriteResult(true, $"已直接写入 {Path.GetFileName(def.SourceFile)} ({def.DefName})", backupPath);
        }
        catch (Exception ex)
        {
            return new XmlWriteResult(false, $"写入 XML 失败: {ex.Message}");
        }
    }

    public static XmlWriteResult SaveGroundGraphicTransform(
        DefRecord def,
        Vec2 drawSize,
        Vec3 drawOffset,
        double uiIconScale,
        bool createBackup = true)
    {
        if (string.IsNullOrWhiteSpace(def.SourceFile) || !File.Exists(def.SourceFile))
            return new XmlWriteResult(false, "找不到该物品对应的源 XML 文件。");
        if (string.IsNullOrWhiteSpace(def.DefName))
            return new XmlWriteResult(false, "该物品缺少 defName，无法精确定位。");

        try
        {
            var doc = XDocument.Load(def.SourceFile, LoadOptions.PreserveWhitespace);
            var targetDef = FindDefElement(doc, def.DefType, def.DefName);
            if (targetDef == null)
                return new XmlWriteResult(false, $"在 {Path.GetFileName(def.SourceFile)} 中未找到 defName='{def.DefName}'。");

            string? backupPath = EnsureBackup(def.SourceFile, createBackup);

            var gd = GetOrCreateChild(targetDef, "graphicData", "    ");
            SetChildValue(gd, "drawSize", XmlValueParser.FormatVec2(drawSize), "      ");
            if (Math.Abs(drawOffset.X) > 0.0005 || Math.Abs(drawOffset.Y) > 0.0005 || Math.Abs(drawOffset.Z) > 0.0005 || gd.Element("drawOffset") != null)
            {
                SetChildValue(gd, "drawOffset", XmlValueParser.FormatVec3(drawOffset), "      ");
            }
            if (Math.Abs(uiIconScale - 1.0) > 0.0005 || targetDef.Element("uiIconScale") != null)
            {
                SetChildValue(targetDef, "uiIconScale", XmlValueParser.FormatDouble(uiIconScale), "    ");
            }

            doc.Save(def.SourceFile, SaveOptions.DisableFormatting);
            return new XmlWriteResult(true, $"已直接写入 {Path.GetFileName(def.SourceFile)} ({def.DefName})", backupPath);
        }
        catch (Exception ex)
        {
            return new XmlWriteResult(false, $"写入 XML 失败: {ex.Message}");
        }
    }

    public static XmlWriteResult SavePawnKindLifeStageDrawSize(
        DefRecord def,
        int stageIndex,
        Vec2 drawSize,
        bool createBackup = true)
    {
        if (string.IsNullOrWhiteSpace(def.SourceFile) || !File.Exists(def.SourceFile))
            return new XmlWriteResult(false, "找不到该生物对应的源 XML 文件。");
        if (string.IsNullOrWhiteSpace(def.DefName))
            return new XmlWriteResult(false, "该 PawnKindDef 缺少 defName。");

        try
        {
            var doc = XDocument.Load(def.SourceFile, LoadOptions.PreserveWhitespace);
            var targetDef = FindDefElement(doc, def.DefType, def.DefName);
            if (targetDef == null)
                return new XmlWriteResult(false, $"在 {Path.GetFileName(def.SourceFile)} 中未找到 defName='{def.DefName}'。");

            var stages = targetDef.Element("lifeStages")?.Elements("li").ToList();
            if (stages == null || stageIndex < 0 || stageIndex >= stages.Count)
                return new XmlWriteResult(false, $"在 {def.DefName} 中未找到第 {stageIndex + 1} 个 lifeStage。");

            string? backupPath = EnsureBackup(def.SourceFile, createBackup);
            var bgd = GetOrCreateChild(stages[stageIndex], "bodyGraphicData", "        ");
            SetChildValue(bgd, "drawSize", XmlValueParser.FormatVec2(drawSize), "          ");

            doc.Save(def.SourceFile, SaveOptions.DisableFormatting);
            return new XmlWriteResult(true, $"已直接写入 {Path.GetFileName(def.SourceFile)} ({def.DefName} 阶段 {stageIndex + 1} drawSize={XmlValueParser.FormatVec2(drawSize)})", backupPath);
        }
        catch (Exception ex)
        {
            return new XmlWriteResult(false, $"写入 XML 失败: {ex.Message}");
        }
    }

    private static XElement? FindDefElement(XDocument doc, string defType, string defName)
    {
        var root = doc.Root;
        if (root == null) return null;
        return root.Elements()
            .FirstOrDefault(e =>
                e.Name.LocalName.Equals(defType, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.Element("defName")?.Value?.Trim(), defName, StringComparison.OrdinalIgnoreCase));
    }

    private static string? EnsureBackup(string xmlPath, bool createBackup)
    {
        if (!createBackup) return null;
        var bak = xmlPath + ".rimlens.bak";
        if (!File.Exists(bak))
            File.Copy(xmlPath, bak, overwrite: false);
        return bak;
    }

    private static XElement GetOrCreateChild(XElement parent, string name, string indent)
    {
        var existing = parent.Element(name);
        if (existing != null) return existing;

        var elem = new XElement(name, $"\n{indent}");
        InsertWithIndent(parent, elem, indent);
        return elem;
    }

    private static void SetChildValue(XElement parent, string name, string value, string indent)
    {
        var existing = parent.Element(name);
        if (existing != null)
        {
            existing.Value = value;
            return;
        }
        var elem = new XElement(name, value);
        InsertWithIndent(parent, elem, indent);
    }

    private static void InsertWithIndent(XElement parent, XElement child, string indent)
    {
        var lastNode = parent.LastNode;
        if (lastNode is XText trailingWs && trailingWs.Value.Contains('\n'))
        {
            trailingWs.AddBeforeSelf(new XText($"\n{indent}"), child);
        }
        else
        {
            var parentIndent = indent.Length >= 2 ? indent[..^2] : string.Empty;
            parent.Add(new XText($"\n{indent}"), child, new XText($"\n{parentIndent}"));
        }
    }
}
