using System.Text;
using RimLens.Core.Models;
using RimLens.Core.Xml;

namespace RimLens.Core.Analysis;

public enum PreviewEditMode
{
    GroundGraphic,
    WornApparel,
    HeldWeapon
}

public static class XmlSnippetGenerator
{
    public static string GenerateGroundGraphicSnippet(Vec2 drawSize, Vec3 drawOffset, double uiIconScale)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!-- 粘贴到 <graphicData> 内 -->");
        sb.AppendLine($"<drawSize>{XmlValueParser.FormatVec2(drawSize)}</drawSize>");
        if (Math.Abs(drawOffset.X) > 0.0005 || Math.Abs(drawOffset.Y) > 0.0005 || Math.Abs(drawOffset.Z) > 0.0005)
        {
            sb.AppendLine($"<drawOffset>{XmlValueParser.FormatVec3(drawOffset)}</drawOffset>");
        }
        if (Math.Abs(uiIconScale - 1.0) > 0.0005)
        {
            sb.AppendLine("<!-- 粘贴到 ThingDef 顶层 -->");
            sb.AppendLine($"<uiIconScale>{XmlValueParser.FormatDouble(uiIconScale)}</uiIconScale>");
        }
        return sb.ToString().TrimEnd();
    }

    public static string GenerateWornApparelDrawDataSnippet(
        string direction,
        double scale,
        Vec3 offset)
    {
        var dirTag = direction.ToLowerInvariant() switch
        {
            "north" => "dataNorth",
            "east" => "dataEast",
            "west" => "dataWest",
            _ => "dataSouth"
        };

        var sb = new StringBuilder();
        sb.AppendLine("<!-- 粘贴到 <apparel> 内 -->");
        sb.AppendLine("<drawData>");
        sb.AppendLine($"  <{dirTag}>");
        sb.AppendLine($"    <scale>{XmlValueParser.FormatDouble(scale)}</scale>");
        sb.AppendLine($"    <offset>{XmlValueParser.FormatVec3(offset)}</offset>");
        sb.AppendLine($"  </{dirTag}>");
        sb.AppendLine("</drawData>");
        return sb.ToString().TrimEnd();
    }

    public static string GenerateHeldWeaponSnippet(Vec2 drawSize, double equippedAngleOffset, double equippedDistanceOffset)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!-- <drawSize> 粘贴到 <graphicData> 内 -->");
        sb.AppendLine($"<drawSize>{XmlValueParser.FormatVec2(drawSize)}</drawSize>");
        sb.AppendLine("<!-- 粘贴到 ThingDef 顶层 -->");
        sb.AppendLine($"<equippedAngleOffset>{XmlValueParser.FormatDouble(equippedAngleOffset)}</equippedAngleOffset>");
        if (Math.Abs(equippedDistanceOffset) > 0.0005)
        {
            sb.AppendLine($"<equippedDistanceOffset>{XmlValueParser.FormatDouble(equippedDistanceOffset)}</equippedDistanceOffset>");
        }
        return sb.ToString().TrimEnd();
    }

    public static string GeneratePawnKindLifeStageSnippet(int stageIndex, Vec2 drawSize)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"<!-- 粘贴到 PawnKindDef -> <lifeStages> 第 {stageIndex + 1} 个 <li> 的 <bodyGraphicData> 内 -->");
        sb.AppendLine($"<drawSize>{XmlValueParser.FormatVec2(drawSize)}</drawSize>");
        return sb.ToString().TrimEnd();
    }
}
