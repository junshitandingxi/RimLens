using System.Text;
using RimLens.Core.Models;

namespace RimLens.Core.Analysis;

public static class ReportExporter
{
    public static string ToMarkdown(ModScanResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# RimLens Mod 体检报告 — {result.ModInfo.Name}");
        sb.AppendLine();
        sb.AppendLine($"- **PackageId**：`{result.ModInfo.PackageId}`");
        sb.AppendLine($"- **扫描版本**：`{result.EffectiveVersion}`");
        sb.AppendLine($"- **上下文模式**：{result.ContextSummary}");
        sb.AppendLine($"- **Def 总数**：{result.Defs.Count} | **贴图文件**：{result.TotalModTextureFiles} | **孤立贴图**：{result.OrphanTexturePaths.Count}");
        sb.AppendLine($"- **体检汇总**：❌ 错误 {result.ErrorCount} | ⚠️ 警告 {result.WarningCount} | ℹ️ 提示 {result.InfoCount}");
        sb.AppendLine();

        sb.AppendLine("## 诊断明细");
        sb.AppendLine();
        sb.AppendLine("| 级别 | 分类 | 代码 | DefName | 说明 | 位置 |");
        sb.AppendLine("|------|------|------|---------|------|------|");
        foreach (var d in result.Diagnostics.OrderByDescending(x => x.Severity))
        {
            var sev = d.Severity switch
            {
                DiagnosticSeverity.Error => "❌ Error",
                DiagnosticSeverity.Warning => "⚠️ Warning",
                _ => "ℹ️ Info"
            };
            var loc = string.IsNullOrEmpty(d.FilePath)
                ? "-"
                : $"{Path.GetFileName(d.FilePath)}{(d.LineNumber > 0 ? $":{d.LineNumber}" : "")}";
            sb.AppendLine($"| {sev} | {d.Category} | `{d.Code}` | `{d.DefName ?? "-"}` | {EscapeMd(d.Message)} | `{loc}` |");
        }

        if (result.OrphanTexturePaths.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## 未引用孤立贴图");
            foreach (var p in result.OrphanTexturePaths)
                sb.AppendLine($"- `{p}`");
        }

        return sb.ToString();
    }

    public static string ToCsv(ModScanResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Severity,Category,Code,DefName,Message,FilePath,LineNumber");
        foreach (var d in result.Diagnostics.OrderByDescending(x => x.Severity))
        {
            sb.AppendLine(string.Join(",",
                CsvCell(d.Severity.ToString()),
                CsvCell(d.Category),
                CsvCell(d.Code),
                CsvCell(d.DefName ?? string.Empty),
                CsvCell(d.Message),
                CsvCell(d.FilePath ?? string.Empty),
                CsvCell(d.LineNumber?.ToString() ?? string.Empty)));
        }
        return sb.ToString();
    }

    private static string EscapeMd(string s) => s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    private static string CsvCell(string s) => $"\"{s.Replace("\"", "\"\"")}\"";
}
