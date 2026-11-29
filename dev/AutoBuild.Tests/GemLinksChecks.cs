using System.IO.Compression;
using System.Text;
using AutoBuild;

internal static class GemLinksChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var catalog = GemCatalog.Parse("""
            {
              "Metadata/Items/Gems/SkillGemMark":{"gem_type":"active","base_item":{"display_name":"Mark 2"}},
              "Metadata/Items/Gems/SupportGemRapid":{"gem_type":"support","crafting_level":5,"base_item":{"display_name":"Rapid Casting II"}},
              "Metadata/Items/Gem/SkillGemDrain":{"gem_type":"active","base_item":{"display_name":"Mana Drain"}},
              "Metadata/Items/Gems/SupportGemClarity":{"gem_type":"support","crafting_level":4,"base_item":{"display_name":"Clarity"}}
            }
            """u8.ToArray(), "{}"u8.ToArray(), """{"nodes":{}}"""u8.ToArray(), []);
        const string skills = """
            <SkillSet title="Start" id="1">
              <Skill label=" Main spell ">
                <Gem gemId="Metadata/Items/Gem/SkillGemMark" nameSpec="Old name" level="20"/>
                <Gem gemId="Metadata/Items/Gems/SupportGemRapid" nameSpec="Old support" level="1"/>
              </Skill>
              <Skill source="Item:3:Sceptre" enabled="false">
                <Gem gemId="Metadata/Items/Gems/SkillGemDrain"/>
                <Gem gemId="Metadata/Items/Gems/SupportGemClarity" enabled="false"/>
              </Skill>
            </SkillSet>
            """;
        const string other = """
            <SkillSet title="Alternate" id="2">
              <Skill label="Additional supports">
                <Gem nameSpec="New Support 3" skillId="SupportNewPlayer"/>
                <Gem nameSpec="Area 51" skillId="SupportAreaPlayer"/>
                <Gem nameSpec="Granted Skill II" skillId="GrantedPlayer"/>
                <Gem skillId="UnidentifiedPlayer" />
              </Skill>
            </SkillSet>
            """;
        var build = Parse($"<Skills>{skills}{other}</Skills>");
        check(build.Stages.Length == 2 && build.Stages[0].GemLinks.Length == 2 && build.Stages[1].GemLinks.Length == 1,
            "the gem picker preserves groups from every skill set in import order");
        var main = build.Stages[0].GemLinks[0];
        check(main is { Title: "Main spell", Gems: [{ CopyName: "Mark 2", Tier: null }, { CopyName: "Rapid Casting", Tier: "II" }] },
            "English catalog names win, active names keep numbers, and support suffix is separate from level and crafting tier");
        check(build.Stages[0].GemLinks[1] is { Title: "Mana Drain", Enabled: false, Gems:
            [{ CopyName: "Mana Drain" }, { CopyName: "Clarity", Tier: null, IsSupport: true, Enabled: false }] },
            "an item-granted group and its disabled gem remain available without inventing a rank");
        check(build.Stages[1].GemLinks[0].Gems is [{ CopyName: "New Support", Tier: "3", IsSupport: true },
            { CopyName: "Area 51", Tier: null }, { CopyName: "Granted Skill II", Tier: null }],
            "unknown named PoB gems retain meaningful numbers, while a support's numeric rank is separated");
        var shared = Parse($"<Skills>{skills}</Skills><Tree><Spec title='Early' nodes=''/><Spec title='Late' nodes=''/></Tree>");
        check(shared.Stages.Length == 2 && shared.Stages[0].GemLinks.Length == 2 &&
            ReferenceEquals(shared.Stages[0].GemLinks, shared.Stages[1].GemLinks),
            "multiple passive trees with one skill set share one set of gem links");

        PobBuild Parse(string xml)
        {
            using var encoded = new MemoryStream();
            using (var zip = new ZLibStream(encoded, CompressionLevel.Fastest, leaveOpen: true))
                zip.Write(Encoding.UTF8.GetBytes($"<PathOfBuilding2>{xml}</PathOfBuilding2>"));
            return PobImport.Parse(new(Convert.ToBase64String(encoded.ToArray())), catalog);
        }
    }
}
