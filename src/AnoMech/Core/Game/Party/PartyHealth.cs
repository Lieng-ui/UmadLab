using AnoMech.Core.UserActions;

namespace AnoMech.Core.Game.Party;

/// <summary>
/// 绝妖星（Lv100）及模拟小队标准最大血量表。
/// 以实测过本日志（Lv100 骑士 284,283 / 武士 206,872）为基准锚定，
/// 其余职业按 7.x 同装等各职能耐力/血量倍率补齐；低于 100 级副本保留原 100,000 血量。
/// </summary>
public static class PartyHealth
{
    public const uint LegacyDoppelMaxHealth = 100_000;

    public static uint MaxHealthForJob(byte classJobId, byte level)
    {
        if (level < 100) return LegacyDoppelMaxHealth;

        return (JobId)classJobId switch
        {
            // Tanks (anchored to logged Lv100 PLD = 284,283; WAR ~5% higher HP mod)
            JobId.Warrior => 298_000,
            JobId.Paladin or JobId.DarkKnight or JobId.Gunbreaker => 284_283,

            // Maiming melee (~3.5% higher VIT than Striking/Scouting)
            JobId.Dragoon or JobId.Reaper => 214_000,

            // Striking / Scouting melee (anchored to logged Lv100 SAM = 206,872)
            JobId.Samurai or JobId.Monk or JobId.Ninja or JobId.Viper => 206_872,

            // Physical Ranged
            JobId.Bard or JobId.Machinist or JobId.Dancer => 192_000,

            // Casters
            JobId.BlackMage or JobId.Summoner or JobId.RedMage or JobId.Pictomancer => 185_000,

            // Healers
            JobId.WhiteMage or JobId.Scholar or JobId.Astrologian or JobId.Sage => 185_000,

            _ => 185_000,
        };
    }
}
