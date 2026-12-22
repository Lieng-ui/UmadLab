using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AnoMech.Core;
using AnoMech.Core.Game;
using AnoMech.Core.Game.Party;
using AnoMech.Core.Native.Implementations;
using AnoMech.Core.SimObjects;
using AnoMech.Scenarios;
using AnoMech.Scenarios.Umad.P1Full;
using AnoMech.Scenarios.Umad.P2Full;
using AnoMech.Scenarios.Umad.P3Full;
using AnoMech.Scenarios.Umad.P4Full;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AnoMech.Scenarios.Umad.FullEncounter;

/// <summary>
/// 绝妖星（UMAD）P1–P5 全流程串联控制器：
/// - 统一提供全局标点（默认国服 Big Box）、开怪倒数、玩家职能、单人/满编、P3/P4 小抄开关及 P3/P5 结束时间。
/// - P2→P3 跳过过场动画时，按实际跳过秒数自动补偿玩家所有冷却中技能的剩余冷却时间。
/// - 进入每一 P 开头时自动存档（资源/Buff/CD），P2→P3 会在补偿完 CD 后再存档，读档时跳过重复补偿与覆盖存档。
/// </summary>
/// <summary>
/// 绝妖星全流程串联器的纯配置对象（无运行态字段），可直接交给 ScenarioSettingsSync.Serialize / Apply 原地回填持久化。
/// </summary>
public sealed class UmadChainSettings
{
    public float CountdownSeconds { get; set; } = 5f;
    public PartyRole? SelectedRole { get; set; } = PartyRole.MeleeDpsA;
    public bool SoloMode { get; set; } = false;
    public int SelectedWaymark { get; set; } = UmadEncounterChain.ResolveDefaultBigBoxWaymarkIndex();
    public P1TankBusterTarget P1FirstViciousDestruction { get; set; } = P1TankBusterTarget.Mt;
    public P1TankBusterTarget P1SecondViciousDestruction { get; set; } = P1TankBusterTarget.St;
    public P1TankBusterTarget P1FirstOverdrive { get; set; } = P1TankBusterTarget.St;
    public P1TankBusterTarget P1SecondOverdrive { get; set; } = P1TankBusterTarget.Mt;
    public UltimateEmbraceMode P2FirstUltimateEmbrace { get; set; } = UltimateEmbraceMode.DualTankShare;
    public UltimateEmbraceMode P2SecondUltimateEmbrace { get; set; } = UltimateEmbraceMode.DualTankShare;
    public bool EnableP3CheatSheet { get; set; } = true;
    public bool EnableP4CheatSheet { get; set; } = true;
    public P4CheatSheetMode P4CheatSheetMode { get; set; } = P4CheatSheetMode.SelfSolution;
    public BlackHoleTetherPriority P3TetherPriority { get; set; } = BlackHoleTetherPriority.Random;
    public P3TankTargetBoss P3Decisive1MtBoss { get; set; } = P3TankTargetBoss.Exdeath;
    public P3TankTargetBoss P3Decisive2MtBoss { get; set; } = P3TankTargetBoss.Chaos;
    public P3ThunderSoloTank P3Thunder1Solo { get; set; } = P3ThunderSoloTank.Mt;
    public P3ThunderSwapOrder P3Thunder2Swap { get; set; } = P3ThunderSwapOrder.MtThenSt;
    public P3ThunderSwapOrder P3Thunder3Swap { get; set; } = P3ThunderSwapOrder.MtThenSt;
    public P3ThunderSoloTank P3Thunder4Solo { get; set; } = P3ThunderSoloTank.St;
    public P3ThunderSwapOrder P3Thunder5Swap { get; set; } = P3ThunderSwapOrder.StThenMt;
    public P3TankLbUser P3TankLbUser { get; set; } = P3TankLbUser.Mt;
    public float P3ChaosKillDelayAfterBigBangSec { get; set; } = 12.5f;
    public float P3ExdeathKillDelayAfterChaosSec { get; set; } = 6.0f;
    public float P3BossFollowStopOffset { get; set; } = UmadP3FullStateOverrides.DefaultBossFollowStopOffset;
    public float P3BossFollowChaseOffset { get; set; } = UmadP3FullStateOverrides.DefaultBossFollowChaseOffset;
    public float P5ClearTimeSec { get; set; } = 205.0f;
}

public sealed class UmadEncounterChain : IDisposable
{
    public sealed record StageSpec(
        int PhaseNumber,
        string Label,
        string[] CandidateScenarioNames,
        float TargetUntargetableWindowSec,
        float DefaultBuiltInTailSec);

    public const float ScenarioSettleSec = 1.00f;
    public const float CheckpointCountdownSec = 5.00f;
    public const float RealP2ToP3UntargetableSec = 46.06f;
    public const float P3PreTargetableSec = 0.80f;
    public const float P3BigBangCombatSec = 282.95f;
    private const int RecastGroupCount = 80;

    public static readonly StageSpec[] Stages =
    [
        new(1, "P1 凯夫卡",   ["P1 Full"],                                       10.35f,  9.35f),
        new(2, "P2 神凯夫卡", ["P2 Full"],       17.50f, 16.50f),
        new(3, "P3 双神",     ["P3 Full"],                       4.46f,  0.00f),
        new(4, "P4 凯夫卡",   ["P4 Full"],                      30.99f, 29.99f),
        new(5, "P5 神凯夫卡", ["P5 Full"],                       0.00f,  0.00f),
    ];

    private static readonly (PartyRole? Role, string ShortName, string DisplayName)[] RoleOptions =
    [
        (null,                    "auto", "自动"),
        (PartyRole.MainTank,      "mt",   "MT"),
        (PartyRole.OffTank,       "st",   "ST"),
        (PartyRole.RegenHealer,   "h1",   "H1"),
        (PartyRole.ShieldHealer,  "h2",   "H2"),
        (PartyRole.MeleeDpsA,     "d1",   "D1"),
        (PartyRole.MeleeDpsB,     "d2",   "D2"),
        (PartyRole.PhysRangedDps, "d3",   "D3"),
        (PartyRole.CasterDps,     "d4",   "D4"),
    ];

    private readonly Game game;
    private readonly Action<string>? notify;
    private readonly float[] builtInTailOverrideSec;
    private readonly EncounterCheckpoint?[] checkpoints;

    private int currentStageIndex = -1;
    private bool active;
    private bool inInstance;
    private bool ownsInstance;

    private int pendingNextIndex = -1;
    private float transitionWaitRemaining;

    public int StartPhaseIndex { get; set; }

    public UmadChainSettings Settings { get; } = new();

    public float CountdownSeconds { get => Settings.CountdownSeconds; set => Settings.CountdownSeconds = value; }
    public PartyRole? SelectedRole { get => Settings.SelectedRole; set => Settings.SelectedRole = value; }
    public bool SoloMode { get => Settings.SoloMode; set => Settings.SoloMode = value; }
    public int SelectedWaymark { get => Settings.SelectedWaymark; set => Settings.SelectedWaymark = value; }
    public P1TankBusterTarget P1FirstViciousDestruction { get => Settings.P1FirstViciousDestruction; set => Settings.P1FirstViciousDestruction = value; }
    public P1TankBusterTarget P1SecondViciousDestruction { get => Settings.P1SecondViciousDestruction; set => Settings.P1SecondViciousDestruction = value; }
    public P1TankBusterTarget P1FirstOverdrive { get => Settings.P1FirstOverdrive; set => Settings.P1FirstOverdrive = value; }
    public P1TankBusterTarget P1SecondOverdrive { get => Settings.P1SecondOverdrive; set => Settings.P1SecondOverdrive = value; }
    public UltimateEmbraceMode P2FirstUltimateEmbrace { get => Settings.P2FirstUltimateEmbrace; set => Settings.P2FirstUltimateEmbrace = value; }
    public UltimateEmbraceMode P2SecondUltimateEmbrace { get => Settings.P2SecondUltimateEmbrace; set => Settings.P2SecondUltimateEmbrace = value; }
    public bool EnableP3CheatSheet { get => Settings.EnableP3CheatSheet; set => Settings.EnableP3CheatSheet = value; }
    public bool EnableP4CheatSheet { get => Settings.EnableP4CheatSheet; set => Settings.EnableP4CheatSheet = value; }
    public P4CheatSheetMode P4CheatSheetMode { get => Settings.P4CheatSheetMode; set => Settings.P4CheatSheetMode = value; }
    public BlackHoleTetherPriority P3TetherPriority { get => Settings.P3TetherPriority; set => Settings.P3TetherPriority = value; }
    public P3TankTargetBoss P3Decisive1MtBoss { get => Settings.P3Decisive1MtBoss; set => Settings.P3Decisive1MtBoss = value; }
    public P3TankTargetBoss P3Decisive2MtBoss { get => Settings.P3Decisive2MtBoss; set => Settings.P3Decisive2MtBoss = value; }
    public P3ThunderSoloTank P3Thunder1Solo { get => Settings.P3Thunder1Solo; set => Settings.P3Thunder1Solo = value; }
    public P3ThunderSwapOrder P3Thunder2Swap { get => Settings.P3Thunder2Swap; set => Settings.P3Thunder2Swap = value; }
    public P3ThunderSwapOrder P3Thunder3Swap { get => Settings.P3Thunder3Swap; set => Settings.P3Thunder3Swap = value; }
    public P3ThunderSoloTank P3Thunder4Solo { get => Settings.P3Thunder4Solo; set => Settings.P3Thunder4Solo = value; }
    public P3ThunderSwapOrder P3Thunder5Swap { get => Settings.P3Thunder5Swap; set => Settings.P3Thunder5Swap = value; }
    public P3TankLbUser P3TankLbUser { get => Settings.P3TankLbUser; set => Settings.P3TankLbUser = value; }
    public float P3ChaosKillDelayAfterBigBangSec { get => Settings.P3ChaosKillDelayAfterBigBangSec; set => Settings.P3ChaosKillDelayAfterBigBangSec = value; }
    public float P3ExdeathKillDelayAfterChaosSec { get => Settings.P3ExdeathKillDelayAfterChaosSec; set => Settings.P3ExdeathKillDelayAfterChaosSec = value; }
    public float P3BossFollowStopOffset { get => Settings.P3BossFollowStopOffset; set => Settings.P3BossFollowStopOffset = value; }
    public float P3BossFollowChaseOffset { get => Settings.P3BossFollowChaseOffset; set => Settings.P3BossFollowChaseOffset = value; }
    public float P5ClearTimeSec { get => Settings.P5ClearTimeSec; set => Settings.P5ClearTimeSec = value; }

    public bool IsActive => active;
    public bool IsInChainSession => active || (ownsInstance && game.World.Map.IsInInstance);
    public bool IsWaitingTransition => active && pendingNextIndex >= 0;
    public float TransitionWaitRemaining => transitionWaitRemaining;
    public int CurrentStageIndex => currentStageIndex;
    public int PendingNextStageIndex => pendingNextIndex;

    public UmadEncounterChain(Game game, Action<string>? notify = null)
    {
        this.game = game;
        this.notify = notify;
        builtInTailOverrideSec = Stages.Select(s => s.DefaultBuiltInTailSec).ToArray();
        checkpoints = new EncounterCheckpoint?[Stages.Length];
        this.game.RunFinished += OnRunFinished;
        this.game.InstanceExited += OnInstanceExited;
    }

    internal static int ResolveDefaultBigBoxWaymarkIndex()
    {
        var presets = UmadZone.Instance.WaymarkPresets;
        for (var i = 0; i < presets.Count; i++)
        {
            if (presets[i].Name.Contains("Big Box", StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return 0;
    }

    public static IReadOnlyList<(PartyRole? Role, string ShortName, string DisplayName)> GetRoleOptions() => RoleOptions;

    public static IReadOnlyList<WaymarkLayout> GetWaymarkPresets() => UmadZone.Instance.WaymarkPresets;

    public static string FormatWaymarkLabel(WaymarkLayout layout) =>
        layout.Name.Contains("Big Box", StringComparison.OrdinalIgnoreCase)
            ? $"{layout.Name} (国服默认)"
            : layout.Name;

    public EncounterCheckpoint? GetCheckpoint(int stageIndex) =>
        (stageIndex >= 0 && stageIndex < checkpoints.Length) ? checkpoints[stageIndex] : null;

    public bool HasAnyCheckpoint => checkpoints.Any(c => c is not null);

    public void SetP1FirstViciousDestruction(P1TankBusterTarget tank)
    {
        P1FirstViciousDestruction = tank;
        P1SecondViciousDestruction = tank == P1TankBusterTarget.Mt ? P1TankBusterTarget.St : P1TankBusterTarget.Mt;
    }

    public void SetP1SecondViciousDestruction(P1TankBusterTarget tank)
    {
        P1SecondViciousDestruction = tank;
        P1FirstViciousDestruction = tank == P1TankBusterTarget.Mt ? P1TankBusterTarget.St : P1TankBusterTarget.Mt;
    }

    public void SetP1FirstOverdrive(P1TankBusterTarget tank)
    {
        P1FirstOverdrive = tank;
        P1SecondOverdrive = tank == P1TankBusterTarget.Mt ? P1TankBusterTarget.St : P1TankBusterTarget.Mt;
    }

    public void SetP1SecondOverdrive(P1TankBusterTarget tank)
    {
        P1SecondOverdrive = tank;
        P1FirstOverdrive = tank == P1TankBusterTarget.Mt ? P1TankBusterTarget.St : P1TankBusterTarget.Mt;
    }

    public void ResetP1TankBusterDefaults()
    {
        P1FirstViciousDestruction = P1TankBusterTarget.Mt;
        P1SecondViciousDestruction = P1TankBusterTarget.St;
        P1FirstOverdrive = P1TankBusterTarget.St;
        P1SecondOverdrive = P1TankBusterTarget.Mt;
    }

    public void SetP3Decisive1MtBoss(P3TankTargetBoss boss)
    {
        if (P3Decisive1MtBoss == boss) return;
        P3Decisive1MtBoss = boss;
        SyncP3ThunderSoloFromDecisive();
    }

    public void SetP3Decisive2MtBoss(P3TankTargetBoss boss)
    {
        if (P3Decisive2MtBoss == boss) return;
        P3Decisive2MtBoss = boss;
        SyncP3ThunderSoloFromDecisive();
    }

    private void SyncP3ThunderSoloFromDecisive()
    {
        SetP3Thunder1Solo(P3Decisive1MtBoss == P3TankTargetBoss.Exdeath ? P3ThunderSoloTank.Mt : P3ThunderSoloTank.St);
        var d1Swap = P3Decisive1MtBoss == P3TankTargetBoss.Exdeath ? P3ThunderSwapOrder.MtThenSt : P3ThunderSwapOrder.StThenMt;
        var d2Swap = P3Decisive2MtBoss == P3TankTargetBoss.Exdeath ? P3ThunderSwapOrder.MtThenSt : P3ThunderSwapOrder.StThenMt;
        P3Thunder2Swap = d1Swap;
        P3Thunder3Swap = d1Swap;
        P3Thunder5Swap = d2Swap;
    }

    public void SetP3Thunder1Solo(P3ThunderSoloTank tank)
    {
        P3Thunder1Solo = tank;
        P3Thunder4Solo = tank == P3ThunderSoloTank.Mt ? P3ThunderSoloTank.St : P3ThunderSoloTank.Mt;
    }

    public void SetP3Thunder4Solo(P3ThunderSoloTank tank)
    {
        P3Thunder4Solo = tank;
        P3Thunder1Solo = tank == P3ThunderSoloTank.Mt ? P3ThunderSoloTank.St : P3ThunderSoloTank.Mt;
    }

    public void ResetP3TankAndThunderDefaults()
    {
        P3Decisive1MtBoss = P3TankTargetBoss.Exdeath;
        P3Decisive2MtBoss = P3TankTargetBoss.Chaos;
        P3Thunder1Solo = P3ThunderSoloTank.Mt;
        P3Thunder2Swap = P3ThunderSwapOrder.MtThenSt;
        P3Thunder3Swap = P3ThunderSwapOrder.MtThenSt;
        P3Thunder4Solo = P3ThunderSoloTank.St;
        P3Thunder5Swap = P3ThunderSwapOrder.StThenMt;
        P3TankLbUser = P3TankLbUser.Mt;
    }

    public void SetP3BossFollowStopOffset(float value)
    {
        P3BossFollowStopOffset = UmadP3FullStateOverrides.ClampBossFollowStopOffset(value);
        P3BossFollowChaseOffset = MathF.Max(P3BossFollowChaseOffset, P3BossFollowStopOffset);
    }

    public void SetP3BossFollowChaseOffset(float value)
    {
        P3BossFollowChaseOffset = UmadP3FullStateOverrides.ClampBossFollowChaseOffset(value);
        P3BossFollowStopOffset = MathF.Min(P3BossFollowStopOffset, P3BossFollowChaseOffset);
    }

    public void ResetP3BossFollowDefaults()
    {
        P3BossFollowStopOffset = UmadP3FullStateOverrides.DefaultBossFollowStopOffset;
        P3BossFollowChaseOffset = UmadP3FullStateOverrides.DefaultBossFollowChaseOffset;
    }

    public void ClearCheckpoints()
    {
        Array.Clear(checkpoints);
        notify?.Invoke("[UmadChain] 已清空全部阶段存档。");
    }

    public void ApplyWaymarkImmediatelyIfInInstance()
    {
        var presets = UmadZone.Instance.WaymarkPresets;
        if (presets.Count == 0) return;
        var idx = Math.Clamp(SelectedWaymark, 0, presets.Count - 1);
        SelectedWaymark = idx;
        if (game.World.Map.IsInInstance)
            game.World.PlaceWaymarks(presets[idx].Markers);
    }

    public float GetBuiltInTailSec(int stageIndex) =>
        (stageIndex >= 0 && stageIndex < builtInTailOverrideSec.Length) ? builtInTailOverrideSec[stageIndex] : 0f;

    public void SetBuiltInTailSec(int stageIndex, float seconds)
    {
        if (stageIndex >= 0 && stageIndex < builtInTailOverrideSec.Length)
            builtInTailOverrideSec[stageIndex] = MathF.Max(0f, seconds);
    }

    public float GetExtraWaitSec(int stageIndex)
    {
        if (stageIndex < 0 || stageIndex >= Stages.Length) return 0f;
        var target = Stages[stageIndex].TargetUntargetableWindowSec;
        if (target <= 0f) return 0f;
        return MathF.Max(0f, target - builtInTailOverrideSec[stageIndex] - ScenarioSettleSec);
    }

    public float GetP2ToP3SkippedCutsceneSec()
    {
        var actualWait = GetBuiltInTailSec(1) + ScenarioSettleSec + GetExtraWaitSec(1) + P3PreTargetableSec;
        return MathF.Max(0f, RealP2ToP3UntargetableSec - actualWait);
    }

    public IScenario? ResolveScenario(int stageIndex)
    {
        if (stageIndex < 0 || stageIndex >= Stages.Length) return null;
        foreach (var candidate in Stages[stageIndex].CandidateScenarioNames)
        {
            var found = game.Catalog.Scenarios.FirstOrDefault(s =>
                s.DisplayName().Equals(candidate, StringComparison.Ordinal) ||
                s.Name.Equals(candidate, StringComparison.Ordinal));
            if (found != null) return found;
        }
        return null;
    }

    public bool StartFromPhase(int phaseIndex, bool? soloOverride = null, PartyRole? roleOverride = null, bool applyRoleOverride = false, float? countdownOverride = null)
    {
        phaseIndex = Math.Clamp(phaseIndex, 0, Stages.Length - 1);
        if (soloOverride.HasValue) SoloMode = soloOverride.Value;
        if (applyRoleOverride) SelectedRole = roleOverride;
        if (countdownOverride.HasValue) CountdownSeconds = Math.Clamp(countdownOverride.Value, 0f, 30f);

        var scenario = ResolveScenario(phaseIndex);
        if (scenario == null)
        {
            var expected = string.Join(" / ", Stages[phaseIndex].CandidateScenarioNames);
            notify?.Invoke($"[UmadChain] 未在 ScenarioCatalog 中找到 {Stages[phaseIndex].Label}（期望名称: {expected}）。");
            return false;
        }

        pendingNextIndex = -1;
        transitionWaitRemaining = 0f;
        currentStageIndex = phaseIndex;
        active = true;

        var alreadyInInstance = game.World.Map.IsInInstance;
        LaunchStage(phaseIndex, scenario, enterFresh: !alreadyInInstance, keepPlayerState: false, isChainedFollowup: false, restoreCheckpoint: null);
        return true;
    }

    public bool LoadCheckpoint(int stageIndex)
    {
        var checkpoint = GetCheckpoint(stageIndex);
        if (checkpoint is null)
        {
            notify?.Invoke($"[UmadChain] 未找到 {Stages[Math.Clamp(stageIndex, 0, Stages.Length - 1)].Label} 的存档。");
            return false;
        }

        var scenario = ResolveScenario(stageIndex);
        if (scenario == null)
        {
            notify?.Invoke($"[UmadChain] 未在 ScenarioCatalog 中找到 {Stages[stageIndex].Label}，无法读档。");
            return false;
        }

        var currentJob = Plugin.ObjectTable.LocalPlayer?.ClassJob.RowId ?? 0u;
        if (checkpoint.ClassJobId != 0 && currentJob != 0 && checkpoint.ClassJobId != currentJob)
            notify?.Invoke("[UmadChain] 提示：当前职业与存档职业不同，已尽量恢复冷却与 Buff。");

        pendingNextIndex = -1;
        transitionWaitRemaining = 0f;
        currentStageIndex = stageIndex;
        active = true;

        var alreadyInInstance = game.World.Map.IsInInstance;
        LaunchStage(stageIndex, scenario, enterFresh: !alreadyInInstance, keepPlayerState: false, isChainedFollowup: true, restoreCheckpoint: checkpoint);
        return true;
    }

    public void Stop()
    {
        active = false;
        pendingNextIndex = -1;
        transitionWaitRemaining = 0f;
        currentStageIndex = -1;
        game.Reset();
        inInstance = game.World.Map.IsInInstance;
        if (!inInstance) ownsInstance = false;
        notify?.Invoke("[UmadChain] 已停止串联并重置场景。");
    }

    public void CancelFromExternal(bool exitedInstance)
    {
        if (exitedInstance)
        {
            inInstance = false;
            ownsInstance = false;
        }
        if (!active && pendingNextIndex < 0 && currentStageIndex < 0) return;
        active = false;
        pendingNextIndex = -1;
        transitionWaitRemaining = 0f;
        currentStageIndex = -1;
    }

    private void OnInstanceExited() => CancelFromExternal(exitedInstance: true);

    public void Tick(float deltaSeconds)
    {
        if (!active || pendingNextIndex < 0) return;

        transitionWaitRemaining -= deltaSeconds;
        if (transitionWaitRemaining > 0f) return;

        var nextIndex = pendingNextIndex;
        pendingNextIndex = -1;
        transitionWaitRemaining = 0f;

        var nextScenario = ResolveScenario(nextIndex);
        if (nextScenario == null)
        {
            notify?.Invoke($"[UmadChain] 找不到下一阶段 {Stages[nextIndex].Label}，已停止串联。");
            active = false;
            return;
        }

        currentStageIndex = nextIndex;
        LaunchStage(nextIndex, nextScenario, enterFresh: false, keepPlayerState: true, isChainedFollowup: true, restoreCheckpoint: null);
    }

    public static bool TryParseRole(string token, out PartyRole? role)
    {
        var key = token.Trim().ToLowerInvariant();
        foreach (var opt in RoleOptions)
        {
            if (opt.ShortName == key)
            {
                role = opt.Role;
                return true;
            }
        }
        role = null;
        return false;
    }

    public string FormatRoleLabel()
    {
        foreach (var opt in RoleOptions)
            if (opt.Role == SelectedRole) return opt.DisplayName;
        return SelectedRole?.ToString() ?? "Auto";
    }

    private void OnRunFinished(bool success)
    {
        if (!active) return;

        if (!success)
        {
            notify?.Invoke($"[UmadChain] {Stages[currentStageIndex].Label} 未正常完成（团灭或中断），串联已暂停。");
            active = false;
            pendingNextIndex = -1;
            transitionWaitRemaining = 0f;
            return;
        }

        var nextIndex = currentStageIndex + 1;
        if (nextIndex >= Stages.Length)
        {
            notify?.Invoke("[UmadChain] 绝妖星 P1–P5 全流程已跑完！");
            active = false;
            return;
        }

        var nextScenario = ResolveScenario(nextIndex);
        if (nextScenario == null)
        {
            notify?.Invoke($"[UmadChain] 已完成 {Stages[currentStageIndex].Label}；未注册 {Stages[nextIndex].Label}，串联到此结束。");
            active = false;
            return;
        }

        var extraWait = GetExtraWaitSec(currentStageIndex);
        if (extraWait > 0.01f)
        {
            pendingNextIndex = nextIndex;
            transitionWaitRemaining = extraWait;
            DiagnosticLog.Info($"[UmadChain] P{currentStageIndex + 1}->P{nextIndex + 1} 等待补齐不可选中窗口 {extraWait:F2}s");
            return;
        }

        currentStageIndex = nextIndex;
        LaunchStage(nextIndex, nextScenario, enterFresh: false, keepPlayerState: true, isChainedFollowup: true, restoreCheckpoint: null);
    }

    private void LaunchStage(
        int stageIndex,
        IScenario scenario,
        bool enterFresh,
        bool keepPlayerState,
        bool isChainedFollowup,
        EncounterCheckpoint? restoreCheckpoint)
    {
        var isRestore = restoreCheckpoint is not null;
        var countdownToApply = isRestore ? CheckpointCountdownSec : (isChainedFollowup ? 0f : CountdownSeconds);
        ApplyStageOverrides(stageIndex, scenario, countdownToApply, suppressNextCountdown: !isRestore && isChainedFollowup);

        var presets = UmadZone.Instance.WaymarkPresets;
        var waymarkIdx = presets.Count > 0 ? Math.Clamp(SelectedWaymark, 0, presets.Count - 1) : 0;

        var party = new LocalPartyProvider
        {
            RoleOverride = SelectedRole,
            Solo = SoloMode,
        };
        int? ai = (SoloMode || scenario.AiStrats.Count == 0) ? null : 0;

        var p = new RunScenarioParams(
            Scenario: scenario,
            Party: party,
            SelectedAi: ai,
            SelectedWaymark: waymarkIdx,
            Seed: null,
            KeepPlayerState: keepPlayerState);

        void OnStarted(string modeLabel)
        {
            inInstance = true;
            ownsInstance = true;
            if (restoreCheckpoint is not null)
            {
                restoreCheckpoint.TryRestore(game.Player);
                if (countdownToApply > 0f && !restoreCheckpoint.SkipPostCountdownRestore)
                    game.World.Events.Add(countdownToApply, () => restoreCheckpoint.TryRestore(game.Player));
                notify?.Invoke($"[UmadChain] 已读档回到 {Stages[stageIndex].Label} 开头（Buff {restoreCheckpoint.Statuses.Length} / 冷却中 {restoreCheckpoint.ActiveCooldownCount}），{countdownToApply:F0}s 倒数后开战。");
            }
            else
            {
                if (isChainedFollowup && stageIndex == 2)
                {
                    var skipped = GetP2ToP3SkippedCutsceneSec();
                    if (skipped > 0.1f)
                        AdvancePlayerTransitionState(skipped, game.Player);
                }

                if (isChainedFollowup && stageIndex == 4)
                {
                    var p5LeadDelay = MathF.Max(0f, AnoMech.Scenarios.Umad.P5Full.UmadP5FullScenario.PreTargetableDurationSec - CheckpointCountdownSec);
                    checkpoints[stageIndex] = EncounterCheckpoint
                        .CaptureCurrent(stageIndex, Stages[stageIndex].Label, game.Player)
                        .AdvanceBy(p5LeadDelay, skipPostCountdownRestore: true);
                    if (p5LeadDelay > 0.1f)
                    {
                        game.World.Events.Add(p5LeadDelay, () =>
                        {
                            if (!active || currentStageIndex != stageIndex || game.Player is null || game.Player.Dead) return;
                            checkpoints[stageIndex] = EncounterCheckpoint.CaptureCurrent(stageIndex, Stages[stageIndex].Label, game.Player, skipPostCountdownRestore: true);
                        });
                    }
                }
                else
                {
                    checkpoints[stageIndex] = EncounterCheckpoint.CaptureCurrent(stageIndex, Stages[stageIndex].Label, game.Player);
                }
            }
            DiagnosticLog.Info(
                $"[UmadChain] {modeLabel} P{stageIndex + 1} ({scenario.Name}), role={SelectedRole?.ToString() ?? "Auto"}, solo={SoloMode}, cd={countdownToApply:F0}s, waymark={waymarkIdx}, keepState={keepPlayerState}, restore={(restoreCheckpoint is not null)}");
        }

        if (enterFresh)
        {
            ZoneControl.EndSpeedBuffs();
            game.EnterAndStart(p, SessionMode.Local, err =>
            {
                if (!string.IsNullOrEmpty(err))
                {
                    if (err.Contains("already in", StringComparison.OrdinalIgnoreCase))
                    {
                        inInstance = true;
                        var retry = p with { KeepPlayerState = restoreCheckpoint is null };
                        game.StartScenario(retry, retryErr =>
                        {
                            if (!string.IsNullOrEmpty(retryErr))
                            {
                                notify?.Invoke($"[UmadChain] 场内切入 P{stageIndex + 1} 失败: {retryErr}");
                                active = false;
                                return;
                            }
                            OnStarted(restoreCheckpoint is not null ? "读档启动" : "场内启动");
                        });
                        return;
                    }

                    notify?.Invoke($"[UmadChain] 进图启动 P{stageIndex + 1} 失败: {err}");
                    active = false;
                    inInstance = false;
                    ownsInstance = false;
                    return;
                }
                OnStarted(restoreCheckpoint is not null ? "读档进图" : "进图启动");
            });
        }
        else
        {
            game.StartScenario(p, err =>
            {
                if (!string.IsNullOrEmpty(err))
                {
                    notify?.Invoke($"[UmadChain] 衔接 P{stageIndex + 1} 失败: {err}");
                    active = false;
                    return;
                }
                OnStarted(restoreCheckpoint is not null ? "读档重开" : "无缝衔接");
            });
        }
    }

    private void ApplyStageOverrides(int stageIndex, IScenario scenario, float seconds, bool suppressNextCountdown)
    {
        if (scenario.SettingsOverrides is { } ov)
        {
            SetPropertyIfWritable(ov, "CountdownSeconds", seconds);

            if (stageIndex == 0)
            {
                SetPropertyIfWritable(ov, "FirstViciousDestruction", P1FirstViciousDestruction);
                SetPropertyIfWritable(ov, "SecondViciousDestruction", P1SecondViciousDestruction);
                SetPropertyIfWritable(ov, "FirstOverdrive", P1FirstOverdrive);
                SetPropertyIfWritable(ov, "SecondOverdrive", P1SecondOverdrive);
            }
            else if (stageIndex == 1)
            {
                SetPropertyIfWritable(ov, "FirstUltimateEmbrace", P2FirstUltimateEmbrace);
                SetPropertyIfWritable(ov, "SecondUltimateEmbrace", P2SecondUltimateEmbrace);
            }
            else if (stageIndex == 2)
            {
                SetPropertyIfWritable(ov, "EnableCheatSheet", EnableP3CheatSheet);
                SetPropertyIfWritable(ov, "TetherPriority", P3TetherPriority);
                SetPropertyIfWritable(ov, "Decisive1MtBoss", P3Decisive1MtBoss);
                SetPropertyIfWritable(ov, "Decisive2MtBoss", P3Decisive2MtBoss);
                SetPropertyIfWritable(ov, "Thunder1Solo", P3Thunder1Solo);
                SetPropertyIfWritable(ov, "Thunder2Swap", P3Thunder2Swap);
                SetPropertyIfWritable(ov, "Thunder3Swap", P3Thunder3Swap);
                SetPropertyIfWritable(ov, "Thunder4Solo", P3Thunder4Solo);
                SetPropertyIfWritable(ov, "Thunder5Swap", P3Thunder5Swap);
                SetPropertyIfWritable(ov, "TankLbUser", P3TankLbUser);
                SetPropertyIfWritable(ov, "ChaosKillDelayAfterBigBangSec", Math.Clamp(P3ChaosKillDelayAfterBigBangSec, 5.0f, 25.0f));
                SetPropertyIfWritable(ov, "ExdeathKillDelayAfterChaosSec", Math.Clamp(P3ExdeathKillDelayAfterChaosSec, 2.0f, 9.5f));
                var p3Stop = UmadP3FullStateOverrides.ClampBossFollowStopOffset(P3BossFollowStopOffset);
                var p3Chase = MathF.Max(p3Stop, UmadP3FullStateOverrides.ClampBossFollowChaseOffset(P3BossFollowChaseOffset));
                SetPropertyIfWritable(ov, "BossFollowStopOffset", p3Stop);
                SetPropertyIfWritable(ov, "BossFollowChaseOffset", p3Chase);
            }
            else if (stageIndex == 3)
            {
                SetPropertyIfWritable(ov, "EnableCheatSheet", EnableP4CheatSheet);
                SetPropertyIfWritable(ov, "CheatSheetMode", P4CheatSheetMode);
            }
            else if (stageIndex == 4)
            {
                SetPropertyIfWritable(ov, "ClearTimeSec", Math.Clamp(P5ClearTimeSec, 160.0f, 220.0f));
                SetPropertyIfWritable(ov, "PlayOpeningTransitionWhenSolo", suppressNextCountdown);
            }
        }

        var suppressField = scenario.GetType().GetField("SuppressNextCountdown");
        SetSuppressNextCountdown(scenario, suppressNextCountdown);
    }

    internal static void SetSuppressNextCountdown(IScenario scenario, bool suppress)
    {
        var suppressField = scenario.GetType().GetField("SuppressNextCountdown");
        if (suppressField != null && suppressField.IsStatic && suppressField.FieldType == typeof(bool))
            suppressField.SetValue(null, suppress);
    }

    internal void ApplyStageOverridesForMultiplayer(int stageIndex, IScenario scenario, bool isChainedFollowup)
    {
        var countdownToApply = isChainedFollowup ? 0f : Math.Clamp(CountdownSeconds, 0f, 15f);
        ApplyStageOverrides(stageIndex, scenario, countdownToApply, suppressNextCountdown: isChainedFollowup);
    }

    internal void OnMultiplayerStageStarted(bool isChainedFollowup, float advanceCooldownsSec)
    {
        if (isChainedFollowup && advanceCooldownsSec > 0.1f)
            AdvancePlayerTransitionState(advanceCooldownsSec, game.Player);
    }

    private static void SetPropertyIfWritable<T>(object target, string propertyName, T value)
    {
        var prop = target.GetType().GetProperty(propertyName);
        if (prop != null && prop.CanWrite && prop.PropertyType == typeof(T))
            prop.SetValue(target, value);
    }

    private static unsafe void AdvancePlayerTransitionState(float seconds, SimPlayer? player)
    {
        if (seconds <= 0f) return;
        var am = ActionManager.Instance();
        var adjusted = 0;
        if (am != null)
        {
            for (var i = 0; i < RecastGroupCount; i++)
            {
                var recast = am->GetRecastGroupDetail(i);
                if (recast == null || !recast->IsActive) continue;
                var nextElapsed = recast->Elapsed + seconds;
                if (nextElapsed >= recast->Total)
                {
                    recast->IsActive = false;
                    recast->Elapsed = 0f;
                    recast->Total = 0f;
                }
                else
                {
                    recast->Elapsed = nextElapsed;
                }
                adjusted++;
            }

            if (am->Combo.Timer > 0f)
            {
                am->Combo.Timer -= seconds;
                if (am->Combo.Timer <= 0f)
                {
                    am->Combo.Timer = 0f;
                    am->Combo.Action = 0u;
                }
            }
        }

        var adjustedBuffs = player?.AdvanceStatuses(seconds) ?? 0;

        DiagnosticLog.Info($"[UmadChain] P2->P3 跳过动画补偿 -{seconds:F2}s（冷却组 {adjusted} 个，Buff {adjustedBuffs} 个）");
    }

    public void Dispose()
    {
        game.RunFinished -= OnRunFinished;
        game.InstanceExited -= OnInstanceExited;
        active = false;
        pendingNextIndex = -1;
        transitionWaitRemaining = 0f;
        inInstance = false;
        ownsInstance = false;
    }
}

public static class UmadEncounterChainUi
{
    public static void DrawBody(
        UmadEncounterChain chain,
        bool startDisabled,
        string? startDisabledReason,
        Action<PartyRole?>? onRoleChanged = null,
        bool inSession = false,
        bool isGuest = false,
        bool settingsLocked = false)
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        var labelColWidth = 152f * uiScale;
        var itemWidth = 180f * uiScale;

        if (ImGui.TreeNodeEx("基础设置###chain-setup",
                ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.FramePadding))
        {
            if (inSession && isGuest)
            {
                ImGui.TextDisabled("联机模式已启动，请等待房主设置");
            }
            else
            {
                if (!inSession)
                {
                    var roleOptions = UmadEncounterChain.GetRoleOptions();
                    var currentRoleIdx = 0;
                    for (var i = 0; i < roleOptions.Count; i++)
                    {
                        if (roleOptions[i].Role == chain.SelectedRole)
                        {
                            currentRoleIdx = i;
                            break;
                        }
                    }

                    ImGui.TextUnformatted("玩家位置");
                    ImGui.SameLine(labelColWidth);
                    ImGui.SetNextItemWidth(itemWidth);
                    if (ImGui.BeginCombo("##umad_role", roleOptions[currentRoleIdx].DisplayName))
                    {
                        for (var i = 0; i < roleOptions.Count; i++)
                        {
                            var selected = i == currentRoleIdx;
                            if (ImGui.Selectable(roleOptions[i].DisplayName, selected))
                            {
                                var picked = roleOptions[i].Role;
                                if (onRoleChanged != null)
                                    onRoleChanged(picked);
                                else
                                    chain.SelectedRole = picked;
                            }
                            if (selected) ImGui.SetItemDefaultFocus();
                        }
                        ImGui.EndCombo();
                    }
                }

                ImGui.BeginDisabled(settingsLocked);
                var cd = chain.CountdownSeconds;
                ImGui.TextUnformatted("开怪倒数");
                ImGui.SameLine(labelColWidth);
                ImGui.SetNextItemWidth(itemWidth);
                if (ImGui.SliderFloat("##umad_cd", ref cd, 0f, 15f, "%.0f s"))
                    chain.CountdownSeconds = MathF.Round(cd);

                var startPhaseIdx = Math.Clamp(chain.StartPhaseIndex, 0, UmadEncounterChain.Stages.Length - 1);
                ImGui.TextUnformatted("起始阶段");
                ImGui.SameLine(labelColWidth);
                ImGui.SetNextItemWidth(itemWidth);
                if (ImGui.BeginCombo("##umad_start_phase", UmadEncounterChain.Stages[startPhaseIdx].Label))
                {
                    for (var i = 0; i < UmadEncounterChain.Stages.Length; i++)
                    {
                        var selected = i == startPhaseIdx;
                        if (ImGui.Selectable(UmadEncounterChain.Stages[i].Label, selected))
                            chain.StartPhaseIndex = i;
                        if (selected) ImGui.SetItemDefaultFocus();
                    }
                    ImGui.EndCombo();
                }
                ImGui.EndDisabled();
            }

            ImGui.TreePop();
        }

        ImGui.Spacing();

        if (ImGui.TreeNodeEx("阶段设置###chain-stage-settings-v2",
                ImGuiTreeNodeFlags.FramePadding))
        {
            if (inSession && isGuest)
            {
                ImGui.TextDisabled("联机模式已启动，请等待房主设置");
            }
            else
            {
                ImGui.BeginChild("##chain_stage_settings_scroll", new Vector2(420f * uiScale, 360f * uiScale), false);
                ImGui.BeginDisabled(settingsLocked);
                DrawStageSettings(chain, uiScale);
                ImGui.EndDisabled();
                ImGui.EndChild();
            }
            ImGui.TreePop();
        }

        ImGui.Spacing();

        if (ImGui.TreeNodeEx("自动存档###chain-checkpoints-v2",
                ImGuiTreeNodeFlags.FramePadding))
        {
            if (inSession)
            {
                ImGui.TextDisabled("联机模式下已禁用串联器读档功能");
            }
            else
            {
                if (chain.HasAnyCheckpoint)
                {
                    if (ImGui.SmallButton("清空存档##chain_clear_cp"))
                        chain.ClearCheckpoints();
                }

                for (var i = 0; i < UmadEncounterChain.Stages.Length; i++)
                {
                    var spec = UmadEncounterChain.Stages[i];
                    var cp = chain.GetCheckpoint(i);

                    ImGui.TextUnformatted(spec.Label);
                    if (cp is not null)
                    {
                        ImGui.SameLine();
                        var loadDisabled = startDisabled || settingsLocked;
                        ImGui.BeginDisabled(loadDisabled);
                        if (ImGui.SmallButton($"读档##load_cp_{i}"))
                            chain.LoadCheckpoint(i);
                        ImGui.EndDisabled();
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        {
                            if (loadDisabled && !string.IsNullOrEmpty(startDisabledReason))
                                ImGui.SetTooltip(startDisabledReason);
                            else
                                ImGui.SetTooltip($"存档时间 {cp.CapturedAt:HH:mm:ss}\nBuff: {cp.Statuses.Length} 个 | 冷却中技能: {cp.ActiveCooldownCount} 个\n点击立即从 {spec.Label} 开头恢复并继续串联");
                        }
                    }
                }
            }

            ImGui.TreePop();
        }
    }

    private static void DrawStageSettings(UmadEncounterChain chain, float uiScale)
    {
        var labelColWidth = 176f * uiScale;
        var itemWidth = 180f * uiScale;

        ImGui.TextUnformatted("P1 死刑配置");
        ImGui.SameLine(labelColWidth);
        if (ImGui.SmallButton("恢复默认##chain_p1_reset_tb"))
            chain.ResetP1TankBusterDefaults();

        string[] p1TbLabels = ["MT", "ST"];

        var p1Vd1 = (int)chain.P1FirstViciousDestruction;
        ImGui.TextUnformatted("P1 1恶狠狠毁荡");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p1_vd1", ref p1Vd1, p1TbLabels, p1TbLabels.Length))
            chain.SetP1FirstViciousDestruction((P1TankBusterTarget)p1Vd1);

        var p1Od1 = (int)chain.P1FirstOverdrive;
        ImGui.TextUnformatted("P1 1制裁之光三连死刑");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p1_od1", ref p1Od1, p1TbLabels, p1TbLabels.Length))
            chain.SetP1FirstOverdrive((P1TankBusterTarget)p1Od1);

        var p1Vd2 = (int)chain.P1SecondViciousDestruction;
        ImGui.TextUnformatted("P1 2恶狠狠毁荡");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p1_vd2", ref p1Vd2, p1TbLabels, p1TbLabels.Length))
            chain.SetP1SecondViciousDestruction((P1TankBusterTarget)p1Vd2);

        var p1Od2 = (int)chain.P1SecondOverdrive;
        ImGui.TextUnformatted("P1 2制裁之光三连死刑");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p1_od2", ref p1Od2, p1TbLabels, p1TbLabels.Length))
            chain.SetP1SecondOverdrive((P1TankBusterTarget)p1Od2);

        ImGui.TextDisabled("注：1/2恶狠狠毁荡自动互斥，1/2制裁之光三连死刑自动互斥");
        ImGui.Separator();

        string[] embraceLabels = ["双T分摊", "MT单吃", "ST单吃"];
        var p2Embrace1 = (int)chain.P2FirstUltimateEmbrace;
        ImGui.TextUnformatted("P2 一次终末双腕");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p2_embrace1", ref p2Embrace1, embraceLabels, embraceLabels.Length))
            chain.P2FirstUltimateEmbrace = (UltimateEmbraceMode)p2Embrace1;

        var p2Embrace2 = (int)chain.P2SecondUltimateEmbrace;
        ImGui.TextUnformatted("P2 二次终末双腕");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p2_embrace2", ref p2Embrace2, embraceLabels, embraceLabels.Length))
            chain.P2SecondUltimateEmbrace = (UltimateEmbraceMode)p2Embrace2;

        string[] p3TetherPrioLabels = ["随机", "DHT (D1-4>H1-2>MT>ST)", "DHT (D1-4>H1-2>ST>MT)", "DTH (D1-4>MT>ST>H1-2)", "THD (MT>ST>H1-2>D1-4)", "TDH (MT>ST>D1-4>H1-2)", "HDT (H1-2>D1-4>MT>ST)", "HTD (H1-2>MT>ST>D1-4)"];
        var p3TetherPrio = (int)chain.P3TetherPriority;
        ImGui.TextUnformatted("P3 二运接线优先级");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_tether_prio", ref p3TetherPrio, p3TetherPrioLabels, p3TetherPrioLabels.Length))
            chain.P3TetherPriority = (BlackHoleTetherPriority)p3TetherPrio;

        ImGui.Separator();
        ImGui.TextUnformatted("P3 仇恨与暴雷死刑");
        ImGui.SameLine(labelColWidth);
        if (ImGui.SmallButton("恢复默认##chain_p3_reset_tank"))
            chain.ResetP3TankAndThunderDefaults();

        string[] p3MtBossLabels = ["MT小艾(ST卡奥斯)", "MT卡奥斯(ST小艾)"];
        string[] p3ThunderSoloLabels = ["MT 单吃两下", "ST 单吃两下"];
        string[] p3ThunderSwapLabels = ["MT -> ST 换T", "ST -> MT 换T"];
        string[] p3TankLbLabels = ["MT 开 TLB", "ST 开 TLB"];

        var p3Tlb = (int)chain.P3TankLbUser;
        ImGui.TextUnformatted("P3 一运坦克 LB");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_tlb_user", ref p3Tlb, p3TankLbLabels, p3TankLbLabels.Length))
            chain.P3TankLbUser = (P3TankLbUser)p3Tlb;

        var p3D1Mt = (int)chain.P3Decisive1MtBoss;
        ImGui.TextUnformatted("P3 1决战仇恨");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_d1_mt", ref p3D1Mt, p3MtBossLabels, p3MtBossLabels.Length))
            chain.SetP3Decisive1MtBoss((P3TankTargetBoss)p3D1Mt);

        var p3D2Mt = (int)chain.P3Decisive2MtBoss;
        ImGui.TextUnformatted("P3 2决战仇恨");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_d2_mt", ref p3D2Mt, p3MtBossLabels, p3MtBossLabels.Length))
            chain.SetP3Decisive2MtBoss((P3TankTargetBoss)p3D2Mt);

        var p3T1 = (int)chain.P3Thunder1Solo;
        ImGui.TextUnformatted("P3 1暴雷 (一运)");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_t1", ref p3T1, p3ThunderSoloLabels, p3ThunderSoloLabels.Length))
            chain.SetP3Thunder1Solo((P3ThunderSoloTank)p3T1);

        var p3T2 = (int)chain.P3Thunder2Swap;
        ImGui.TextUnformatted("P3 2暴雷 (麻将后)");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_t2", ref p3T2, p3ThunderSwapLabels, p3ThunderSwapLabels.Length))
            chain.P3Thunder2Swap = (P3ThunderSwapOrder)p3T2;

        var p3T3 = (int)chain.P3Thunder3Swap;
        ImGui.TextUnformatted("P3 3暴雷 (2决战后)");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_t3", ref p3T3, p3ThunderSwapLabels, p3ThunderSwapLabels.Length))
            chain.P3Thunder3Swap = (P3ThunderSwapOrder)p3T3;

        var p3T4 = (int)chain.P3Thunder4Solo;
        ImGui.TextUnformatted("P3 4暴雷 (二运1)");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_t4", ref p3T4, p3ThunderSoloLabels, p3ThunderSoloLabels.Length))
            chain.SetP3Thunder4Solo((P3ThunderSoloTank)p3T4);

        var p3T5 = (int)chain.P3Thunder5Swap;
        ImGui.TextUnformatted("P3 5暴雷 (二运2)");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.Combo("##umad_p3_t5", ref p3T5, p3ThunderSwapLabels, p3ThunderSwapLabels.Length))
            chain.P3Thunder5Swap = (P3ThunderSwapOrder)p3T5;

        ImGui.TextDisabled("注：1/4暴雷自动互斥");
        ImGui.Separator();

        var chaosDelay = chain.P3ChaosKillDelayAfterBigBangSec;
        ImGui.TextUnformatted("顶起后卡奥斯击杀");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderFloat("##umad_p3_chaos_kill", ref chaosDelay, 5.0f, 25.0f, "+%.1f s"))
            chain.P3ChaosKillDelayAfterBigBangSec = MathF.Round(chaosDelay * 10f) / 10f;

        var exDelay = chain.P3ExdeathKillDelayAfterChaosSec;
        ImGui.TextUnformatted("卡奥斯死后小艾击杀");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderFloat("##umad_p3_ex_kill", ref exDelay, 2.0f, 9.5f, "+%.1f s"))
            chain.P3ExdeathKillDelayAfterChaosSec = MathF.Round(exDelay * 10f) / 10f;

        ImGui.Separator();
        ImGui.TextUnformatted("P3 双神拉怪距离");
        ImGui.SameLine(labelColWidth);
        if (ImGui.SmallButton("恢复默认##chain_p3_reset_follow"))
            chain.ResetP3BossFollowDefaults();

        var p3StopOffset = chain.P3BossFollowStopOffset;
        ImGui.TextUnformatted("P3 Boss 停步距离");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderFloat("##umad_p3_follow_stop", ref p3StopOffset,
                UmadP3FullStateOverrides.MinBossFollowStopOffset,
                UmadP3FullStateOverrides.MaxBossFollowStopOffset, "+%.1f y"))
            chain.SetP3BossFollowStopOffset(p3StopOffset);
        UmadP3FullSettingsWindow.DrawBossFollowTooltip(isStop: true, chain.P3BossFollowStopOffset);

        var p3ChaseOffset = chain.P3BossFollowChaseOffset;
        ImGui.TextUnformatted("P3 Boss 追击距离");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderFloat("##umad_p3_follow_chase", ref p3ChaseOffset,
                UmadP3FullStateOverrides.MinBossFollowChaseOffset,
                UmadP3FullStateOverrides.MaxBossFollowChaseOffset, "+%.1f y"))
            chain.SetP3BossFollowChaseOffset(p3ChaseOffset);
        UmadP3FullSettingsWindow.DrawBossFollowTooltip(isStop: false, chain.P3BossFollowChaseOffset);

        ImGui.Separator();
        var p5Clear = chain.P5ClearTimeSec;
        ImGui.TextUnformatted("P5 结束时间");
        ImGui.SameLine(labelColWidth);
        ImGui.SetNextItemWidth(itemWidth);
        if (ImGui.SliderFloat("##umad_p5_clear", ref p5Clear, 160f, 220f, "%.1f s"))
            chain.P5ClearTimeSec = MathF.Round(p5Clear * 10f) / 10f;

        ImGui.Separator();
        ImGui.TextUnformatted("小抄开关");
        var p3Cheat = chain.EnableP3CheatSheet;
        if (ImGui.Checkbox("开启 P3 小抄##chain_p3_cheat", ref p3Cheat))
            chain.EnableP3CheatSheet = p3Cheat;
        var p4Cheat = chain.EnableP4CheatSheet;
        if (ImGui.Checkbox("开启 P4 小抄##chain_p4_cheat", ref p4Cheat))
            chain.EnableP4CheatSheet = p4Cheat;
        if (chain.EnableP4CheatSheet)
        {
            ImGui.Indent();
            var cheatMode = chain.P4CheatSheetMode;
            if (ImGui.RadioButton("打印自身解法##chain_p4_cs_self", cheatMode == P4CheatSheetMode.SelfSolution))
                chain.P4CheatSheetMode = P4CheatSheetMode.SelfSolution;
            if (ImGui.RadioButton("打印盗火1摇8表格宏##chain_p4_cs_daohuo", cheatMode == P4CheatSheetMode.DaohuoTableMacro))
                chain.P4CheatSheetMode = P4CheatSheetMode.DaohuoTableMacro;
            ImGui.Unindent();
        }
    }
}