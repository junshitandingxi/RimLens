using RimLens.Core.Models;

namespace RimLens.Core.Analysis;

public sealed record RpgSlotDefinition(
    string SlotId,
    string DisplayName,
    string EmptyIcon,
    int AnatomicalOrder,
    int DrawOrder,
    string? LayerDefName,
    string? BodyRegion);

public sealed class DynamicRpgSlotLayout
{
    public List<RpgSlotDefinition> Slots { get; } = new();
    public Dictionary<DefRecord, List<string>> CoveredSlotsByDef { get; } = new();

    public string GetPrimarySlotId(DefRecord def) =>
        CoveredSlotsByDef.TryGetValue(def, out var list) && list.Count > 0
            ? list[0]
            : "Slot_Misc";

    public IReadOnlyList<string> GetAllCoveredSlotIds(DefRecord def) =>
        CoveredSlotsByDef.TryGetValue(def, out var list)
            ? list
            : Array.Empty<string>();
}

/// <summary>
/// Dynamic, extensible RPG equipment slot engine inspired by Sandy's RPG Style Inventory (Slots.MakePreps).
/// Instead of hardcoding a fixed set of slots, it dynamically generates slots from the ACTUAL
/// ApparelLayerDefs and BodyPartGroups present in the loaded Mod(s), and tracks multi-slot coverage
/// (primary slot + secondary covered slots) so any modded layer (BackPack, OuterClothing, Wings, Tail, etc.)
/// automatically gets its own independent, replaceable RPG slot.
/// </summary>
public static class RpgSlotMatcher
{
    public static DynamicRpgSlotLayout BuildDynamicLayout(ModScanResult scanResult)
    {
        var layout = new DynamicRpgSlotLayout();
        var slotMap = new Dictionary<string, RpgSlotDefinition>(StringComparer.OrdinalIgnoreCase);

        void EnsureSlot(RpgSlotDefinition slot)
        {
            if (!slotMap.ContainsKey(slot.SlotId))
                slotMap[slot.SlotId] = slot;
        }

        // Seed only minimal universal baseline slots when relevant items exist
        bool hasHair = false, hasBeard = false, hasWeapon = false;

        foreach (var def in scanResult.Defs)
        {
            if (def.Category == DefCategory.Hair)
            {
                bool isBeard = def.DefType.Equals("BeardDef", StringComparison.OrdinalIgnoreCase);
                if (isBeard)
                {
                    hasBeard = true;
                    EnsureSlot(new RpgSlotDefinition("Beard", "胡须", "🧔", 5, 370, "__HAIR__", "Head"));
                    layout.CoveredSlotsByDef[def] = ["Beard"];
                }
                else
                {
                    hasHair = true;
                    EnsureSlot(new RpgSlotDefinition("Hair", "发型", "💇", 0, 380, "__HAIR__", "Head"));
                    layout.CoveredSlotsByDef[def] = ["Hair"];
                }
                continue;
            }

            if (def.Category == DefCategory.Weapon)
            {
                hasWeapon = true;
                EnsureSlot(new RpgSlotDefinition("Weapon", "主武器", "🔫", 400, 600, "__WEAPON__", "Weapon"));
                layout.CoveredSlotsByDef[def] = ["Weapon"];
                continue;
            }

            if (def.Apparel == null || string.IsNullOrWhiteSpace(def.Apparel.WornGraphicPath))
                continue;

            var ap = def.Apparel;
            var layers = ap.Layers.Count > 0 ? ap.Layers : new List<string> { ap.PrimaryLayerDefName };
            var regions = InferBodyRegions(ap);
            var coveredSlotIds = new List<string>();

            foreach (var layerName in layers)
            {
                int drawOrder = scanResult.ApparelLayers.TryGetValue(layerName, out var layerInfo)
                    ? layerInfo.DrawOrder
                    : ap.ResolvedDrawOrder;
                string layerLabel = scanResult.ApparelLayers.TryGetValue(layerName, out var li) && !string.IsNullOrWhiteSpace(li.Label)
                    ? li.Label
                    : layerName;

                // Pack / Utility / Shield / Custom single-purpose layers get their OWN dedicated independent slot!
                if (IsIndependentLayer(layerName))
                {
                    string slotId = $"Layer_{layerName}";
                    EnsureSlot(new RpgSlotDefinition(
                        slotId,
                        FriendlyLayerName(layerName, layerLabel),
                        PickIcon(layerName, "Pack"),
                        350,
                        drawOrder,
                        layerName,
                        "Pack"));
                    if (!coveredSlotIds.Contains(slotId, StringComparer.OrdinalIgnoreCase))
                        coveredSlotIds.Add(slotId);
                    continue;
                }

                foreach (var (regionKey, regionName, anatOrder) in regions)
                {
                    string slotId = $"{regionKey}_{layerName}";
                    string display = BuildSlotDisplayName(regionKey, regionName, layerName, layerLabel);
                    EnsureSlot(new RpgSlotDefinition(
                        slotId,
                        display,
                        PickIcon(layerName, regionKey),
                        anatOrder,
                        drawOrder,
                        layerName,
                        regionKey));
                    if (!coveredSlotIds.Contains(slotId, StringComparer.OrdinalIgnoreCase))
                        coveredSlotIds.Add(slotId);
                }
            }

            if (coveredSlotIds.Count == 0)
            {
                EnsureSlot(new RpgSlotDefinition("Torso_Shell", "外套/盔甲", "🛡️", 200, 200, "Shell", "Torso"));
                coveredSlotIds.Add("Torso_Shell");
            }

            layout.CoveredSlotsByDef[def] = coveredSlotIds;
        }

        // If empty mod, still provide basic readable defaults
        if (!hasHair && !hasBeard && !hasWeapon && slotMap.Count == 0)
        {
            EnsureSlot(new RpgSlotDefinition("Head_Overhead", "头饰", "🎩", 100, 400, "Overhead", "Head"));
            EnsureSlot(new RpgSlotDefinition("Torso_OnSkin", "内衬", "👕", 200, 0, "OnSkin", "Torso"));
            EnsureSlot(new RpgSlotDefinition("Torso_Shell", "外套", "🛡️", 200, 200, "Shell", "Torso"));
            EnsureSlot(new RpgSlotDefinition("Weapon", "主武器", "🔫", 400, 600, "__WEAPON__", "Weapon"));
        }

        layout.Slots.AddRange(slotMap.Values
            .OrderBy(s => s.AnatomicalOrder)
            .ThenBy(s => s.DrawOrder)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase));

        return layout;
    }

    public static string MatchSlotId(DefRecord def)
    {
        var temp = new ModScanResult { Defs = [def] };
        var layout = BuildDynamicLayout(temp);
        return layout.GetPrimarySlotId(def);
    }

    private static bool IsIndependentLayer(string layerName) =>
        layerName.Equals("Belt", StringComparison.OrdinalIgnoreCase) ||
        layerName.Equals("Shield", StringComparison.OrdinalIgnoreCase) ||
        layerName.Contains("Pack", StringComparison.OrdinalIgnoreCase) ||
        layerName.Contains("Utility", StringComparison.OrdinalIgnoreCase) ||
        layerName.Contains("Accessory", StringComparison.OrdinalIgnoreCase) ||
        layerName.Contains("Accessories", StringComparison.OrdinalIgnoreCase) ||
        layerName.Contains("Wing", StringComparison.OrdinalIgnoreCase) ||
        layerName.Contains("Tail", StringComparison.OrdinalIgnoreCase) ||
        layerName.Contains("Cape", StringComparison.OrdinalIgnoreCase);

    private static List<(string Key, string Name, int Order)> InferBodyRegions(ApparelInfo ap)
    {
        var list = new List<(string, string, int)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string k, string n, int o) { if (seen.Add(k)) list.Add((k, n, o)); }

        foreach (var bp in ap.BodyPartGroups)
        {
            if (bp.Equals("UpperHead", StringComparison.OrdinalIgnoreCase) || bp.Equals("FullHead", StringComparison.OrdinalIgnoreCase))
                Add("Head", "头部", 100);
            else if (bp.Equals("Eyes", StringComparison.OrdinalIgnoreCase) || bp.Equals("Teeth", StringComparison.OrdinalIgnoreCase))
                Add("Face", "面部", 110);
            else if (bp.Equals("Neck", StringComparison.OrdinalIgnoreCase) || bp.Equals("Ears", StringComparison.OrdinalIgnoreCase))
                Add("Neck", "颈/耳", 140);
            else if (bp.Equals("Torso", StringComparison.OrdinalIgnoreCase) || bp.Equals("Shoulders", StringComparison.OrdinalIgnoreCase))
                Add("Torso", "躯干", 200);
            else if (bp.Equals("Waist", StringComparison.OrdinalIgnoreCase))
                Add("Waist", "腰部", 300);
            else if (bp.Equals("Hands", StringComparison.OrdinalIgnoreCase) || bp.Equals("Arms", StringComparison.OrdinalIgnoreCase))
                Add("Hands", "手部", 500);
            else if (bp.Equals("Legs", StringComparison.OrdinalIgnoreCase))
                Add("Legs", "腿部", 550);
            else if (bp.Equals("Feet", StringComparison.OrdinalIgnoreCase))
                Add("Feet", "脚部", 600);
        }

        if (list.Count == 0)
        {
            if (ap.IsHeadgear) Add("Head", "头部", 100);
            else Add("Torso", "躯干", 200);
        }
        return list;
    }

    private static string FriendlyLayerName(string layerName, string label) => layerName.ToLowerInvariant() switch
    {
        "onskin" => "内衬",
        "middle" => "中层",
        "shell" => "外套",
        "belt" => "腰带/挂件",
        "overhead" => "头饰",
        "eyecover" => "眼罩",
        "backpack" => "背包",
        "shield" => "盾牌",
        "accessories" => "配饰",
        "outerclothing" => "外衣",
        "innerclothing" => "内衣",
        _ => string.IsNullOrWhiteSpace(label) ? layerName : label
    };

    private static string BuildSlotDisplayName(string regionKey, string regionName, string layerName, string layerLabel)
    {
        var friendly = FriendlyLayerName(layerName, layerLabel);
        if (regionKey == "Head" && layerName.Equals("Overhead", StringComparison.OrdinalIgnoreCase)) return "头饰";
        if (regionKey == "Face" && layerName.Equals("EyeCover", StringComparison.OrdinalIgnoreCase)) return "眼罩";
        if (regionKey == "Torso") return friendly;
        return $"{regionName}·{friendly}";
    }

    private static string PickIcon(string layerName, string regionKey)
    {
        if (layerName.Contains("Pack", StringComparison.OrdinalIgnoreCase) || layerName.Equals("Belt", StringComparison.OrdinalIgnoreCase)) return "🎒";
        if (layerName.Equals("Shield", StringComparison.OrdinalIgnoreCase)) return "🛡️";
        if (layerName.Contains("Accessory", StringComparison.OrdinalIgnoreCase) || layerName.Contains("Accessories", StringComparison.OrdinalIgnoreCase)) return "✨";
        if (regionKey == "Head") return "🎩";
        if (regionKey == "Face") return "🥽";
        if (regionKey == "Neck") return "🧣";
        if (regionKey == "Hands") return "🧤";
        if (regionKey == "Legs") return "👖";
        if (regionKey == "Feet") return "🥾";
        if (layerName.Equals("OnSkin", StringComparison.OrdinalIgnoreCase) || layerName.Contains("Inner", StringComparison.OrdinalIgnoreCase)) return "👕";
        if (layerName.Equals("Middle", StringComparison.OrdinalIgnoreCase)) return "🦺";
        return "🧥";
    }
}
