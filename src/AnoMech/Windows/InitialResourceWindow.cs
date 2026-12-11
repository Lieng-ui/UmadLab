using System;
using System.Numerics;
using AnoMech.Core.UserActions;
using AnoMech.Scenarios;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace AnoMech.Windows;

internal sealed class InitialResourceWindow : Window
{
    private static readonly string[] ChargeOptions2 = ["0 层", "1 层", "2 层 (满)"];
    private static readonly string[] RprEnhancedOptions = ["无", "绞决效果提高 (60s)", "缢杀效果提高 (60s)"];
    private static readonly Vector4 SyncWarnColor = new(1f, 0.72f, 0.28f, 1f);
    private static readonly Vector4 CopiedColor = new(0.35f, 0.85f, 0.45f, 1f);

    private readonly Func<IScenario?> getMainSelectedScenario;
    private string scenarioKey = "";
    private string scenarioLabel = "";
    private DateTime copyFeedbackUntil = DateTime.MinValue;

    public InitialResourceWindow(Func<IScenario?> getMainSelectedScenario)
        : base("自定义初始资源###InitialResourceWindow")
    {
        this.getMainSelectedScenario = getMainSelectedScenario;
        Flags |= ImGuiWindowFlags.AlwaysAutoResize;
        IsOpen = false;
    }

    public void OpenFor(IScenario scenario)
    {
        scenarioKey = scenario.FullName();
        scenarioLabel = MainWindow.FormatScenarioLabel(scenario);
        copyFeedbackUntil = DateTime.MinValue;
        IsOpen = true;
        BringToFront();
    }

    public void SyncScenario(IScenario scenario)
    {
        if (!IsOpen) return;
        scenarioKey = scenario.FullName();
        scenarioLabel = MainWindow.FormatScenarioLabel(scenario);
        copyFeedbackUntil = DateTime.MinValue;
    }

    public override void PreDraw()
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(360f, 120f),
            MaximumSize = new Vector2(560f, 900f),
        };
    }

    public override void Draw()
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        var labelCol = 152f * uiScale;
        var itemWidth = 190f * uiScale;

        if (string.IsNullOrEmpty(scenarioKey))
        {
            ImGui.TextDisabled("未选择阶段。");
            if (ImGui.Button("关闭")) IsOpen = false;
            return;
        }

        var job = PlayerJob.Current;
        DrawScenarioSwitcher(uiScale);
        ImGui.SameLine(0f, 12f * uiScale);
        ImGui.TextUnformatted($"当前职业：{InitialResourceApplier.JobDisplayName(job)}");

        if (getMainSelectedScenario() is { } mainScenario
            && !string.Equals(mainScenario.FullName(), scenarioKey, StringComparison.Ordinal))
        {
            ImGui.TextColored(SyncWarnColor,
                $"提示：主界面当前选中「{MainWindow.FormatScenarioLabel(mainScenario)}」，本弹窗正在编辑「{scenarioLabel}」");
        }
        ImGui.Separator();

        if (!InitialResourceApplier.IsSupportedJob(job))
        {
            ImGui.TextDisabled("暂未适配当前职业（当前仅支持武士、钐镰客）。");
            ImGui.Spacing();
            if (ImGui.Button("关闭")) IsOpen = false;
            return;
        }

        var cfg = InitialResourceApplier.GetOrCreate(scenarioKey);
        if (job == JobId.Samurai)
            DrawSamurai(cfg.Samurai, labelCol, itemWidth);
        else if (job == JobId.Reaper)
            DrawReaper(cfg.Reaper, labelCol, itemWidth);

        ImGui.Separator();
        if (ImGui.Button("关闭##init_res_close")) IsOpen = false;
    }

    private void DrawSamurai(SamuraiInitialResources sam, float labelCol, float itemWidth)
    {
        DrawControlHeader("sam", sam.Enabled, v => sam.Enabled = v, sam.Reset, JobId.Samurai);

        ImGui.Separator();
        ImGui.TextUnformatted("量谱资源");

        var dirty = false;
        var kenki = sam.Kenki;
        ImGui.TextUnformatted("剑气");
        ImGui.SameLine(labelCol);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderInt("##sam_kenki", ref kenki, 0, 100, "%d"))
        {
            sam.Kenki = (kenki / 5) * 5;
            dirty = true;
        }

        ImGui.TextUnformatted("闪");
        ImGui.SameLine(labelCol);
        var setsu = sam.SenSetsu;
        if (ImGui.Checkbox("雪##sam_setsu", ref setsu)) { sam.SenSetsu = setsu; dirty = true; }
        ImGui.SameLine();
        var getsu = sam.SenGetsu;
        if (ImGui.Checkbox("月##sam_getsu", ref getsu)) { sam.SenGetsu = getsu; dirty = true; }
        ImGui.SameLine();
        var ka = sam.SenKa;
        if (ImGui.Checkbox("花##sam_ka", ref ka)) { sam.SenKa = ka; dirty = true; }

        var med = sam.Meditation;
        ImGui.TextUnformatted("剑压");
        ImGui.SameLine(labelCol);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderInt("##sam_med", ref med, 0, 3, "%d 层"))
        {
            sam.Meditation = med;
            dirty = true;
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("初始状态");
        var fugetsu = sam.HasFugetsu;
        if (ImGui.Checkbox("风月 (40s)##sam_fugetsu", ref fugetsu)) { sam.HasFugetsu = fugetsu; dirty = true; }
        ImGui.SameLine();
        var fuka = sam.HasFuka;
        if (ImGui.Checkbox("风花 (40s)##sam_fuka", ref fuka)) { sam.HasFuka = fuka; dirty = true; }

        ImGui.Spacing();
        ImGui.TextUnformatted("技能初始冷却");

        var meikyoCharges = sam.MeikyoCharges;
        var meikyoRem = sam.MeikyoFullRemainingSec;
        if (DrawChargeCooldownRow("明镜止水", "##sam_meikyo", 55f, labelCol, itemWidth, ref meikyoCharges, ref meikyoRem))
        {
            sam.MeikyoCharges = meikyoCharges;
            sam.MeikyoFullRemainingSec = meikyoRem;
            dirty = true;
        }

        var iki = sam.IkishotenRemainingSec;
        if (DrawSingleCooldownRow("意气冲天", "##sam_iki", 120f, labelCol, itemWidth, ref iki))
        {
            sam.IkishotenRemainingSec = iki;
            dirty = true;
        }

        var senei = sam.SeneiRemainingSec;
        if (DrawSingleCooldownRow("必杀剑·闪影", "##sam_senei", 60f, labelCol, itemWidth, ref senei))
        {
            sam.SeneiRemainingSec = senei;
            dirty = true;
        }

        if (dirty)
        {
            sam.Enabled = true;
            Plugin.Config.Save();
        }
    }

    private void DrawReaper(ReaperInitialResources rpr, float labelCol, float itemWidth)
    {
        DrawControlHeader("rpr", rpr.Enabled, v => rpr.Enabled = v, rpr.Reset, JobId.Reaper);

        ImGui.Separator();
        ImGui.TextUnformatted("量谱资源");

        var dirty = false;
        var soul = rpr.Soul;
        ImGui.TextUnformatted("灵魂量谱");
        ImGui.SameLine(labelCol);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderInt("##rpr_soul", ref soul, 0, 100, "%d"))
        {
            rpr.Soul = (soul / 10) * 10;
            dirty = true;
        }

        var shroud = rpr.Shroud;
        ImGui.TextUnformatted("魂衣量谱");
        ImGui.SameLine(labelCol);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderInt("##rpr_shroud", ref shroud, 0, 100, "%d"))
        {
            rpr.Shroud = (shroud / 10) * 10;
            dirty = true;
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("初始状态");
        var soulsow = rpr.HasSoulsow;
        if (ImGui.Checkbox("播魂种（可直接打收获月）##rpr_soulsow", ref soulsow))
        {
            rpr.HasSoulsow = soulsow;
            dirty = true;
        }

        var enh = Math.Clamp(rpr.EnhancedGibbetGallows, 0, 2);
        ImGui.TextUnformatted("绞决/缢杀强化");
        ImGui.SameLine(labelCol);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##rpr_enh", ref enh, RprEnhancedOptions, RprEnhancedOptions.Length))
        {
            rpr.EnhancedGibbetGallows = enh;
            dirty = true;
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("技能初始冷却");

        var ssCharges = rpr.SoulSliceCharges;
        var ssRem = rpr.SoulSliceFullRemainingSec;
        if (DrawChargeCooldownRow("灵魂切割", "##rpr_ss", 30f, labelCol, itemWidth, ref ssCharges, ref ssRem))
        {
            rpr.SoulSliceCharges = ssCharges;
            rpr.SoulSliceFullRemainingSec = ssRem;
            dirty = true;
        }

        var gluttony = rpr.GluttonyRemainingSec;
        if (DrawSingleCooldownRow("暴食", "##rpr_gluttony", 60f, labelCol, itemWidth, ref gluttony))
        {
            rpr.GluttonyRemainingSec = gluttony;
            dirty = true;
        }

        var ac = rpr.ArcaneCircleRemainingSec;
        if (DrawSingleCooldownRow("神秘环", "##rpr_ac", 120f, labelCol, itemWidth, ref ac))
        {
            rpr.ArcaneCircleRemainingSec = ac;
            dirty = true;
        }

        if (dirty)
        {
            rpr.Enabled = true;
            Plugin.Config.Save();
        }
    }

    private void DrawScenarioSwitcher(float uiScale)
    {
        var scenarios = Plugin.Game.Catalog.Scenarios;
        var currentIdx = -1;
        for (var i = 0; i < scenarios.Count; i++)
        {
            if (string.Equals(scenarios[i].FullName(), scenarioKey, StringComparison.Ordinal))
            {
                currentIdx = i;
                break;
            }
        }

        ImGui.TextUnformatted("阶段：");
        ImGui.SameLine(0f, 4f * uiScale);
        ImGui.SetNextItemWidth(120f * uiScale);
        var preview = currentIdx >= 0 ? MainWindow.FormatScenarioLabel(scenarios[currentIdx]) : scenarioLabel;
        if (ImGui.BeginCombo("##init_res_phase", preview))
        {
            for (var i = 0; i < scenarios.Count; i++)
            {
                var label = MainWindow.FormatScenarioLabel(scenarios[i]);
                var selected = i == currentIdx;
                if (ImGui.Selectable(label, selected))
                {
                    scenarioKey = scenarios[i].FullName();
                    scenarioLabel = label;
                    copyFeedbackUntil = DateTime.MinValue;
                }
                if (selected) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
    }

    private void DrawControlHeader(
        string idPrefix,
        bool enabled,
        Action<bool> setEnabled,
        Action resetAction,
        JobId job)
    {
        var check = enabled;
        if (ImGui.Checkbox($"启用本阶段自定义初始资源##{idPrefix}_init_en", ref check))
        {
            setEnabled(check);
            Plugin.Config.Save();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton($"恢复默认##{idPrefix}_init_reset"))
        {
            resetAction();
            copyFeedbackUntil = DateTime.MinValue;
            Plugin.Config.Save();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton($"复制到全部阶段##{idPrefix}_init_copy_all"))
        {
            InitialResourceApplier.CopyToAllScenarios(scenarioKey, job);
            copyFeedbackUntil = DateTime.UtcNow.AddSeconds(2.5);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("将当前职业的初始资源配置复制到 P1–P5 全部阶段（覆盖各阶段同职业配置）。");

        if (DateTime.UtcNow < copyFeedbackUntil)
        {
            ImGui.SameLine();
            ImGui.TextColored(CopiedColor, "已复制到全部阶段");
        }
    }

    private static bool DrawChargeCooldownRow(
        string label,
        string id,
        float chargeSec,
        float labelCol,
        float itemWidth,
        ref int charges,
        ref float remainingToFullSec)
    {
        var changed = false;
        var prevCharges = Math.Clamp(charges, 0, 2);
        var idx = prevCharges;
        ImGui.TextUnformatted($"{label} 充能");
        ImGui.SameLine(labelCol);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo($"{id}_chg", ref idx, ChargeOptions2, ChargeOptions2.Length))
        {
            charges = idx;
            remainingToFullSec = idx switch
            {
                2 => 0f,
                1 => prevCharges == 0
                    ? Math.Clamp(remainingToFullSec - chargeSec, 1f, chargeSec)
                    : chargeSec,
                _ => prevCharges == 1
                    ? Math.Clamp(remainingToFullSec + chargeSec, chargeSec + 1f, chargeSec * 2f)
                    : chargeSec * 2f,
            };
            changed = true;
        }

        if (charges < 2)
        {
            var minRem = charges == 0 ? chargeSec + 1f : 1f;
            var maxRem = (2 - charges) * chargeSec;
            var rem = Math.Clamp(remainingToFullSec, minRem, maxRem);
            var fmt = charges == 0 ? $"%.0f s (1层 {rem - chargeSec:F0}s)" : "%.0f s";
            ImGui.TextUnformatted("  距满层剩余");
            ImGui.SameLine(labelCol);
            ImGui.SetNextItemWidth(itemWidth);
            if (ImGui.SliderFloat($"{id}_rem", ref rem, minRem, maxRem, fmt))
            {
                remainingToFullSec = MathF.Round(rem);
                changed = true;
            }
        }
        return changed;
    }

    private static bool DrawSingleCooldownRow(
        string label,
        string id,
        float maxSec,
        float labelCol,
        float itemWidth,
        ref float remainingSec)
    {
        var val = Math.Clamp(remainingSec, 0f, maxSec);
        var fmt = val <= 0.05f ? "已就绪" : "%.0f s";
        ImGui.TextUnformatted($"{label} 剩余 CD");
        ImGui.SameLine(labelCol);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderFloat($"{id}_cd", ref val, 0f, maxSec, fmt))
        {
            remainingSec = MathF.Round(val);
            return true;
        }
        return false;
    }
}
