using System;
using System.Numerics;
using AnoMech.Core;
using AnoMech.Core.Native.Implementations;
using AnoMech.Core.Native.Interfaces;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AnoMech.Core.UserActions.Jobs;

/// <summary>
/// R8（功能 A）：武士默想（Meditate）每 3 秒周期性攒资源（+10 剑气 +1 层剑压）。
/// 由 TimedGaugeHandler 现有 Tick / OnAction / OnCastStart 驱动，不另起任何定时器。
/// ID 已按过本日志核对：
/// - 动作 7497 (0x1D49) = 默想 (Meditate)
/// - 状态 1231 (0x04CF) = 默想（持续 15s；注：1232 / 0x04D0 为心眼）
/// </summary>
public static unsafe class SamuraiMeditateTick
{
    public const uint MeditateActionId = 7497;   // 0x1D49 默想
    public const ushort MeditateStatusId = 1231; // 0x04CF 默想状态
    private const float MeditateDurationSec = 15.0f;
    private const float TickIntervalSec = 3.0f;
    private const float MoveInterruptDistSq = 0.0025f; // 0.05m 位移兜底

    private static float accumulator;
    private static Vector3? startPosition;

    public static void Reset()
    {
        accumulator = 0f;
        startPosition = null;
    }

    /// <summary>
    /// 挂在 TimedGaugeHandler.OnAction（或任意玩家动作入口）：
    /// - 释放默想(7497)：重置 3s 计时器并确保挂上 15s 默想状态(1231)，记录起始位置
    /// - 释放其它任何技能/通用技能/道具：立刻中断默想状态(1231)并清零计时器
    /// </summary>
    public static void OnAction(ActionType actionType, uint actionId)
    {
        if (PlayerJob.Current != JobId.Samurai) return;

        var player = Plugin.Game?.Player;
        if (player == null) return;

        if (actionType == ActionType.Action && actionId == MeditateActionId)
        {
            accumulator = 0f;
            startPosition = Plugin.ObjectTable.LocalPlayer?.Position;
            if (!player.HasStatus(MeditateStatusId))
                player.AddStatus(MeditateStatusId, MeditateDurationSec);

            DiagnosticLog.Info("[umadenc meditate] started (status 1231, 15s)");
            return;
        }

        // 被任何其它技能/通用动作/道具打断即停
        if (player.HasStatus(MeditateStatusId))
        {
            player.RemoveStatus(MeditateStatusId);
            Reset();
            DiagnosticLog.Info($"[umadenc meditate] interrupted by action={actionType}:0x{actionId:X}");
        }
    }

    /// <summary>
    /// 开始读条任何其它技能（如居合术/奥义斩浪）时立刻中断默想。
    /// </summary>
    public static void OnCastStart(ActionType actionType, uint actionId)
    {
        if (PlayerJob.Current != JobId.Samurai) return;

        var player = Plugin.Game?.Player;
        if (player == null || !player.HasStatus(MeditateStatusId)) return;

        player.RemoveStatus(MeditateStatusId);
        Reset();
        DiagnosticLog.Info($"[umadenc meditate] interrupted by cast start={actionType}:0x{actionId:X}");
    }

    /// <summary>
    /// 挂在 TimedGaugeHandler.Tick(float delta)：状态 1231 存在时检测移动/跳跃打断，
    /// 未被打断则每 3 秒 +10 剑气 +1 剑压。
    /// </summary>
    public static void Tick(float delta)
    {
        if (delta <= 0f || PlayerJob.Current != JobId.Samurai)
        {
            Reset();
            return;
        }

        var player = Plugin.Game?.Player;
        if (player == null || player.Dead || !player.HasStatus(MeditateStatusId))
        {
            Reset();
            return;
        }

        // 移动输入、跳跃或实际坐标发生位移时立刻打断默想
        var hooks = Natives.PlayerInput;
        bool movedByInput = hooks != null && (hooks.MovementInputActive || hooks.IsJumping);
        bool movedByPos = false;
        if (Plugin.ObjectTable.LocalPlayer is { } lp)
        {
            if (startPosition is { } sp)
                movedByPos = Vector3.DistanceSquared(lp.Position, sp) > MoveInterruptDistSq;
            else
                startPosition = lp.Position;
        }

        if (movedByInput || movedByPos)
        {
            player.RemoveStatus(MeditateStatusId);
            Reset();
            DiagnosticLog.Info($"[umadenc meditate] interrupted by movement (input={movedByInput}, pos={movedByPos})");
            return;
        }

        accumulator += delta;
        if (accumulator < TickIntervalSec)
            return;

        accumulator -= TickIntervalSec;

        using var edit = JobGaugeEdit.Begin();
        var jgm = edit.Gauge;
        if (jgm == null) return;

        byte nextKenki = (byte)Math.Min(100, jgm->Samurai.Kenki + 10);
        byte nextMed = (byte)Math.Min(3, jgm->Samurai.MeditationStacks + 1);
        jgm->Samurai.Kenki = nextKenki;
        jgm->Samurai.MeditationStacks = nextMed;

        DiagnosticLog.Info($"[umadenc meditate] tick +10 kenki -> {nextKenki}, +1 med -> {nextMed}");
    }
}
