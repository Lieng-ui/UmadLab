using System;
using System.Collections.Generic;
using System.Linq;
using AnoMech.Core.Game.Party;

namespace AnoMech.Multiplayer;

// Lobby roster, mirrored on every client from the host's LobbyStateMessage; the host's copy
// is the authoritative one.
public sealed class MultiplayerSession
{
    public Guid HostId { get; set; }
    public Dictionary<PartyRole, Guid> ClaimedBy { get; private set; } = new();
    public Dictionary<Guid, string> Names { get; private set; } = new();
    public Dictionary<Guid, PeerBuildInfo> Builds { get; private set; } = new();
    // Each player's real job; their puppet carries it instead of the seat preset's.
    public Dictionary<Guid, byte> Jobs { get; private set; } = new();
    public Dictionary<Guid, string> Appearances { get; private set; } = new();
    // The players whose own debug bot plays their seat.
    public HashSet<Guid> DebugBots { get; private set; } = new();
    public bool Started { get; set; }

    // Indices into Game.Catalog.Scenarios and that scenario's AiStrats/WaymarkPresets; -1 = the host
    // hasn't picked a scenario yet.
    public int ScenarioIndex { get; set; } = -1;
    public int SelectedAi { get; set; }
    public int SelectedWaymark { get; set; }

    // Display lines from ScenarioSettingsSummary.
    public List<string> ScenarioSettings { get; set; } = new();
    private const int MaxScenarioSettingLines = 64;

    // The same overrides as JSON, for a peer to apply (see ScenarioSettingsSync). Length-capped
    // rather than Cleaned: stripping characters would only produce unparsable JSON.
    public string? ScenarioSettingsJson { get; set; }
    private const int MaxScenarioSettingsJson = 4096;

    public ReadyCheckState? ReadyCheck { get; set; }
    public bool ChainMode { get; set; }
    public int ChainStartPhase { get; set; }
    public int ChainCurrentStage { get; set; } = -1;
    public bool ChainRestoreCheckpoint { get; set; }

    // Sanitised once here. Indices stay as sent and are validated where used
    // (TryResolveScenario): clamping would silently run the wrong scenario.
    public void ApplyLobbyState(LobbyStateMessage msg)
    {
        HostId = msg.HostId;
        ClaimedBy = new Dictionary<PartyRole, Guid>(msg.ClaimedBy.Where(kv => Enum.IsDefined(kv.Key)));
        Names = msg.Names.Take(NetGuard.MaxSessionPeers).ToDictionary(kv => kv.Key, kv => NetGuard.Clean(kv.Value));
        Builds = msg.Builds.Take(NetGuard.MaxSessionPeers).ToDictionary(kv => kv.Key,
            kv => new PeerBuildInfo(NetGuard.Clean(kv.Value.Version), NetGuard.Clean(kv.Value.Checksum)));
        Jobs = msg.Jobs.Take(NetGuard.MaxSessionPeers).ToDictionary(kv => kv.Key, kv => NetGuard.ClassJob(kv.Value));
        Appearances = msg.Appearances == null
            ? new Dictionary<Guid, string>()
            : msg.Appearances.Take(NetGuard.MaxSessionPeers)
                .Where(kv => PlayerAppearance.TryParse(kv.Value, out _))
                .ToDictionary(kv => kv.Key, kv => kv.Value);
        DebugBots = NetGuard.Cap(msg.DebugBots, NetGuard.MaxSessionPeers).ToHashSet();
        Started = msg.Started;
        ScenarioIndex = msg.ScenarioIndex;
        SelectedAi = msg.SelectedAi;
        SelectedWaymark = msg.SelectedWaymark;
        ScenarioSettings = NetGuard.Cap(msg.ScenarioSettings, MaxScenarioSettingLines).Select(NetGuard.Clean).ToList();
        ScenarioSettingsJson = msg.ScenarioSettingsJson is { Length: > 0 and <= MaxScenarioSettingsJson } json ? json : null;
        ReadyCheck = msg.ReadyCheck is { } rc
            ? new ReadyCheckState(
                rc.Sequence,
                rc.Active,
                NetGuard.Cap(rc.ReadyPeers, NetGuard.MaxSessionPeers).ToList(),
                rc.CountdownRemainingSec is { } rem ? NetGuard.Clamp(rem, 0f, 30f) : null,
                NetGuard.Cap(rc.PendingSwaps, 16)
                    .Where(s => Enum.IsDefined(s.ToRole) && (s.FromRole == null || Enum.IsDefined(s.FromRole.Value)))
                    .ToList())
            : null;
        ChainMode = msg.ChainMode;
        ChainStartPhase = Math.Clamp(msg.ChainStartPhase, 0, 4);
        ChainCurrentStage = Math.Clamp(msg.ChainCurrentStage, -1, 4);
        ChainRestoreCheckpoint = msg.ChainRestoreCheckpoint;
    }

    public LobbyStateMessage ToMessage() => new(
        HostId, new Dictionary<PartyRole, Guid>(ClaimedBy), new Dictionary<Guid, string>(Names),
        new Dictionary<Guid, PeerBuildInfo>(Builds), new Dictionary<Guid, byte>(Jobs), Started, ScenarioIndex, SelectedAi, SelectedWaymark,
        new List<string>(ScenarioSettings), ScenarioSettingsJson, DebugBots: DebugBots.ToList(),
        ReadyCheck: ReadyCheck is { } rc
            ? new ReadyCheckState(rc.Sequence, rc.Active, new List<Guid>(rc.ReadyPeers), rc.CountdownRemainingSec, rc.PendingSwaps?.ToList())
            : null,
        ChainMode: ChainMode,
        ChainStartPhase: ChainStartPhase,
        ChainCurrentStage: ChainCurrentStage,
        ChainRestoreCheckpoint: ChainRestoreCheckpoint,
        Appearances: new Dictionary<Guid, string>(Appearances));

    public PartyRole? RoleOf(Guid peerId) =>
        ClaimedBy.Where(kv => kv.Value == peerId).Select(kv => (PartyRole?)kv.Key).FirstOrDefault();

    // 0 = unknown, leaving the seat preset's job.
    public byte JobOf(Guid peerId) => Jobs.GetValueOrDefault(peerId);

    public PlayerAppearance? AppearanceOf(Guid peerId) =>
        Appearances.TryGetValue(peerId, out var raw) && PlayerAppearance.TryParse(raw, out var parsed) ? parsed : null;

    public string NameOf(Guid peerId) => Names.GetValueOrDefault(peerId, "Player") is { Length: > 0 } name ? name : "Player";
}
