using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using RimLens.Core.Discovery;
using RimLens.Core.Models;

namespace RimLens.Core.Xml;

public static class PatchValidator
{
    public static void ValidatePatches(
        IReadOnlyList<ResolvedModLayer> modLayers,
        IReadOnlyList<RawXmlDocumentEntry> rawDefDocuments,
        bool isRimWorldLinked,
        List<DiagnosticItem> diagnostics)
    {
        foreach (var layer in modLayers)
        {
            var patchDir = Path.Combine(layer.FullPath, "Patches");
            if (!Directory.Exists(patchDir))
                continue;

            foreach (var xmlFile in Directory.EnumerateFiles(patchDir, "*.xml", SearchOption.AllDirectories))
            {
                XDocument doc;
                try
                {
                    doc = XDocument.Load(xmlFile, LoadOptions.SetLineInfo);
                }
                catch (XmlException ex)
                {
                    diagnostics.Add(new DiagnosticItem(
                        DiagnosticSeverity.Error,
                        "Patch",
                        "PATCH_XML_SYNTAX",
                        $"Patch XML 语法错误: {ex.Message}",
                        FilePath: xmlFile,
                        LineNumber: ex.LineNumber));
                    continue;
                }
                catch
                {
                    continue;
                }

                var root = doc.Root;
                if (root == null || !root.Name.LocalName.Equals("Patch", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var op in root.Descendants("Operation").Concat(root.Descendants("li").Where(e => e.Attribute("Class") != null)))
                {
                    var xpathElem = op.Element("xpath");
                    if (xpathElem == null)
                        continue;

                    var xpath = xpathElem.Value.Trim();
                    if (string.IsNullOrWhiteSpace(xpath))
                        continue;

                    var line = (xpathElem as IXmlLineInfo)?.HasLineInfo() == true
                        ? ((IXmlLineInfo)xpathElem).LineNumber
                        : 0;

                    // Validate XPath syntax first
                    try
                    {
                        _ = XPathExpression.Compile(xpath);
                    }
                    catch (XPathException ex)
                    {
                        diagnostics.Add(new DiagnosticItem(
                            DiagnosticSeverity.Error,
                            "Patch",
                            "PATCH_XPATH_INVALID",
                            $"无效的 XPath 表达式 '{xpath}': {ex.Message}",
                            FilePath: xmlFile,
                            LineNumber: line));
                        continue;
                    }

                    // Passive hit check against raw pre-inheritance Def documents
                    int hits = 0;
                    foreach (var rawDoc in rawDefDocuments)
                    {
                        try
                        {
                            if (rawDoc.Document.XPathSelectElements(xpath).Any())
                            {
                                hits++;
                                break;
                            }
                        }
                        catch { }
                    }

                    if (hits == 0)
                    {
                        var sev = isRimWorldLinked && !layer.IsFromUnresolvedCondition
                            ? DiagnosticSeverity.Warning
                            : DiagnosticSeverity.Info;
                        var msg = sev == DiagnosticSeverity.Warning
                            ? $"Patch XPath 未命中任何已知 Def 节点: '{xpath}'"
                            : $"未关联游戏或缺少依赖，Patch XPath 暂未命中: '{xpath}'";

                        diagnostics.Add(new DiagnosticItem(
                            sev,
                            "Patch",
                            "PATCH_XPATH_NO_HIT",
                            msg,
                            FilePath: xmlFile,
                            LineNumber: line));
                    }
                }
            }
        }
    }
}
