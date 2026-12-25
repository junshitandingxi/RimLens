using System.Xml;
using System.Xml.Linq;
using RimLens.Core.Discovery;
using RimLens.Core.Models;

namespace RimLens.Core.Xml;

public sealed class LanguageData
{
    public string CanonicalName { get; set; } = string.Empty;
    public Dictionary<string, Dictionary<string, string>> DefInjectedByType { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Keyed { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class LanguageLoader
{
    public static string NormalizeLanguageName(string folderName)
    {
        var trimmed = folderName.Trim();
        var parenIdx = trimmed.IndexOf('(');
        if (parenIdx > 0)
            trimmed = trimmed[..parenIdx].Trim();
        return trimmed;
    }

    public static Dictionary<string, LanguageData> LoadLanguages(
        IReadOnlyList<ResolvedModLayer> modLayers,
        List<DiagnosticItem> diagnostics)
    {
        var result = new Dictionary<string, LanguageData>(StringComparer.OrdinalIgnoreCase);

        foreach (var layer in modLayers)
        {
            var langRoot = Path.Combine(layer.FullPath, "Languages");
            if (!Directory.Exists(langRoot))
                continue;

            foreach (var langDir in Directory.EnumerateDirectories(langRoot))
            {
                var rawName = Path.GetFileName(langDir);
                var canonical = NormalizeLanguageName(rawName);
                if (!result.TryGetValue(canonical, out var langData))
                {
                    langData = new LanguageData { CanonicalName = canonical };
                    result[canonical] = langData;
                }

                // DefInjected/<DefType>/*.xml
                var defInjectedDir = Path.Combine(langDir, "DefInjected");
                if (Directory.Exists(defInjectedDir))
                {
                    foreach (var defTypeDir in Directory.EnumerateDirectories(defInjectedDir))
                    {
                        var defType = Path.GetFileName(defTypeDir);
                        if (!langData.DefInjectedByType.TryGetValue(defType, out var map))
                        {
                            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            langData.DefInjectedByType[defType] = map;
                        }

                        foreach (var xmlFile in Directory.EnumerateFiles(defTypeDir, "*.xml", SearchOption.AllDirectories))
                        {
                            ParseKeyValueXml(xmlFile, map, diagnostics);
                        }
                    }
                }

                // Keyed/*.xml
                var keyedDir = Path.Combine(langDir, "Keyed");
                if (Directory.Exists(keyedDir))
                {
                    foreach (var xmlFile in Directory.EnumerateFiles(keyedDir, "*.xml", SearchOption.AllDirectories))
                    {
                        ParseKeyValueXml(xmlFile, langData.Keyed, diagnostics);
                    }
                }
            }
        }

        return result;
    }

    private static void ParseKeyValueXml(string xmlFile, Dictionary<string, string> target, List<DiagnosticItem> diagnostics)
    {
        try
        {
            var doc = XDocument.Load(xmlFile, LoadOptions.SetLineInfo);
            var root = doc.Root;
            if (root == null) return;

            foreach (var elem in root.Elements())
            {
                target[elem.Name.LocalName] = elem.Value.Trim();
            }
        }
        catch (XmlException ex)
        {
            diagnostics.Add(new DiagnosticItem(
                DiagnosticSeverity.Error,
                "Language",
                "LANG_XML_SYNTAX",
                $"翻译 XML 语法错误: {ex.Message}",
                FilePath: xmlFile,
                LineNumber: ex.LineNumber));
        }
        catch { }
    }
}
