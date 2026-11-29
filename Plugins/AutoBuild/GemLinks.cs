using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AutoBuild;

internal sealed record GemLinkEntry(string CopyName, string? Tier, bool IsSupport, bool Enabled, string? ItemId);
internal sealed record GemLinkGroup(string Title, GemLinkEntry[] Gems, bool Enabled);
internal enum GemLinkAvailability { Unknown, Missing, Owned, OtherTier }

internal static class GemLinks
{
    // The suffix printed on the gem is distinct from its uncut gem requirement and its PoB level.
    private static readonly Regex SupportRank = new(@"\s+(I{1,3}|IV|V|[1-5])\z", RegexOptions.CultureInvariant);

    internal static GemLinkGroup[] Read(XElement? set, GemCatalog catalog)
    {
        if (set == null) return [];
        List<GemLinkGroup> links = [];
        foreach (var group in set.Elements("Skill"))
        {
            bool fromItem = ((string?)group.Attribute("source"))?.StartsWith("Item:", StringComparison.Ordinal) == true;
            var gems = group.Elements("Gem").Select(gem => ReadGem(gem, catalog, fromItem)).OfType<GemLinkEntry>().ToArray();
            if (gems.Length == 0) continue;
            string? label = ((string?)group.Attribute("label"))?.Trim();
            string title = string.IsNullOrEmpty(label) ? gems.FirstOrDefault(g => !g.IsSupport)?.CopyName ??
                (string?)group.Attribute("slot") ?? gems[0].CopyName : label;
            links.Add(new(title, gems, (string?)group.Attribute("enabled") != "false"));
        }
        return links.ToArray();
    }

    internal static GemLinkAvailability[][] Availability(GemLinkGroup[] groups, IEnumerable<GemStock> stock, bool playerStockRead)
    {
        var finished = stock.Where(item => !item.IsBlank && item.Confidence == StockConfidence.Confirmed && item.Quantity > 0)
            .GroupBy(item => item.Identity, StringComparer.Ordinal)
            .Select(group => group.Distinct().Take(2).ToArray())
            .Where(observations => observations.Length == 1).Select(observations => observations[0]).ToArray();
        var owned = finished.GroupBy(item => item.Id!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity), StringComparer.Ordinal);
        var otherTiers = finished.Where(item => item.Kind == GemKind.Support)
            .Select(item => (item.Name, Rank: SupportRank.Match(item.Name)))
            .Where(item => item.Rank.Success)
            .ToLookup(item => item.Name[..item.Rank.Index], item => TierNumber(item.Rank.Groups[1].Value),
                StringComparer.OrdinalIgnoreCase);

        var result = new GemLinkAvailability[groups.Length][];
        var remaining = new Dictionary<string, int>(owned, StringComparer.Ordinal);
        for (int groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        {
            var group = groups[groupIndex];
            var statuses = result[groupIndex] = new GemLinkAvailability[group.Gems.Length];
            for (int index = 0; index < group.Gems.Length; index++)
            {
                var gem = group.Gems[index];
                if (gem.ItemId is not { } id) continue;
                bool active = gem.Enabled && group.Enabled;
                var supplies = active ? remaining : owned;
                if (supplies.GetValueOrDefault(id) > 0)
                {
                    statuses[index] = GemLinkAvailability.Owned;
                    if (active) remaining[id]--;
                }
                else if (gem.Tier is { } tier && otherTiers[gem.CopyName].Any(ownedTier => ownedTier != TierNumber(tier)))
                    statuses[index] = GemLinkAvailability.OtherTier;
                else if (playerStockRead)
                    statuses[index] = GemLinkAvailability.Missing;
            }
        }
        return result;
    }

    private static int TierNumber(string tier) => tier switch
    {
        "I" or "1" => 1,
        "II" or "2" => 2,
        "III" or "3" => 3,
        "IV" or "4" => 4,
        "V" or "5" => 5,
        _ => 0,
    };

    private static GemLinkEntry? ReadGem(XElement gem, GemCatalog catalog, bool fromItem)
    {
        string? id = (string?)gem.Attribute("gemId");
        var definition = id == null ? null : BuildAnalyzer.Resolve(id, catalog);
        string? name = definition?.Name;
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("Metadata/", StringComparison.Ordinal))
            name = ((string?)gem.Attribute("nameSpec"))?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (definition == null && catalog.Gems.Values.Where(candidate =>
                candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray() is [var named])
            definition = named;

        bool support = definition != null ? definition.Kind == GemKind.Support :
            id?.Contains("/SupportGem", StringComparison.Ordinal) == true ||
            ((string?)gem.Attribute("skillId"))?.StartsWith("Support", StringComparison.Ordinal) == true;
        string? itemId = definition?.GrantedByEquipment == false && (!fromItem || support) ? definition.Id : null;
        var suffix = support ? SupportRank.Match(name) : null;
        bool enabled = (string?)gem.Attribute("enabled") != "false";
        return suffix is { Success: true, Index: > 0 }
            ? new(name[..suffix.Index], suffix.Groups[1].Value, support, enabled, itemId)
            : new(name, null, support, enabled, itemId);
    }
}
