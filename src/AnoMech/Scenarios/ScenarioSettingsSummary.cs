using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using AnoMech.Core.Game.Party;
using AnoMech.Scenarios.Umad.FullEncounter;
using AnoMech.Scenarios.Umad.P1Full;
using AnoMech.Scenarios.Umad.P2Full;
using AnoMech.Scenarios.Umad.P3Full;
using AnoMech.Scenarios.Umad.P4Full;
using AnoMech.Scenarios.Umad.P5Full;

namespace AnoMech.Scenarios;

// Turns a scenario's overrides object into "Label: value" lines for the multiplayer lobby, so
// peers can see the combination the host set up without every scenario writing its own
// summary. Only non-default (non-null, non-Auto/Random) values are listed; a plain bool has no
// unset state (a roll is a bool?), so those are debug toggles and stay out. A value whose type
// exposes static instances (Direction.N, GlitchType.Far, OmegaAttack.Sword, ...) is named
// after the matching static field; enums print their member name; PartyRole prints its seat.
public static class ScenarioSettingsSummary
{
    public static List<string> Describe(object? overrides)
    {
        var lines = new List<string>();
        if (overrides == null) return lines;
        if (TryDescribeUmad(overrides, lines)) return lines;
        foreach (var property in overrides.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
            if (property.PropertyType == typeof(bool)) continue;
            object? value;
            try { value = property.GetValue(overrides); }
            catch { continue; }
            if (value == null) continue;
            // A per-player setting names the seats it is forced for; an unset one says nothing.
            if (value is IPerRoleSetting perRole)
            {
                if (perRole.Describe() is { } seats) lines.Add($"{Label(property.Name)}: {seats}");
                continue;
            }
            var text = Format(value);
            if (text is null or "Auto" or "Random") continue;
            lines.Add($"{Label(property.Name)}: {text}");
        }
        return lines;
    }

    // Shared with PerRoleSetting.Describe, so a seat's value reads the same as a fight-wide one.
    internal static string? FormatValue(object value) => Format(value);

    private static string? Format(object value)
    {
        switch (value)
        {
            case bool b: return b ? "Yes" : "No";
            case PartyRole role: return SettingsGrid.RoleLabel(role);
            case Enum e: return e.ToString();
            case string s: return s;
            case uint u: return $"0x{u:X}";
            case int or float or double: return value.ToString();
        }
        var type = value.GetType();
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
            if (field.FieldType == type && ReferenceEquals(field.GetValue(null), value))
                return field.Name;
        return value.ToString();
    }

    // "PlayerNumber" -> "Player number", "NewNorthA" -> "New north A".
    private static string Label(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1]))
            {
                sb.Append(' ');
                sb.Append(i + 1 < name.Length && char.IsLower(name[i + 1]) ? char.ToLowerInvariant(c) : c);
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool TryDescribeUmad(object overrides, List<string> lines)
    {
        switch (overrides)
        {
            case UmadP1FullStateOverrides p1:
                lines.Add($"开怪倒数：{p1.CountdownSeconds:F0} s");
                lines.Add($"1恶狠狠毁荡：{TankLabel(p1.FirstViciousDestruction)}");
                lines.Add($"1制裁之光三连死刑：{TankLabel(p1.FirstOverdrive)}");
                lines.Add($"2恶狠狠毁荡：{TankLabel(p1.SecondViciousDestruction)}");
                lines.Add($"2制裁之光三连死刑：{TankLabel(p1.SecondOverdrive)}");
                return true;

            case UmadP2FullStateOverrides p2:
                lines.Add($"开怪倒数：{p2.CountdownSeconds:F0} s");
                lines.Add($"第一次终末双腕：{EmbraceLabel(p2.FirstUltimateEmbrace)}");
                lines.Add($"第二次终末双腕：{EmbraceLabel(p2.SecondUltimateEmbrace)}");
                return true;

            case UmadP3FullStateOverrides p3:
                lines.Add($"开怪倒数：{p3.CountdownSeconds:F0} s");
                lines.Add($"二运接线优先级：{TetherPriorityLabel(p3.TetherPriority)}");
                lines.Add($"顶起后卡奥斯击杀：+{p3.ChaosKillDelayAfterBigBangSec:F1} s");
                lines.Add($"卡奥斯死后小艾击杀：+{p3.ExdeathKillDelayAfterChaosSec:F1} s");
                lines.Add($"一运坦克 LB：{TankLbLabel(p3.TankLbUser)}");
                lines.Add($"1决战仇恨：{BossTargetLabel(p3.Decisive1MtBoss)}");
                lines.Add($"2决战仇恨：{BossTargetLabel(p3.Decisive2MtBoss)}");
                lines.Add($"1暴雷 (一运)：{ThunderSoloLabel(p3.Thunder1Solo)}");
                lines.Add($"2暴雷 (麻将后)：{ThunderSwapLabel(p3.Thunder2Swap)}");
                lines.Add($"3暴雷 (2决战后)：{ThunderSwapLabel(p3.Thunder3Swap)}");
                lines.Add($"4暴雷 (二运1)：{ThunderSoloLabel(p3.Thunder4Solo)}");
                lines.Add($"5暴雷 (二运2)：{ThunderSwapLabel(p3.Thunder5Swap)}");
                lines.Add($"开启P3小抄：{(p3.EnableCheatSheet ? "开" : "关")}");
                return true;

            case UmadP4FullStateOverrides p4:
                lines.Add($"开怪倒数：{p4.CountdownSeconds:F0} s");
                lines.Add($"开启P4小抄：{(p4.EnableCheatSheet ? (p4.CheatSheetMode == P4CheatSheetMode.SelfSolution ? "开（打印自身解法）" : "开（打印盗火1摇8表格宏）") : "关")}");
                return true;

            case UmadP5FullStateOverrides p5:
                lines.Add($"开怪倒数：{p5.CountdownSeconds:F0} s");
                lines.Add($"过本击杀时间：{p5.ClearTimeSec:F1} s");
                return true;

            default:
                return false;
        }
    }

    private static string TankLabel(P1TankBusterTarget target)
        => target == P1TankBusterTarget.Mt ? "MT" : "ST";

    private static string EmbraceLabel(UltimateEmbraceMode mode) => mode switch
    {
        UltimateEmbraceMode.DualTankShare => "双T分摊",
        UltimateEmbraceMode.MtSolo => "MT单吃",
        _ => "ST单吃",
    };

    private static string TetherPriorityLabel(BlackHoleTetherPriority priority) => priority switch
    {
        BlackHoleTetherPriority.Random => "随机",
        BlackHoleTetherPriority.DhtMtFirst => "DHT (D1-4 > H1-2 > MT > ST)",
        BlackHoleTetherPriority.DhtStFirst => "DHT (D1-4 > H1-2 > ST > MT)",
        BlackHoleTetherPriority.Dtn => "DTH (D1-4 > MT > ST > H1-2)",
        BlackHoleTetherPriority.Tnd => "THD (MT > ST > H1-2 > D1-4)",
        BlackHoleTetherPriority.Tdh => "TDH (MT > ST > D1-4 > H1-2)",
        BlackHoleTetherPriority.Hdt => "HDT (H1-2 > D1-4 > MT > ST)",
        BlackHoleTetherPriority.Htd => "HTD (H1-2 > MT > ST > D1-4)",
        _ => priority.ToString(),
    };

    private static string BossTargetLabel(P3TankTargetBoss boss)
        => boss == P3TankTargetBoss.Exdeath ? "MT小艾(ST卡奥斯)" : "MT卡奥斯(ST小艾)";

    private static string ThunderSoloLabel(P3ThunderSoloTank solo)
        => solo == P3ThunderSoloTank.Mt ? "MT 单吃两下" : "ST 单吃两下";

    private static string ThunderSwapLabel(P3ThunderSwapOrder swap)
        => swap == P3ThunderSwapOrder.MtThenSt ? "MT -> ST 换T" : "ST -> MT 换T";

    private static string ThunderSoloShort(P3ThunderSoloTank solo)
        => solo == P3ThunderSoloTank.Mt ? "MT单吃" : "ST单吃";

    private static string ThunderSwapShort(P3ThunderSwapOrder swap)
        => swap == P3ThunderSwapOrder.MtThenSt ? "MT->ST" : "ST->MT";

    private static string TankLbLabel(P3TankLbUser user)
        => user == P3TankLbUser.Mt ? "MT 开 TLB" : "ST 开 TLB";

    public static List<string> DescribeChain(UmadChainSettings s, int startPhaseIndex)
    {
        var idx = Math.Clamp(startPhaseIndex, 0, UmadEncounterChain.Stages.Length - 1);
        return
        [
            $"起始阶段：{UmadEncounterChain.Stages[idx].Label} | 开怪倒数：{s.CountdownSeconds:F0} s",
            $"P1 死刑：1毁荡 {TankLabel(s.P1FirstViciousDestruction)} / 1三连 {TankLabel(s.P1FirstOverdrive)} / 2毁荡 {TankLabel(s.P1SecondViciousDestruction)} / 2三连 {TankLabel(s.P1SecondOverdrive)}",
            $"P2 终末双腕：第一次 {EmbraceLabel(s.P2FirstUltimateEmbrace)} / 第二次 {EmbraceLabel(s.P2SecondUltimateEmbrace)}",
            $"P3 接线优先级：{TetherPriorityLabel(s.P3TetherPriority)}",
            $"P3 击杀延迟：卡奥斯 +{s.P3ChaosKillDelayAfterBigBangSec:F1} s / 小艾 +{s.P3ExdeathKillDelayAfterChaosSec:F1} s",
            $"P3 一运坦克 LB：{TankLbLabel(s.P3TankLbUser)}",
            $"P3 决战仇恨：1决战 {BossTargetLabel(s.P3Decisive1MtBoss)} / 2决战 {BossTargetLabel(s.P3Decisive2MtBoss)}",
            $"P3 暴雷：1 {ThunderSoloShort(s.P3Thunder1Solo)} / 2 {ThunderSwapShort(s.P3Thunder2Swap)} / 3 {ThunderSwapShort(s.P3Thunder3Swap)} / 4 {ThunderSoloShort(s.P3Thunder4Solo)} / 5 {ThunderSwapShort(s.P3Thunder5Swap)}",
            $"P5 过本击杀时间：{s.P5ClearTimeSec:F1} s",
            $"小抄：P3 {(s.EnableP3CheatSheet ? "开" : "关")} / P4 {(s.EnableP4CheatSheet ? (s.P4CheatSheetMode == P4CheatSheetMode.SelfSolution ? "开（自身解法）" : "开（盗火表格宏）") : "关")}",
        ];
    }
}
