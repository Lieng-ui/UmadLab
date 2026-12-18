using AnoMech.Core.Native.Implementations;
using AnoMech.Core.Native.Interfaces;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace AnoMech.Core.UserActions;

// The server's ActionEffect for the player's own actions, which the sim firewall eats: replayed so
// the client plays the action landing (the hit on its target) and, for a linear combo step, carries
// the Type-0x1B marker that advances the client's own combo. Combo routes (Gnashing Fang etc.) use
// a separate system. Dedup of queued/re-entrant executions is UserActions' job, so OnAction only
// sees actual, once-per-execution calls.
internal sealed unsafe class ActionEffectHandler : IUserActionHandler
{
    public void OnAction(ActionType actionType, uint actionId, ulong targetId)
    {
        if (actionType != ActionType.Action) return;
        var role = PlayerCombo.RoleOf(actionId);

        var player = BattleCharaProxy.LocalPlayer;
        if (!player.Exists) return;
        var am = ActionManager.Instance();
        if (am == null) return;
        // SourceSequence makes the client treat it as that action resolving.
        // UseActionLocationDetour sets LastActionLocation only for ground-targeted actions (e.g. Sacred Soil 188,
        // whose Lumina CastType is Circle rather than GroundCircle).
        var groundPos = Natives.PlayerInput.LastActionLocation;
        var isGround = groundPos.HasValue;
        var target = isGround ? player.GameObjectId : DeliveryTarget(player, targetId);
        var animTarget = isGround ? new GameObjectId { ObjectId = 0xE0000000, Type = 0 } : target;
        var pos = isGround ? groundPos!.Value : player.Position;

        // Deliver the ActionMarker on the local player itself: it carries AtSourceFlag (0x80) and
        // targets the caster anyway, so combo advancement never depends on an enemy target staying
        // valid/targetable at resolution time.
        ActionEffectTarget effectTarget;
        if (role != ComboRole.None)
            effectTarget = new ActionEffectTarget(player.GameObjectId, [ActionEffectEntry.ActionMarker(PlayerCombo.ComboId(actionId), role == ComboRole.Continuation)]);
        else
            effectTarget = new ActionEffectTarget(target);

        player.ReceiveActionEffect(new ActionEffectData(
            actionId, ActionType.Action, 0f, (ushort)actionId, 0, 0, player.Rotation, pos,
            AnimationTarget: animTarget,
            Targets: [effectTarget],
            SourceSequence: UserActions.ActiveSourceSequence ?? am->LastUsedActionSequence));
    }

    // The action's target (falling back to the current UI target, then the player itself when
    // neither is a registered BattleChara the client could deliver to).
    private static GameObjectId DeliveryTarget(BattleCharaProxy player, ulong targetId)
    {
        var cm = CharacterManager.Instance();
        if (cm == null) return player.GameObjectId;
        if (targetId != 0 && targetId != 0xE0000000)
        {
            var actionTarget = cm->LookupBattleCharaByEntityId((uint)targetId);
            if (actionTarget != null) return ((GameObject*)actionTarget)->GetGameObjectId();
        }
        var tgt = (GameObject*)(Plugin.TargetManager.Target?.Address ?? 0);
        if (tgt == null || cm->LookupBattleCharaByEntityId(tgt->EntityId) == null) return player.GameObjectId;
        return tgt->GetGameObjectId();
    }
}
