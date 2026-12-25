using System.Xml.Linq;
using RimLens.Core.Models;
using RimLens.Core.Xml;

namespace RimLens.Core.Analysis;

public static class ReferenceAndTranslationAuditor
{
    public static void AuditReferences(
        IReadOnlyList<DefRecord> modDefs,
        DefLoadOutput loadOutput,
        bool isRimWorldLinked,
        bool hasMissingDependencies,
        List<DiagnosticItem> globalDiagnostics)
    {
        var modDefNames = new HashSet<string>(
            modDefs.Where(d => !string.IsNullOrWhiteSpace(d.DefName)).Select(d => d.DefName!),
            StringComparer.OrdinalIgnoreCase);

        foreach (var def in modDefs)
        {
            if (def.MergedElement == null)
                continue;

            var merged = def.MergedElement;
            bool strictErrors = isRimWorldLinked && !hasMissingDependencies && !def.IsFromUnresolvedConditionalFolder;

            void CheckRef(string field, string? target, string? expectedType)
            {
                if (string.IsNullOrWhiteSpace(target))
                    return;
                target = target.Trim();

                bool resolved = loadOutput.AllKnownDefNames.Contains(target);
                string source = modDefNames.Contains(target)
                    ? "本 Mod"
                    : resolved
                        ? "原版/依赖"
                        : "未找到";

                def.References.Add(new DefReference(field, target, expectedType, resolved, source));

                if (!resolved)
                {
                    var sev = strictErrors ? DiagnosticSeverity.Error : DiagnosticSeverity.Info;
                    var msg = sev == DiagnosticSeverity.Error
                        ? $"断链引用: {field} 指向不存在的 {expectedType ?? "Def"} '{target}'"
                        : $"待确认引用 (未关联游戏或缺少依赖): {field} -> '{target}'";
                    var d = new DiagnosticItem(sev, "Reference", "BROKEN_REF", msg, def.DefName, def.SourceFile, def.SourceLine);
                    def.Diagnostics.Add(d);
                    globalDiagnostics.Add(d);
                }
            }

            // costList
            var costList = merged.Element("costList");
            if (costList != null)
            {
                foreach (var item in costList.Elements())
                    CheckRef("costList", item.Name.LocalName, "ThingDef");
            }

            // recipeMaker
            var rm = merged.Element("recipeMaker");
            if (rm != null)
            {
                CheckRef("recipeMaker.researchPrerequisite", rm.Element("researchPrerequisite")?.Value, "ResearchProjectDef");
                CheckRef("recipeMaker.unfinishedThingDef", rm.Element("unfinishedThingDef")?.Value, "ThingDef");

                foreach (var li in rm.Element("researchPrerequisites")?.Elements("li") ?? Enumerable.Empty<XElement>())
                    CheckRef("recipeMaker.researchPrerequisites", li.Value, "ResearchProjectDef");

                foreach (var li in rm.Element("recipeUsers")?.Elements("li") ?? Enumerable.Empty<XElement>())
                    CheckRef("recipeMaker.recipeUsers", li.Value, "ThingDef");
            }

            // thingCategories
            foreach (var li in merged.Element("thingCategories")?.Elements("li") ?? Enumerable.Empty<XElement>())
                CheckRef("thingCategories", li.Value, "ThingCategoryDef");

            // RecipeDef specific
            if (def.DefType.Equals("RecipeDef", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var li in merged.Element("recipeUsers")?.Elements("li") ?? Enumerable.Empty<XElement>())
                    CheckRef("recipeUsers", li.Value, "ThingDef");

                var products = merged.Element("products");
                if (products != null)
                {
                    foreach (var p in products.Elements())
                        CheckRef("products", p.Name.LocalName, "ThingDef");
                }

                CheckRef("researchPrerequisite", merged.Element("researchPrerequisite")?.Value, "ResearchProjectDef");

                var fixedFilter = merged.Element("fixedIngredientFilter");
                if (fixedFilter != null)
                {
                    foreach (var li in fixedFilter.Element("thingDefs")?.Elements("li") ?? Enumerable.Empty<XElement>())
                        CheckRef("fixedIngredientFilter.thingDefs", li.Value, "ThingDef");
                    foreach (var li in fixedFilter.Element("categories")?.Elements("li") ?? Enumerable.Empty<XElement>())
                        CheckRef("fixedIngredientFilter.categories", li.Value, "ThingCategoryDef");
                }
            }

            // Hediff / Chemical / Thought common references
            foreach (var hediffElem in merged.Descendants("hediffDef"))
                CheckRef("hediffDef", hediffElem.Value, "HediffDef");

            foreach (var chemElem in merged.Descendants("chemical"))
                CheckRef("chemical", chemElem.Value, "ChemicalDef");

            foreach (var thoughtElem in merged.Descendants("thoughtDef"))
                CheckRef("thoughtDef", thoughtElem.Value, "ThoughtDef");
        }
    }

    public static void AuditTranslations(
        IReadOnlyList<DefRecord> modDefs,
        Dictionary<string, LanguageData> languages,
        string targetLanguageKey,
        List<DiagnosticItem> globalDiagnostics)
    {
        if (languages.Count == 0)
            return;

        if (!languages.TryGetValue(targetLanguageKey, out var targetLang))
        {
            // Fallback to first non-English language if available
            targetLang = languages.Values.FirstOrDefault(l => !l.CanonicalName.Equals("English", StringComparison.OrdinalIgnoreCase));
        }

        if (targetLang == null)
            return;

        var modDefSetByType = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in modDefs)
        {
            if (string.IsNullOrWhiteSpace(def.DefName))
                continue;
            if (!modDefSetByType.TryGetValue(def.DefType, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                modDefSetByType[def.DefType] = set;
            }
            set.Add(def.DefName);
        }

        // 1. Check each Mod Def for missing label/description translation
        foreach (var def in modDefs)
        {
            if (string.IsNullOrWhiteSpace(def.DefName))
                continue;

            bool hasLabel = !string.IsNullOrWhiteSpace(def.Label);
            bool hasDesc = !string.IsNullOrWhiteSpace(def.Description);
            if (!hasLabel && !hasDesc)
                continue;

            targetLang.DefInjectedByType.TryGetValue(def.DefType, out var map);

            if (hasLabel)
            {
                var labelKey = $"{def.DefName}.label";
                if (map != null && map.TryGetValue(labelKey, out var translated))
                {
                    def.Translations[$"{targetLang.CanonicalName}.label"] = translated;
                }
                else
                {
                    var d = new DiagnosticItem(DiagnosticSeverity.Warning, "Translation", "MISSING_TRANS_LABEL",
                        $"缺少 {targetLang.CanonicalName} 翻译: {def.DefType}/{labelKey}",
                        def.DefName, def.SourceFile, def.SourceLine);
                    def.Diagnostics.Add(d);
                    globalDiagnostics.Add(d);
                }
            }

            if (hasDesc)
            {
                var descKey = $"{def.DefName}.description";
                if (map != null && map.TryGetValue(descKey, out var translatedDesc))
                {
                    def.Translations[$"{targetLang.CanonicalName}.description"] = translatedDesc;
                }
                else
                {
                    var d = new DiagnosticItem(DiagnosticSeverity.Warning, "Translation", "MISSING_TRANS_DESC",
                        $"缺少 {targetLang.CanonicalName} 翻译: {def.DefType}/{descKey}",
                        def.DefName, def.SourceFile, def.SourceLine);
                    def.Diagnostics.Add(d);
                    globalDiagnostics.Add(d);
                }
            }
        }

        // 2. Check ghost DefInjected entries
        foreach (var (defType, entries) in targetLang.DefInjectedByType)
        {
            modDefSetByType.TryGetValue(defType, out var validNames);
            foreach (var key in entries.Keys)
            {
                var dot = key.IndexOf('.');
                if (dot <= 0) continue;
                var defName = key[..dot];
                if (validNames == null || !validNames.Contains(defName))
                {
                    globalDiagnostics.Add(new DiagnosticItem(
                        DiagnosticSeverity.Info,
                        "Translation",
                        "GHOST_TRANS_ENTRY",
                        $"翻译文件存在孤立/幽灵条目（当前激活版本中找不到对应 Def）: {targetLang.CanonicalName}/{defType}/{key}",
                        defName));
                }
            }
        }

        // 3. Keyed parity against English
        if (languages.TryGetValue("English", out var enLang) &&
            !enLang.CanonicalName.Equals(targetLang.CanonicalName, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var key in enLang.Keyed.Keys)
            {
                if (!targetLang.Keyed.ContainsKey(key))
                {
                    globalDiagnostics.Add(new DiagnosticItem(
                        DiagnosticSeverity.Warning,
                        "Translation",
                        "MISSING_KEYED",
                        $"缺少 {targetLang.CanonicalName} Keyed 翻译键: '{key}'"));
                }
            }
        }
    }
}
