using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AutoBuild;

internal sealed record GemLinkEntry(string CopyName, string? Tier, bool IsSupport, bool Enabled);
internal sealed record GemLinkGroup(string Title, GemLinkEntry[] Gems, bool Enabled);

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
            var gems = group.Elements("Gem").Select(gem => ReadGem(gem, catalog)).OfType<GemLinkEntry>().ToArray();
            if (gems.Length == 0) continue;
            string? label = ((string?)group.Attribute("label"))?.Trim();
            string title = string.IsNullOrEmpty(label) ? gems.FirstOrDefault(g => !g.IsSupport)?.CopyName ??
                (string?)group.Attribute("slot") ?? gems[0].CopyName : label;
            links.Add(new(title, gems, (string?)group.Attribute("enabled") != "false"));
        }
        return links.ToArray();
    }

    private static GemLinkEntry? ReadGem(XElement gem, GemCatalog catalog)
    {
        string? id = (string?)gem.Attribute("gemId");
        var definition = id == null ? null : BuildAnalyzer.Resolve(id, catalog);
        string? name = definition?.Name;
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("Metadata/", StringComparison.Ordinal))
            name = ((string?)gem.Attribute("nameSpec"))?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return null;

        bool support = definition != null ? definition.Kind == GemKind.Support :
            id?.Contains("/SupportGem", StringComparison.Ordinal) == true ||
            ((string?)gem.Attribute("skillId"))?.StartsWith("Support", StringComparison.Ordinal) == true ||
            catalog.Gems.Values.Any(candidate => candidate.Kind == GemKind.Support && candidate.Name == name);
        var suffix = support ? SupportRank.Match(name) : null;
        bool enabled = (string?)gem.Attribute("enabled") != "false";
        return suffix is { Success: true, Index: > 0 }
            ? new(name[..suffix.Index], suffix.Groups[1].Value, support, enabled)
            : new(name, null, support, enabled);
    }
}
