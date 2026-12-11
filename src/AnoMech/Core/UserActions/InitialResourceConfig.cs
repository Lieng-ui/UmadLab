using System;
using AnoMech.Core.Game;
using AnoMech.Core.Native.Implementations;
using AnoMech.Core.SimObjects;
using AnoMech.Scenarios;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Gauge;

namespace AnoMech.Core.UserActions;

[Serializable]
public sealed class PhaseInitialResourceConfig
{
    public SamuraiInitialResources Samurai { get; set; } = new();
    public ReaperInitialResources Reaper { get; set; } = new();
}

[Serializable]
public sealed class SamuraiInitialResources
{
    public bool Enabled { get; set; }
    public int Kenki { get; set; }
    public bool SenSetsu { get; set; }
    public bool SenGetsu { get; set; }
    public bool SenKa { get; set; }
    public int Meditation { get; set; }
    public bool HasFugetsu { get; set; }
    public bool HasFuka { get; set; }
    public int MeikyoCharges { get; set; } = 2;
    public float MeikyoFullRemainingSec { get; set; }
    public float IkishotenRemainingSec { get; set; }
    public float SeneiRemainingSec { get; set; }

    public void CopyFrom(SamuraiInitialResources other)
    {
        Enabled = other.Enabled;
        Kenki = other.Kenki;
        SenSetsu = other.SenSetsu;
        SenGetsu = other.SenGetsu;
        SenKa = other.SenKa;
        Meditation = other.Meditation;
        HasFugetsu = other.HasFugetsu;
        HasFuka = other.HasFuka;
        MeikyoCharges = other.MeikyoCharges;
        MeikyoFullRemainingSec = other.MeikyoFullRemainingSec;
        IkishotenRemainingSec = other.IkishotenRemainingSec;
        SeneiRemainingSec = other.SeneiRemainingSec;
    }

    public void Reset()
    {
        Enabled = false;
        Kenki = 0;
        SenSetsu = false;
        SenGetsu = false;
        SenKa = false;
        Meditation = 0;
        HasFugetsu = false;
        HasFuka = false;
        MeikyoCharges = 2;
        MeikyoFullRemainingSec = 0f;
        IkishotenRemainingSec = 0f;
        SeneiRemainingSec = 0f;
    }
}

[Serializable]
public sealed class ReaperInitialResources
{
    public bool Enabled { get; set; }
    public int Soul { get; set; }
    public int Shroud { get; set; }
    public bool HasSoulsow { get; set; }
    public int EnhancedGibbetGallows { get; set; }
    public int SoulSliceCharges { get; set; } = 2;
    public float SoulSliceFullRemainingSec { get; set; }
    public float GluttonyRemainingSec { get; set; }
    public float ArcaneCircleRemainingSec { get; set; }

    public void CopyFrom(ReaperInitialResources other)
    {
        Enabled = other.Enabled;
        Soul = other.Soul;
        Shroud = other.Shroud;
        HasSoulsow = other.HasSoulsow;
        EnhancedGibbetGallows = other.EnhancedGibbetGallows;
        SoulSliceCharges = other.SoulSliceCharges;
        SoulSliceFullRemainingSec = other.SoulSliceFullRemainingSec;
        GluttonyRemainingSec = other.GluttonyRemainingSec;
        ArcaneCircleRemainingSec = other.ArcaneCircleRemainingSec;
    }

    public void Reset()
    {
        Enabled = false;
        Soul = 0;
        Shroud = 0;
        HasSoulsow = false;
        EnhancedGibbetGallows = 0;
        SoulSliceCharges = 2;
        SoulSliceFullRemainingSec = 0f;
        GluttonyRemainingSec = 0f;
        ArcaneCircleRemainingSec = 0f;
    }
}

internal static unsafe class InitialResourceApplier
{
    private const int GcdRecastGroup = 57;

    private const uint SamMeikyo = 7499;
    private const uint SamIkishoten = 16482;
    private const uint SamSenei = 16481;

    private const uint RprSoulSlice = 24380;
    private const uint RprGluttony = 24393;
    private const uint RprArcaneCircle = 24405;

    public static bool IsSupportedJob(JobId job) => job is JobId.Samurai or JobId.Reaper;

    public static string JobDisplayName(JobId job) => job switch
    {
        JobId.Samurai => "武士",
        JobId.Reaper => "钐镰客",
        _ => Plugin.PlayerState.ClassJob.ValueNullable?.Name.ExtractText() is { Length: > 0 } name ? name : "当前职业",
    };

    public static PhaseInitialResourceConfig GetOrCreate(string scenarioKey)
    {
        var map = Plugin.Config.InitialResourcesByScenario ??= new();
        if (!map.TryGetValue(scenarioKey, out var cfg))
        {
            cfg = new PhaseInitialResourceConfig();
            map[scenarioKey] = cfg;
        }
        return cfg;
    }

    public static bool IsEnabledFor(string scenarioKey, JobId job)
    {
        var map = Plugin.Config.InitialResourcesByScenario;
        if (map == null || !map.TryGetValue(scenarioKey, out var cfg))
            return false;
        return job switch
        {
            JobId.Samurai => cfg.Samurai.Enabled,
            JobId.Reaper => cfg.Reaper.Enabled,
            _ => false,
        };
    }

    public static void CopyToAllScenarios(string sourceScenarioKey, JobId job)
    {
        if (!IsSupportedJob(job) || Plugin.Game is not { } game)
            return;

        var src = GetOrCreate(sourceScenarioKey);
        foreach (var scenario in game.Catalog.Scenarios)
        {
            var key = scenario.FullName();
            if (string.Equals(key, sourceScenarioKey, StringComparison.Ordinal))
                continue;
            var dst = GetOrCreate(key);
            if (job == JobId.Samurai)
                dst.Samurai.CopyFrom(src.Samurai);
            else if (job == JobId.Reaper)
                dst.Reaper.CopyFrom(src.Reaper);
        }
        Plugin.Config.Save();
    }

    public static void TryApplyForActiveScenario(SimPlayer player)
    {
        if (Plugin.UmadChain.IsActive || (Plugin.Multiplayer.InSession && Plugin.Multiplayer.Session.ChainMode))
            return;

        var scenario = Plugin.Game?.ActiveScenario;
        if (scenario == null)
            return;

        var map = Plugin.Config.InitialResourcesByScenario;
        if (map == null || !map.TryGetValue(scenario.FullName(), out var cfg))
            return;

        var job = PlayerJob.Current;
        if (!IsSupportedJob(job))
            return;

        switch (job)
        {
            case JobId.Samurai when cfg.Samurai.Enabled:
                ApplySamurai(player, cfg.Samurai);
                break;
            case JobId.Reaper when cfg.Reaper.Enabled:
                ApplyReaper(player, cfg.Reaper);
                break;
        }
    }

    private static void ApplySamurai(SimPlayer player, SamuraiInitialResources sam)
    {
        using (var edit = JobGaugeEdit.Begin())
        {
            if (edit.Gauge != null)
            {
                var g = &edit.Gauge->Samurai;
                g->Kenki = (byte)Math.Clamp(sam.Kenki, 0, 100);
                var sen = SenFlags.None;
                if (sam.SenSetsu) sen |= SenFlags.Setsu;
                if (sam.SenGetsu) sen |= SenFlags.Getsu;
                if (sam.SenKa) sen |= SenFlags.Ka;
                g->SenFlags = sen;
                g->MeditationStacks = (byte)Math.Clamp(sam.Meditation, 0, 3);
            }
        }

        if (sam.HasFugetsu)
        {
            player.RemoveStatus(1298);
            player.AddStatusParam(1298, 0, 40f);
        }
        if (sam.HasFuka)
        {
            player.RemoveStatus(1299);
            player.AddStatusParam(1299, 0, 40f);
        }

        var am = ActionManager.Instance();
        if (am != null)
        {
            ApplyCooldown(am, SamMeikyo, 2, 55f, sam.MeikyoCharges, sam.MeikyoFullRemainingSec);
            ApplySingleCooldown(am, SamIkishoten, 120f, sam.IkishotenRemainingSec);
            ApplySingleCooldown(am, SamSenei, 60f, sam.SeneiRemainingSec);
        }
    }

    private static void ApplyReaper(SimPlayer player, ReaperInitialResources rpr)
    {
        using (var edit = JobGaugeEdit.Begin())
        {
            if (edit.Gauge != null)
            {
                var g = &edit.Gauge->Reaper;
                g->Soul = (byte)Math.Clamp(rpr.Soul, 0, 100);
                g->Shroud = (byte)Math.Clamp(rpr.Shroud, 0, 100);
            }
        }

        if (rpr.HasSoulsow)
        {
            player.RemoveStatus(2594);
            player.AddStatusParam(2594, 0, 0f);
        }

        if (rpr.EnhancedGibbetGallows == 1)
        {
            player.RemoveStatus(2588);
            player.AddStatusParam(2588, 0, 60f);
        }
        else if (rpr.EnhancedGibbetGallows == 2)
        {
            player.RemoveStatus(2589);
            player.AddStatusParam(2589, 0, 60f);
        }

        var am = ActionManager.Instance();
        if (am != null)
        {
            ApplyCooldown(am, RprSoulSlice, 2, 30f, rpr.SoulSliceCharges, rpr.SoulSliceFullRemainingSec);
            ApplySingleCooldown(am, RprGluttony, 60f, rpr.GluttonyRemainingSec);
            ApplySingleCooldown(am, RprArcaneCircle, 120f, rpr.ArcaneCircleRemainingSec);
        }
    }

    private static void ApplySingleCooldown(ActionManager* am, uint actionId, float fallbackSec, float remainingSec)
        => ApplyCooldown(am, actionId, 1, fallbackSec, remainingSec > 0.05f ? 0 : 1, remainingSec);

    private static void ApplyCooldown(ActionManager* am, uint actionId, int maxCharges, float fallbackChargeSec, int charges, float remainingToFullSec)
    {
        charges = Math.Clamp(charges, 0, maxCharges);
        if (charges >= maxCharges)
            return;

        var adjustedSec = ActionManager.GetAdjustedRecastTime(ActionType.Action, actionId) / 1000f;
        var chargeSec = adjustedSec >= fallbackChargeSec * 0.5f ? adjustedSec : fallbackChargeSec;
        var total = chargeSec * maxCharges;

        float remToFull;
        if (maxCharges == 1)
        {
            remToFull = Math.Clamp(remainingToFullSec, 0f, chargeSec);
            if (remToFull <= 0.05f)
                return;
        }
        else
        {
            var minRem = (maxCharges - 1 - charges) * chargeSec + 1f;
            var maxRem = (maxCharges - charges) * chargeSec;
            remToFull = Math.Clamp(remainingToFullSec, minRem, maxRem);
        }

        var group = am->GetRecastGroup((int)ActionType.Action, actionId);
        if (group < 0 || group >= EncounterCheckpoint.RecastGroupCount || group == GcdRecastGroup)
            return;

        var elapsed = Math.Clamp(total - remToFull, 0f, total - 0.01f);
        am->SetCooldown(ActionType.Action, actionId, elapsed, total);

        var detail = am->GetRecastGroupDetail(group);
        if (detail != null)
        {
            detail->IsActive = true;
            detail->Elapsed = elapsed;
            detail->Total = total;
        }
    }
}
