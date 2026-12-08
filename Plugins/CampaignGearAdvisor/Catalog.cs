using System.IO.Compression;
using System.Text.Json;

namespace CampaignGearAdvisor;

internal sealed record GearBase(string Name, string Class, int Level, int Str, int Dex, int Int,
    float Armour, float Evasion, float Shield, float Block, float Min, float Max, float Time, float Crit, float Penalty);
internal sealed record Skill(string Name, string[] Tags, double[] Hits, double Crit)
{
    // Unearth's initial hit is a physical spell. Its summoned constructs deal damage separately.
    internal bool UsesMinionDamage => Tags.Contains("minion") && !(Name == "Unearth" && Tags.Contains("spell") && Hits.Length > 0);
}
internal sealed record Catalog(Dictionary<string, GearBase> Bases, Dictionary<string, string[]> Mods, Dictionary<string, Skill> Skills, Dictionary<string, string> Gems, Dictionary<string, int> AffixLevels)
{
    internal static Catalog Load()
    {
        using var resource = typeof(Catalog).Assembly.GetManifestResourceStream("CampaignGearAdvisor.gear.json.gz")!;
        using var stream = new GZipStream(resource, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Catalog>(stream)!;
    }
}
