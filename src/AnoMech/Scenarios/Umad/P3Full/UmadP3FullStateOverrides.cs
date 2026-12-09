using System;

namespace AnoMech.Scenarios.Umad.P3Full;

public enum BlackHoleTetherPriority
{
    Random = 0,
    DhtMtFirst = 1,
    DhtStFirst = 2,
    Dtn = 3,
    Tnd = 4,
    Tdh = 5,
    Hdt = 6,
    Htd = 7,
}

public enum P3TankTargetBoss
{
    Exdeath = 0,
    Chaos = 1,
}

public enum P3ThunderSoloTank
{
    Mt = 0,
    St = 1,
}

public enum P3ThunderSwapOrder
{
    MtThenSt = 0,
    StThenMt = 1,
}

public enum P3TankLbUser
{
    Mt = 0,
    St = 1,
}

public sealed class UmadP3FullStateOverrides
{
    public const float DefaultBossFollowStopOffset = 2.0f;
    public const float MinBossFollowStopOffset = 0.0f;
    public const float MaxBossFollowStopOffset = 4.0f;
    public const float DefaultBossFollowChaseOffset = 2.6f;
    public const float MinBossFollowChaseOffset = 0.6f;
    public const float MaxBossFollowChaseOffset = 4.6f;

    public float CountdownSeconds { get; set; } = 5.0f;
    public bool? FireFirst { get; set; }
    public bool? LongitudinalFirst { get; set; }
    public int? FireSpot { get; set; }
    public bool? Clockwise { get; set; }
    public int? StartSpot { get; set; }
    public int? PlayerNumber { get; set; }
    public BlackHoleTetherPriority TetherPriority { get; set; } = BlackHoleTetherPriority.Random;
    public P3TankTargetBoss Decisive1MtBoss { get; set; } = P3TankTargetBoss.Exdeath;
    public P3TankTargetBoss Decisive2MtBoss { get; set; } = P3TankTargetBoss.Chaos;
    public P3ThunderSoloTank Thunder1Solo { get; set; } = P3ThunderSoloTank.Mt;
    public P3ThunderSwapOrder Thunder2Swap { get; set; } = P3ThunderSwapOrder.MtThenSt;
    public P3ThunderSwapOrder Thunder3Swap { get; set; } = P3ThunderSwapOrder.MtThenSt;
    public P3ThunderSoloTank Thunder4Solo { get; set; } = P3ThunderSoloTank.St;
    public P3ThunderSwapOrder Thunder5Swap { get; set; } = P3ThunderSwapOrder.StThenMt;
    public P3TankLbUser TankLbUser { get; set; } = P3TankLbUser.Mt;
    public float ChaosKillDelayAfterBigBangSec { get; set; } = 12.5f;
    public float ExdeathKillDelayAfterChaosSec { get; set; } = 6.0f;
    public float BossFollowStopOffset { get; set; } = DefaultBossFollowStopOffset;
    public float BossFollowChaseOffset { get; set; } = DefaultBossFollowChaseOffset;
    public bool EnableCheatSheet { get; set; } = true;

    public void SetDecisive1MtBoss(P3TankTargetBoss boss)
    {
        if (Decisive1MtBoss == boss) return;
        Decisive1MtBoss = boss;
        SyncThunderSoloFromDecisive();
    }

    public void SetDecisive2MtBoss(P3TankTargetBoss boss)
    {
        if (Decisive2MtBoss == boss) return;
        Decisive2MtBoss = boss;
        SyncThunderSoloFromDecisive();
    }

    private void SyncThunderSoloFromDecisive()
    {
        // 1暴雷优先由1决战拉小艾的T单吃，4暴雷自动互斥为另一名T；2/3暴雷按1决战拉小艾->拉卡奥斯，5暴雷按2决战拉小艾->另一T
        SetThunder1Solo(Decisive1MtBoss == P3TankTargetBoss.Exdeath ? P3ThunderSoloTank.Mt : P3ThunderSoloTank.St);
        var d1Swap = Decisive1MtBoss == P3TankTargetBoss.Exdeath ? P3ThunderSwapOrder.MtThenSt : P3ThunderSwapOrder.StThenMt;
        var d2Swap = Decisive2MtBoss == P3TankTargetBoss.Exdeath ? P3ThunderSwapOrder.MtThenSt : P3ThunderSwapOrder.StThenMt;
        Thunder2Swap = d1Swap;
        Thunder3Swap = d1Swap;
        Thunder5Swap = d2Swap;
    }

    public void SetThunder1Solo(P3ThunderSoloTank tank)
    {
        Thunder1Solo = tank;
        Thunder4Solo = tank == P3ThunderSoloTank.Mt ? P3ThunderSoloTank.St : P3ThunderSoloTank.Mt;
    }

    public void SetThunder4Solo(P3ThunderSoloTank tank)
    {
        Thunder4Solo = tank;
        Thunder1Solo = tank == P3ThunderSoloTank.Mt ? P3ThunderSoloTank.St : P3ThunderSoloTank.Mt;
    }

    public void ResetTankAndThunderDefaults()
    {
        Decisive1MtBoss = P3TankTargetBoss.Exdeath;
        Decisive2MtBoss = P3TankTargetBoss.Chaos;
        Thunder1Solo = P3ThunderSoloTank.Mt;
        Thunder2Swap = P3ThunderSwapOrder.MtThenSt;
        Thunder3Swap = P3ThunderSwapOrder.MtThenSt;
        Thunder4Solo = P3ThunderSoloTank.St;
        Thunder5Swap = P3ThunderSwapOrder.StThenMt;
        TankLbUser = P3TankLbUser.Mt;
    }

    public static float ClampBossFollowStopOffset(float value)
        => Math.Clamp(MathF.Round(value * 10f) / 10f, MinBossFollowStopOffset, MaxBossFollowStopOffset);

    public static float ClampBossFollowChaseOffset(float value)
        => Math.Clamp(MathF.Round(value * 10f) / 10f, MinBossFollowChaseOffset, MaxBossFollowChaseOffset);

    public void SetBossFollowStopOffset(float value)
    {
        BossFollowStopOffset = ClampBossFollowStopOffset(value);
        BossFollowChaseOffset = MathF.Max(BossFollowChaseOffset, BossFollowStopOffset);
    }

    public void SetBossFollowChaseOffset(float value)
    {
        BossFollowChaseOffset = ClampBossFollowChaseOffset(value);
        BossFollowStopOffset = MathF.Min(BossFollowStopOffset, BossFollowChaseOffset);
    }

    public void ResetBossFollowDefaults()
    {
        BossFollowStopOffset = DefaultBossFollowStopOffset;
        BossFollowChaseOffset = DefaultBossFollowChaseOffset;
    }
}
