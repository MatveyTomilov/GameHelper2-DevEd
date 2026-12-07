using GameHelper.Plugin;

namespace CampaignGearAdvisor;

public sealed class AdvisorSettings : IPSettings
{
    public bool Vendor = true, Bag = true;
    public bool Dps = true, Ehp = true, Ms = true, Percent, OnlyUpgrades, ViaTotem;
    public string MainSkill = "";
    public float Size = 17, X = 2, Y = 2, Threshold = 1;
    public float LifeWeight = 1, ShieldWeight = 1, ArmourWeight = .035f, EvasionWeight = .035f, GemWeight = 10;
    public float DamageWeight = 1, SkillSpeedWeight = 1, ResistWeight = 1;
}
