using System.Collections.Generic;
using System.Numerics;
using AnoMech.Core.Game;
using AnoMech.Core.Game.Motion;
using AnoMech.Core.Game.Party;
using AnoMech.Core.Native.Interfaces;

namespace AnoMech.Core.SimObjects;

// A party slot occupied by a real remote player. Same doppel spawn path as SimPartyNpc, but its
// position is the owner's reported pose and orders don't move it (RemoteMotion), so code that
// addresses every slot uniformly skips it the way it skips SimPlayer.
//
// Not a SimPartyNpc subclass: that class is sealed and the two share only a dozen lines.
public sealed class SimNetworkPuppet : SimNpc, ISimPartyMember
{
    private readonly RemoteMotion motion;
    private readonly PlayerAppearance? appearance;
    private bool appearanceFlagsApplied;

    public PartyRole Role { get; set; }
    public byte ClassJob { get; }
    public string DisplayName { get; }

    // The seat's own client plays it with a bot: its player's debug bot, or the host's bot as a
    // peer sees it. Multiplayer keeps it current.
    public bool BotDriven { get; internal set; }

    internal SimNetworkPuppet(IBattleCharaProxy proxy, Coordinates coordinates, PartyRole role, byte classJob, string name, PlayerAppearance? appearance = null)
        : base(proxy, coordinates, self => new RemoteMotion(() => self.Proxy, coordinates))
    {
        motion = (RemoteMotion)Motion;
        this.appearance = appearance;
        Role = role;
        ClassJob = classJob;
        DisplayName = name;
    }

    public override void Tick(float deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (!appearanceFlagsApplied && appearance is { NeedsPostSpawnFlags: true } app && Proxy is { Exists: true, HasDrawObject: true } proxy)
        {
            var (hideHat, hideWeapon, visor, hideVieraEars) = app.GetFlags();
            proxy.ApplyAppearanceFlags(hideWeapon, !hideHat && visor, hideVieraEars);
            appearanceFlagsApplied = true;
        }
    }

    public void ApplyNetworkPose(Vector3 position, float rotation, Vector3 velocity, bool jumping, bool acting = false)
    {
        PoseActing = acting;
        motion.ApplyPose(position, rotation, velocity, jumping);
    }

    public Vector3 PoseVelocity => motion.PoseVelocity;
    public bool PoseJumping => motion.PoseJumping;
    public bool PoseActing { get; private set; }

    // A forced move here only moves the host's copy through the owner's poses; MultiplayerManager
    // drains these to tell the owning peer to apply them to their real character.
    internal IReadOnlyList<ForcedMove> DrainForcedMoves() => motion.DrainForced();

    protected override void OnPacketSpawned(IBattleCharaProxy chara) => ActorControl.ZoneIn();

    public void OnKilled(bool byEnvironment)
    {
        PoseActing = false;
        GoDown(byEnvironment);
    }

    internal override void ClearRunState()
    {
        PoseActing = false;
        base.ClearRunState();
    }
}
