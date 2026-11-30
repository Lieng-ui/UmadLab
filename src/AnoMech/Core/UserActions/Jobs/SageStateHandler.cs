using System;
using System.Linq;
using AnoMech.Core.Native.Implementations;
using AnoMech.Core.SimObjects;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AnoMech.Core.UserActions.Jobs;

// Sage state & Kardia simulation:
//  - Tracks Kardia (24285): grants self Kardia (2604) and target Kardion (2605), moving Kardion
//    off any previous party member.
//  - Triggers Kardia auto-heal on Kardion target whenever Sage resolves an offensive GCD spell
//    (boosted +70% when Soteria 2610 is active, consuming 1 stack), plus Eudaimonia (3899) party
//    heal while Philosophia is active.
//  - Handles Pepsis (24301) consuming Eukrasian Diagnosis (2607) / Prognosis (2609) shields on
//    party members in range and converting them into direct HP recovery.
//  - Exposes OnEukrasianDiagnosisBroken() so Mitigation.SpendShields grants +1 Addersting (max 3)
//    when a Eukrasian Diagnosis shield breaks.
internal sealed unsafe class SageStateHandler : IUserActionHandler
{
    private const uint KardiaAction = 24285;
    private const uint PepsisAction = 24301;

    private const ushort KardiaStatus = 2604;
    private const ushort KardionStatus = 2605;
    private const ushort EukrasianDiagnosisStatus = 2607;
    private const ushort EukrasianPrognosisStatus = 2609;
    private const ushort SoteriaStatus = 2610;
    private const ushort EudaimoniaStatus = 3899;

    private const float KardiaHealFraction = 0.045f;
    private const float SoteriaMultiplier = 1.7f;
    private const float EudaimoniaHealFraction = 0.04f;
    private const float PepsisHealFraction = 0.10f;
    private const float PepsisRange = 15f;
    private const float EudaimoniaRange = 20f;

    private ulong kardionTargetId;

    public void OnScenarioStart() => kardionTargetId = 0;

    public void OnAction(ActionType actionType, uint actionId, ulong targetId)
    {
        if (actionType != ActionType.Action || PlayerJob.Current != JobId.Sage) return;
        var player = Plugin.Game?.Player;
        if (player == null) return;

        if (actionId == KardiaAction)
        {
            AssignKardia(player, targetId);
            return;
        }

        if (actionId == PepsisAction)
        {
            ResolvePepsis(player);
            return;
        }

        if (IsKardiaTrigger(actionId))
            TriggerKardiaAndEudaimonia(player);
    }

    // Called by Mitigation.SpendShields when a Eukrasian Diagnosis (2607) barrier is broken.
    public static void OnEukrasianDiagnosisBroken()
    {
        if (PlayerJob.Current != JobId.Sage) return;
        using var edit = JobGaugeEdit.Begin();
        if (edit.Gauge == null) return;
        if (edit.Gauge->Sage.Addersting < 3)
            edit.Gauge->Sage.Addersting++;
    }

    private void AssignKardia(SimPlayer player, ulong targetId)
    {
        if (Plugin.Game is not { } game) return;
        var members = game.World.Party.ActiveMembers();

        if (kardionTargetId != 0)
        {
            var prev = members.FirstOrDefault(m => (ulong)m.GameObjectId == kardionTargetId);
            prev?.RemoveStatus(KardionStatus);
        }

        var target = members.FirstOrDefault(m => (ulong)m.GameObjectId == targetId && m.IsAlive()) ?? player;
        kardionTargetId = (ulong)target.GameObjectId;
        player.RemoveStatus(KardiaStatus);
        player.AddStatusParam(KardiaStatus, 0, 0f);
        target.RemoveStatus(KardionStatus);
        target.AddStatusParam(KardionStatus, 0, 0f);
    }

    private void TriggerKardiaAndEudaimonia(SimPlayer player)
    {
        if (Plugin.Game is not { } game) return;
        var members = game.World.Party.ActiveMembers();

        if (kardionTargetId != 0)
        {
            var target = members.FirstOrDefault(m => (ulong)m.GameObjectId == kardionTargetId);
            if (target != null && target.IsAlive())
            {
                var mult = 1f;
                if (player.HasStatus(SoteriaStatus))
                {
                    mult = SoteriaMultiplier;
                    player.AddStatus(SoteriaStatus, 0f, -1);
                }
                HealMember(target, KardiaHealFraction * mult, "Kardia");
            }
        }

        if (player.HasStatus(EudaimoniaStatus))
        {
            foreach (var member in members)
            {
                if (member.IsAlive() && InRange(player, member, EudaimoniaRange))
                    HealMember(member, EudaimoniaHealFraction, "Eudaimonia");
            }
        }
    }

    private static void ResolvePepsis(SimPlayer player)
    {
        if (Plugin.Game is not { } game) return;
        foreach (var member in game.World.Party.ActiveMembers())
        {
            if (!member.IsAlive() || !InRange(player, member, PepsisRange)) continue;
            var hadShield = member.HasStatus(EukrasianDiagnosisStatus) || member.HasStatus(EukrasianPrognosisStatus);
            if (!hadShield) continue;
            member.RemoveStatus(EukrasianDiagnosisStatus);
            member.RemoveStatus(EukrasianPrognosisStatus);
            HealMember(member, PepsisHealFraction, "Pepsis");
        }
    }

    private static bool IsKardiaTrigger(uint actionId) => actionId is
        24283 or 24306 or 24312 or          // Dosis / II / III
        24293 or 24308 or 24314 or          // Eukrasian Dosis / II / III
        24289 or 24307 or 24313 or          // Phlegma / II / III
        24297 or 24315 or 37032 or          // Dyskrasia / II / Eukrasian Dyskrasia
        24304 or 24316 or                   // Toxikon / II
        24318;                              // Pneuma

    private static void HealMember(SimCharacter target, float maxHpFraction, string sourceName)
    {
        var proxy = target.Proxy;
        if (proxy == null || !proxy.Exists || proxy.MaxHealth == 0 || proxy.Health >= proxy.MaxHealth) return;
        var amount = Math.Max(1u, (uint)MathF.Round(proxy.MaxHealth * maxHpFraction));
        var nextHp = (uint)Math.Min((ulong)proxy.MaxHealth, (ulong)proxy.Health + amount);
        if (nextHp == proxy.Health) return;
        proxy.SetVitals(nextHp, proxy.MaxHealth);
        DiagnosticLog.Info($"[SageKardia] {sourceName} healed {target.DiagnosticName} +{nextHp - proxy.Health} ({nextHp}/{proxy.MaxHealth}).");
    }

    private static bool InRange(SimCharacter a, SimCharacter b, float range)
    {
        var dx = a.Position.X - b.Position.X;
        var dz = a.Position.Z - b.Position.Z;
        var reach = range + b.HitboxRadius;
        return dx * dx + dz * dz <= reach * reach;
    }
}
