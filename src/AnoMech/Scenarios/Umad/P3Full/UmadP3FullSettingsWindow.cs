using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Umad.P3Full;

public sealed class UmadP3FullSettingsWindow
{
    public UmadP3FullStateOverrides Overrides { get; } = new();

    private static readonly string[] TetherPriorityLabels = ["随机", "DHT (D1-4 > H1-2 > MT > ST)", "DHT (D1-4 > H1-2 > ST > MT)", "DTH (D1-4 > MT > ST > H1-2)", "THD (MT > ST > H1-2 > D1-4)", "TDH (MT > ST > D1-4 > H1-2)", "HDT (H1-2 > D1-4 > MT > ST)", "HTD (H1-2 > MT > ST > D1-4)"];
    private static readonly string[] MtBossLabels = ["MT小艾(ST卡奥斯)", "MT卡奥斯(ST小艾)"];
    private static readonly string[] ThunderSoloLabels = ["MT 单吃两下", "ST 单吃两下"];
    private static readonly string[] ThunderSwapLabels = ["MT -> ST 换T", "ST -> MT 换T"];

    public void Draw()
    {
        // 自身麻将序号 is intentionally not exposed: the number is always rolled randomly.
        var cd = Overrides.CountdownSeconds;
        if (ImGui.SliderFloat("开怪倒数 (s)", ref cd, 0f, 15f, "%.0f s"))
            Overrides.CountdownSeconds = cd;

        var prioIdx = (int)Overrides.TetherPriority;
        if (ImGui.Combo("二运接线优先级", ref prioIdx, TetherPriorityLabels, TetherPriorityLabels.Length))
            Overrides.TetherPriority = (BlackHoleTetherPriority)prioIdx;

        var chaosDelay = Overrides.ChaosKillDelayAfterBigBangSec;
        if (ImGui.SliderFloat("顶起后卡奥斯击杀 (s)", ref chaosDelay, 5.0f, 25.0f, "+%.1f s"))
            Overrides.ChaosKillDelayAfterBigBangSec = chaosDelay;

        var exDelay = Overrides.ExdeathKillDelayAfterChaosSec;
        if (ImGui.SliderFloat("卡奥斯死后小艾击杀 (s)", ref exDelay, 2.0f, 9.5f, "+%.1f s"))
            Overrides.ExdeathKillDelayAfterChaosSec = exDelay;

        var cheat = Overrides.EnableCheatSheet;
        if (ImGui.Checkbox("开启P3小抄##umadp3full_cheat", ref cheat))
            Overrides.EnableCheatSheet = cheat;

        ImGui.Separator();
        ImGui.TextUnformatted("仇恨与暴雷死刑");
        ImGui.SameLine();
        if (ImGui.SmallButton("恢复默认##p3full_reset_tank"))
            Overrides.ResetTankAndThunderDefaults();

        var d1Mt = (int)Overrides.Decisive1MtBoss;
        if (ImGui.Combo("1决战仇恨##p3full_d1_mt", ref d1Mt, MtBossLabels, MtBossLabels.Length))
            Overrides.SetDecisive1MtBoss((P3TankTargetBoss)d1Mt);

        var d2Mt = (int)Overrides.Decisive2MtBoss;
        if (ImGui.Combo("2决战仇恨##p3full_d2_mt", ref d2Mt, MtBossLabels, MtBossLabels.Length))
            Overrides.SetDecisive2MtBoss((P3TankTargetBoss)d2Mt);

        var t1 = (int)Overrides.Thunder1Solo;
        if (ImGui.Combo("1暴雷 (一运)##p3full_t1", ref t1, ThunderSoloLabels, ThunderSoloLabels.Length))
            Overrides.SetThunder1Solo((P3ThunderSoloTank)t1);

        var t2 = (int)Overrides.Thunder2Swap;
        if (ImGui.Combo("2暴雷 (麻将后)##p3full_t2", ref t2, ThunderSwapLabels, ThunderSwapLabels.Length))
            Overrides.Thunder2Swap = (P3ThunderSwapOrder)t2;

        var t3 = (int)Overrides.Thunder3Swap;
        if (ImGui.Combo("3暴雷 (2决战后)##p3full_t3", ref t3, ThunderSwapLabels, ThunderSwapLabels.Length))
            Overrides.Thunder3Swap = (P3ThunderSwapOrder)t3;

        var t4 = (int)Overrides.Thunder4Solo;
        if (ImGui.Combo("4暴雷 (二运1)##p3full_t4", ref t4, ThunderSoloLabels, ThunderSoloLabels.Length))
            Overrides.SetThunder4Solo((P3ThunderSoloTank)t4);

        var t5 = (int)Overrides.Thunder5Swap;
        if (ImGui.Combo("5暴雷 (二运2)##p3full_t5", ref t5, ThunderSwapLabels, ThunderSwapLabels.Length))
            Overrides.Thunder5Swap = (P3ThunderSwapOrder)t5;

        ImGui.TextDisabled("注：1暴雷与4暴雷自动互斥（不可同T单吃）");
    }
}
