using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using AnoMech.Core.Map;
using AnoMech.Core;
using AnoMech.Core.Game.Ai;
using AnoMech.Core.Game.Party;
using AnoMech.Core.UserActions;
using SessionStatus = AnoMech.Core.Game.SessionStatus;
using PracticeLoop = AnoMech.Core.Game.PracticeLoop;
using AnoMech.Core.SimObjects;
using AnoMech.Scenarios;
using AnoMech.Scenarios.Umad;
using AnoMech.Scenarios.Umad.FullEncounter;
using static AnoMech.Core.Game.Game;
using AnoMech.Core.Native.Implementations;

namespace AnoMech.Windows;

public unsafe class MainWindow : Window, IDisposable
{
    private const float ScenarioButtonExtraPadding = 6f;
    private const float SetupDropdownWidth = 180f;
    private const string ChainerSelectionKey = "__UMAD_CHAINER__";
    private const string MultiplayerSelectionKey = "__UMAD_MULTIPLAYER__";

    internal static readonly Vector4 StartColor = new(0.18f, 0.40f, 0.24f, 0.92f);
    internal static readonly Vector4 StopColor = new(0.45f, 0.14f, 0.16f, 0.92f);
    private static readonly Vector4 StopRunColor = new(0.30f, 0.30f, 0.33f, 0.92f);
    private static readonly Vector4 RunningColor = new(0.35f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 MistakeColor = new(1f, 0.65f, 0.25f, 1f);
    private static readonly Vector4 FailedColor = new(1f, 0.38f, 0.35f, 1f);
    // Fixed rather than theme-derived: Dalamud's default ButtonActive is red, which reads as
    // "stop"/error next to the semantic Start/Stop buttons.
    private static readonly Vector4 SelectionColor = new(0.30f, 0.55f, 0.85f, 1f);
    private static readonly Vector4 SelectionHoveredColor = new(0.28f, 0.50f, 0.78f, 0.92f);
    private static readonly Vector4 SelectionActiveColor = new(0.22f, 0.42f, 0.68f, 1f);
    private static readonly Vector4 HoverColor = new(0.24f, 0.39f, 0.60f, 0.88f);

    private readonly Plugin plugin;
    private readonly TitleBarButton autoCollapseButton;
    private IZone? _openZone;
    internal ScenarioPanelWindow ScenarioPanel { get; }
    internal ReadyCheckWindow ReadyCheck { get; }
    internal InitialResourceWindow InitialResource { get; }
    private readonly MultiplayerUi multiplayerUi;
    internal Vector2 ScenarioPanelAnchor { get; private set; }
    internal Vector2 RightPanelAnchor { get; private set; }
    internal float ScenarioPanelHeight { get; private set; }
    internal bool IsActuallyCollapsed { get; private set; }
    private float _windowChromeHeight;
    internal IScenario? SelectedScenario => _selectedScenario;
    internal bool IsChainerSelected => _chainerSelected;
    private IScenario? _selectedScenario;

    internal ScenarioSelection? Selection => _selectedScenario is { } scenario
        ? new ScenarioSelection(scenario, HasStartableStrat() ? _selectedStrat : null, _selectedWaymark, SelectedSeed, InSession ? null : _roleOverride)
        : null;

    private PartyRole? _roleOverride;
    private bool _soloMode;
    private bool _chainerSelected;
    private bool _multiplayerSelected;

    // Index into the selected scenario's AiStrats; remembered per scenario in
    // Plugin.Config.SelectedStratByScenario and restored on switch/reload. -1 when a
    // grouped scenario's selected region has no strats (Start is then gated off).
    private int _selectedStrat;

    // Index into the selected zone's WaymarkPresets. Remembered per zone so switching between
    // scenarios in the same encounter keeps the chosen layout.
    private int _selectedWaymark;
    private readonly Dictionary<IZone, int> _waymarkMemory = new();

    // Seed for the next Start: empty rolls a fresh one each time, a number replays it every time.
#if DEBUG
    private int? SelectedSeed => int.TryParse(_seedText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed) ? seed : null;
    private string _seedText = "";
#else
    private int? SelectedSeed => null;
#endif

    // The region/group label currently selected in the strat picker, for scenarios that
    // declare StratGroups. Null until a grouped scenario is drawn (then it snaps to the
    // first group); stays null for ungrouped scenarios. Filters AiStrats under the buttons.
    private string? _selectedStratGroup;

    // The last region picked per grouped scenario, restored on a switch back to it.
    private readonly Dictionary<IScenario, string> _stratGroupMemory = new();

    // Index 0 = Auto (null override); indices 1..8 map to (PartyRole)(idx - 1).
    // Labels are the canonical raid role abbreviations: MT/OT tanks, H1/H2 healers
    // (H1 = regen), M1/M2 melee DPS, R1/R2 ranged DPS (R1 = phys).
    private static readonly string[] RoleLabels =
        ["自动", "MT", "ST", "H1", "H2", "D1", "D2", "D3", "D4"];

#if DEBUG
    private readonly DebugMenu debugMenu;
#endif

    // <Version> from AnoMech.csproj flows into the assembly version; surface it in the
    // title bar. Use a ### id so the window identity stays "MainWindow" across versions.
    private static readonly string TitleText = TitleWithVersion();

    private static string TitleWithVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        var version = v is null ? "" : $" v{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
        return $"UmadLab{version}";
    }

    // The title bar still shows while the window is collapsed for the run.
    private static string Title(bool failed) => $"{TitleText}{(failed ? " — 失败" : "")}###MainWindow";

    public MainWindow(Plugin plugin)
        : base(Title(failed: false))
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(280f, 80f),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
        };
        Flags |= ImGuiWindowFlags.AlwaysAutoResize;

        this.plugin = plugin;
        ScenarioPanel = new ScenarioPanelWindow(this);
        ReadyCheck = new ReadyCheckWindow(Plugin.Multiplayer);
        InitialResource = new InitialResourceWindow(() => _selectedScenario);
        multiplayerUi = new MultiplayerUi(plugin);
        Plugin.Multiplayer.CurrentScenarioLabelProvider = () => _chainerSelected
            ? $"串联器（{UmadEncounterChain.Stages[Math.Clamp(Plugin.UmadChain.StartPhaseIndex, 0, UmadEncounterChain.Stages.Length - 1)].Label}）"
            : _selectedScenario is { } s ? FormatScenarioLabel(s) : "";
        IsOpen = false;
        RestoreSelectedScenario();
        _roleOverride = Plugin.Config.LastSelectedRole is { } savedRole && Enum.IsDefined(savedRole)
            ? savedRole
            : null;
        if (_roleOverride is { } restoredRole)
            Plugin.UmadChain.SelectedRole = restoredRole;

        autoCollapseButton = new TitleBarButton
        {
            Icon = FontAwesomeIcon.CompressAlt,
            IconOffset = new Vector2(1f, 1f),
            Priority = 2,
            Click = _ =>
            {
                Plugin.Config.AutoCollapseWhileRunning = !Plugin.Config.AutoCollapseWhileRunning;
                Plugin.Config.Save();
            },
            ShowTooltip = () => ImGui.SetTooltip(
                $"运行中自动折叠: {(Plugin.Config.AutoCollapseWhileRunning ? "开" : "关")}"),
        };
        TitleBarButtons.Add(autoCollapseButton);

        // Small gear opens the settings window (same toggle as /anomech config).
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.Cog,
            IconOffset = new Vector2(2f, 1f) * uiScale,
            Priority = 0,
            Click = _ => plugin.ToggleConfigUi(),
            ShowTooltip = () => ImGui.SetTooltip("插件设置"),
        });
#if DEBUG
        debugMenu = new DebugMenu(plugin);
#endif
    }

    public void Dispose()
    {
#if DEBUG
        debugMenu.Dispose();
#endif
    }

    private bool _wasInInstance;
    private bool _wasScenarioActive;
    private SessionStatus _lastStatus;
    private bool _clearCollapsedRequest;

    // In a session the run counts from the start handshake, before Game has one.
    private bool RunActive => Plugin.Multiplayer.SessionCode != null
        ? (Plugin.Multiplayer.IsRunning || Plugin.Multiplayer.IsChainWaitingTransition)
        : (Plugin.Game.Status >= SessionStatus.Running || Plugin.UmadChain.IsWaitingTransition);

    private bool InSession => Plugin.Multiplayer.InSession;
    private bool IsGuest => Plugin.Multiplayer.SessionCode != null && !Plugin.Multiplayer.IsHost;

    private bool _wasInSession;

    internal void OpenMultiplayer()
    {
        SelectMultiplayer();
        IsOpen = true;
        BringToFront();
    }

    // A session that ended on someone else's terms switches back to the multiplayer tab so its
    // reason is shown.
    private void TrackSessionEnd()
    {
        var inSession = InSession;
        if (!inSession && _wasInSession && Plugin.Multiplayer.SessionEndReason != null)
            SelectMultiplayer(persist: false);
        _wasInSession = inSession;
    }

    // A guest runs whatever the host picked, so its window follows that scenario.
    private void FollowHostScenario()
    {
        if (!IsGuest) return;
        if (Plugin.Multiplayer.Session.ChainMode)
        {
            if (Plugin.Multiplayer.TryResolveScenario() is { } chainScenario && _selectedScenario != chainScenario)
                ApplyScenarioSelection(chainScenario, persist: false);
            if (!_multiplayerSelected && !_chainerSelected)
                SelectChainer(persist: false);
            return;
        }
        if (Plugin.Multiplayer.TryResolveScenario() is not { } hostScenario) return;
        if (_multiplayerSelected)
        {
            if (_selectedScenario != hostScenario)
                ApplyScenarioSelection(hostScenario, persist: false);
            return;
        }
        if (_chainerSelected || _selectedScenario != hostScenario)
            SelectScenario(hostScenario, persist: false);
    }

    // The window is collapsible while a scenario runs, and expands again when the run ends.
    // Outside a run, fake-zone sessions keep it expanded so the next action is visible.
    public override void PreOpenCheck()
    {
        TrackSessionEnd();
        FollowHostScenario();
        if (_clearCollapsedRequest)
        {
            Collapsed = null;
            CollapsedCondition = ImGuiCond.None;
            _clearCollapsedRequest = false;
        }

        var scenarioActive = RunActive;
        var status = Plugin.Game.Status;
        WindowName = Title(Plugin.Game.LastRun is { } lastRun && IsFailed(lastRun.Status));
        if (scenarioActive && !_wasScenarioActive)
        {
            if (Plugin.Config.AutoCollapseWhileRunning)
                RequestCollapsed(true);
        }
        // Not on a failure the run plays on from: expanding mid-fight gets in the way.
        if (status >= SessionStatus.Frozen && status != _lastStatus)
        {
            RequestCollapsed(false);
        }
        else if (!scenarioActive && _wasScenarioActive)
        {
            RequestCollapsed(false);
        }

        var inInstance = Plugin.Game.World.Map.IsInInstance;
        if (inInstance)
        {
            IsOpen = true;
            ShowCloseButton = false;
            RespectCloseHotkey = false;
            if (scenarioActive)
                Flags &= ~ImGuiWindowFlags.NoCollapse;
            else
                Flags |= ImGuiWindowFlags.NoCollapse;
            if (!_wasInInstance)
            {
                ScenarioPanel.Close();
                if (!scenarioActive)
                    RequestCollapsed(false);
            }
        }
        else
        {
            ShowCloseButton = true;
            RespectCloseHotkey = true;
            Flags &= ~ImGuiWindowFlags.NoCollapse;
            if (_wasInInstance)
                CollapsedCondition = ImGuiCond.FirstUseEver;
        }

        _wasScenarioActive = scenarioActive;
        _lastStatus = status;
        _wasInInstance = inInstance;
    }

    private void RequestCollapsed(bool collapsed)
    {
        Collapsed = collapsed;
        CollapsedCondition = ImGuiCond.Always;
        _clearCollapsedRequest = true;
    }

    public override void PreDraw()
    {
        autoCollapseButton.IconColor = Plugin.Config.AutoCollapseWhileRunning
            ? StyleColor(ImGuiCol.Text)
            : StyleColor(ImGuiCol.TextDisabled);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowTitleAlign, new Vector2(0f, 0.5f));

        var uiScale = ImGuiHelpers.GlobalScale;
        var style = ImGui.GetStyle();
        var hashIdx = WindowName.IndexOf("###", StringComparison.Ordinal);
        var visibleTitle = hashIdx >= 0 ? WindowName[..hashIdx] : WindowName;
        var titleWidth = ImGui.CalcTextSize(visibleTitle).X;
        var buttonCount = 3 + TitleBarButtons.Count;
        var buttonsWidth = buttonCount * (ImGui.GetFrameHeight() + style.ItemInnerSpacing.X);
        var titleBarMinWidthPx = titleWidth + buttonsWidth + style.FramePadding.X * 2f + 20f * uiScale;
        var minimumWidth = MathF.Max(260f, titleBarMinWidthPx / uiScale);

        var minimumHeight = 80f;
        if (ScenarioPanel.RequestedOpen && ScenarioPanel.NaturalHeight > 0f)
            minimumHeight = Math.Max(minimumHeight, (_windowChromeHeight + ScenarioPanel.NaturalHeight) / uiScale);
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(minimumWidth, minimumHeight),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
        };
    }

    public override void PostDraw()
    {
        var window = ImGuiP.FindWindowByName(WindowName);
        IsActuallyCollapsed = !window.IsNull && window.Collapsed;
        ImGui.PopStyleVar();
    }

    public override void Draw()
    {
        var windowPos = ImGui.GetWindowPos();
        var contentTop = windowPos.Y + ImGui.GetFrameHeight();
        ScenarioPanelAnchor = new Vector2(windowPos.X, contentTop);
        _windowChromeHeight = contentTop - windowPos.Y;
        ScenarioPanelHeight = windowPos.Y + ImGui.GetWindowSize().Y - contentTop;
        RightPanelAnchor = new Vector2(windowPos.X + ImGui.GetWindowSize().X, contentTop);
        DrawMainContent();
    }

    // Size the left panel to the widest scenario label so names never clip as scenarios are added.
    internal float ScenarioPanelWindowWidth()
    {
        var style = ImGui.GetStyle();
        var widest = 0f;
        foreach (var zone in Plugin.Game.Catalog.Zones)
        {
            widest = Math.Max(widest, ImGui.CalcTextSize(zone.Name).X + style.IndentSpacing);
            foreach (var phase in Plugin.Game.Catalog.PhasesOf(zone))
                foreach (var scenario in Plugin.Game.Catalog.ScenariosOf(phase))
                    widest = Math.Max(widest, ImGui.CalcTextSize(FormatScenarioLabel(scenario)).X + style.IndentSpacing);
        }
        widest = Math.Max(widest, ImGui.CalcTextSize("串联器").X + style.IndentSpacing);
        widest = Math.Max(widest, ImGui.CalcTextSize("联机 (房间中)").X + style.IndentSpacing);
        var measured = widest
            + style.FramePadding.X * 2
            + style.CellPadding.X * 2
            + style.ScrollbarSize
            + ScenarioButtonExtraPadding * 2 * ImGuiHelpers.GlobalScale;
        var contentWidth = Math.Max(180f * ImGuiHelpers.GlobalScale, measured);
        return contentWidth + style.WindowPadding.X * 2;
    }

    internal void DrawScenariosPanel()
    {
        // Switching scenarios inside a loaded zone skips the zone reload, so another zone's
        // scenario would run on the wrong territory.
        var lockedZone = Plugin.Game.World.Map.IsInInstance ? (_selectedScenario?.Phase.Zone ?? UmadZone.Instance) : null;
        ImGui.TextUnformatted(lockedZone?.Name ?? "场景列表");
        ImGui.Separator();

        if (lockedZone != null)
        {
            var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            DrawZoneScenarios(lockedZone, right);
            return;
        }
        foreach (var zone in Plugin.Game.Catalog.Zones)
        {
            var shouldOpen = _openZone == zone;
            ImGui.SetNextItemOpen(shouldOpen, ImGuiCond.Always);
            var containsSelection = (_chainerSelected || _multiplayerSelected)
                ? zone == UmadZone.Instance
                : ZoneContains(zone, _selectedScenario);
            var headerColor = BlendColor(
                StyleColor(ImGuiCol.WindowBg),
                StyleColor(ImGuiCol.Header),
                0.72f);
            ImGui.PushStyleColor(ImGuiCol.Header,
                containsSelection ? BlendColor(headerColor, SelectionColor, 0.58f) : headerColor);
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, containsSelection ? SelectionHoveredColor : HoverColor);
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, SelectionActiveColor);
            var open = ImGui.CollapsingHeader($"{zone.Name}###scenario-zone-{zone.GetType().FullName}");
            ImGui.PopStyleColor(3);
            if (containsSelection) DrawSelectionAccent();
            var sectionRight = ImGui.GetItemRectMax().X;
            if (open != shouldOpen) _openZone = open ? zone : null;
            if (!open) continue;
            ImGui.Indent();
            DrawZoneScenarios(zone, sectionRight);
            ImGui.Unindent();
        }
    }

    private void DrawZoneScenarios(IZone zone, float sectionRight)
    {
        var inSession = InSession;
        var guest = IsGuest;
        var buttonPadding = ImGui.GetStyle().FramePadding;
        buttonPadding.X += ScenarioButtonExtraPadding * ImGuiHelpers.GlobalScale;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, buttonPadding);
        ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, new Vector2(0f, 0.5f));
        foreach (var phase in Plugin.Game.Catalog.PhasesOf(zone))
            foreach (var scenario in Plugin.Game.Catalog.ScenariosOf(phase))
            {
                var selected = !_chainerSelected && !_multiplayerSelected && _selectedScenario == scenario;
                var mpUnsupported = inSession && !scenario.SupportsMultiplayer;
                var disabled = mpUnsupported || (guest && _selectedScenario != scenario);
                if (selected) PushSelectedScenarioStyle();
                else PushScenarioHoverStyle();
                // Zone-qualified: two zones can hold same-named scenarios (UMAD and UCOB
                // both have a P5 "Exaflares"), and a shared ImGui id makes the second
                // button unclickable.
                ImGui.PushID(scenario.FullName());
                var buttonWidth = sectionRight - ImGui.GetCursorScreenPos().X;
                ImGui.BeginDisabled(disabled);
                var clicked = ImGui.Button(FormatScenarioLabel(scenario), new Vector2(buttonWidth, 0));
                ImGui.EndDisabled();
                if (disabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(guest && _selectedScenario != scenario ? "联机模式下由房主选择场景。" : "该场景暂不支持联机。");
                if (selected)
                {
                    DrawSelectionAccent();
                    ImGui.PopStyleColor(3);
                }
                else
                {
                    ImGui.PopStyleColor(2);
                }
                ImGui.PopID();
                if (clicked) SelectScenario(scenario);
            }

        if (zone == UmadZone.Instance)
        {
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            var chainSelected = _chainerSelected;
            var chainDisabled = IsGuest && !Plugin.Multiplayer.Session.ChainMode;
            if (chainSelected) PushSelectedScenarioStyle();
            else PushScenarioHoverStyle();
            ImGui.PushID(ChainerSelectionKey);
            var buttonWidth = sectionRight - ImGui.GetCursorScreenPos().X;
            ImGui.BeginDisabled(chainDisabled);
            var chainClicked = ImGui.Button("串联器", new Vector2(buttonWidth, 0));
            ImGui.EndDisabled();
            if (chainDisabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("联机模式下由房主选择场景。");
            if (chainSelected)
            {
                DrawSelectionAccent();
                ImGui.PopStyleColor(3);
            }
            else
            {
                ImGui.PopStyleColor(2);
            }
            ImGui.PopID();
            if (chainClicked) SelectChainer();

            ImGui.Spacing();

            var mpSelected = _multiplayerSelected;
            var mpDisabled = Plugin.Game.World.Map.IsInInstance && !inSession;
            if (mpSelected) PushSelectedScenarioStyle();
            else PushScenarioHoverStyle();
            ImGui.PushID(MultiplayerSelectionKey);
            var mpButtonWidth = sectionRight - ImGui.GetCursorScreenPos().X;
            ImGui.BeginDisabled(mpDisabled);
            var mpClicked = ImGui.Button(inSession ? "联机 (房间中)###umad_mp_tab" : "联机###umad_mp_tab", new Vector2(mpButtonWidth, 0));
            ImGui.EndDisabled();
            if (mpDisabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("请先离开当前模拟副本再使用联机。");
            if (mpSelected)
            {
                DrawSelectionAccent();
                ImGui.PopStyleColor(3);
            }
            else
            {
                ImGui.PopStyleColor(2);
            }
            ImGui.PopID();
            if (mpClicked) SelectMultiplayer();
        }
        ImGui.PopStyleVar(2);
    }

    private void RestoreSelectedScenario()
    {
        if (string.IsNullOrEmpty(Plugin.Config.LastSelectedScenario)) return;
        if (string.Equals(Plugin.Config.LastSelectedScenario, ChainerSelectionKey, StringComparison.Ordinal))
        {
            SelectChainer(persist: false);
            return;
        }
        if (string.Equals(Plugin.Config.LastSelectedScenario, MultiplayerSelectionKey, StringComparison.Ordinal))
        {
            SelectMultiplayer(persist: false);
            return;
        }
        foreach (var scenario in Plugin.Game.Catalog.Scenarios)
        {
            if (!string.Equals(
                    scenario.FullName(),
                    Plugin.Config.LastSelectedScenario,
                    StringComparison.Ordinal))
                continue;
            SelectScenario(scenario, persist: false);
            return;
        }
    }

    internal void SelectChainer(bool persist = true)
    {
        if (_selectedScenario is { } previousScenario)
            _waymarkMemory[previousScenario.Phase.Zone] = _selectedWaymark;

        _chainerSelected = true;
        _multiplayerSelected = false;
        _openZone = UmadZone.Instance;

        if (persist)
        {
            Plugin.Config.LastSelectedScenario = ChainerSelectionKey;
            Plugin.Config.Save();
        }
    }

    internal void SelectMultiplayer(bool persist = true)
    {
        if (_selectedScenario is { } previousScenario)
            _waymarkMemory[previousScenario.Phase.Zone] = _selectedWaymark;

        _multiplayerSelected = true;
        _chainerSelected = false;
        _openZone = UmadZone.Instance;

        if (persist)
        {
            Plugin.Config.LastSelectedScenario = MultiplayerSelectionKey;
            Plugin.Config.Save();
        }
    }

    internal void OpenChainer()
    {
        SelectChainer();
        IsOpen = true;
        BringToFront();
    }

    // Select a scenario and reset its per-scenario UI state (strat, waymark, remembered region).
    private void SelectScenario(IScenario scenario, bool persist = true)
    {
        _chainerSelected = false;
        _multiplayerSelected = false;
        ApplyScenarioSelection(scenario, persist);
    }

    private void ApplyScenarioSelection(IScenario scenario, bool persist)
    {
        if (_selectedScenario is { } previousScenario)
            _waymarkMemory[previousScenario.Phase.Zone] = _selectedWaymark;

        _selectedScenario = scenario;
        _openZone = scenario.Phase.Zone;
        InitialResource.SyncScenario(scenario);
        _soloMode = false;
        Plugin.Config.SelectedStratByScenario ??= new();
        var savedStrat = Plugin.Config.SelectedStratByScenario.TryGetValue(scenario.FullName(), out var remembered)
            ? remembered
            : 0;
        _selectedStrat = savedStrat >= 0 && savedStrat < scenario.AiStrats.Count ? savedStrat : 0;
        _selectedWaymark = _waymarkMemory.GetValueOrDefault(scenario.Phase.Zone);
        if (_selectedWaymark < 0 || _selectedWaymark >= scenario.Phase.Zone.WaymarkPresets.Count)
            _selectedWaymark = 0;
        // Restore the last region picked for this scenario; after a reload fall back to the
        // remembered strat's own group so ReconcileStrat preserves the restored strat.
        _selectedStratGroup = _stratGroupMemory.GetValueOrDefault(scenario);
        if (_selectedStratGroup is null && _selectedStrat >= 0 && _selectedStrat < scenario.AiStrats.Count)
            _selectedStratGroup = scenario.AiStrats[_selectedStrat].Group;
        ReconcileStrat();

        if (persist)
        {
            Plugin.Config.LastSelectedScenario = scenario.FullName();
            Plugin.Config.Save();
        }
    }

    private const string MpDisabledReason = "联机模式下不可用。";

    // Distinct, ordered region labels from the strats' IScenarioAi.Group; empty = ungrouped.
    private static IReadOnlyList<string> StratGroups(IScenario scenario)
    {
        var groups = new List<string>();
        foreach (var ai in scenario.AiStrats)
            if (ai.Group is { } g && !groups.Contains(g)) groups.Add(g);
        return groups;
    }

    private void DrawMainContent()
    {
        var inSession = InSession;
        if (_chainerSelected)
        {
            DrawChainerContent(Plugin.Game, inSession);
            return;
        }
        if (_multiplayerSelected)
        {
            DrawMultiplayerTab(Plugin.Game, inSession);
            return;
        }

        if (_selectedScenario == null)
        {
            DrawScenarioPanelToggle();
            ImGui.SameLine();
            ImGui.TextDisabled("请选择一个场景");
            DrawBridgeStatus();
            if (inSession) DrawSession();
            return;
        }

        var game = Plugin.Game;
        if (Plugin.UmadChain.IsInChainSession)
        {
            DrawScenarioHeader(game);
            DrawChainerWorkingNotice();
            return;
        }

        var mpGuest = IsGuest;
        ReconcileSetup(inSession, mpGuest);
#if DEBUG
        if (inSession) game.EventTimeScale = 1f;
#endif

        DrawScenarioHeader(game);
        if (inSession) DrawSession();
        DrawPrimaryActions(game, inSession);
        // Solo mode removed
        DrawLocationHint();
        DrawRunOptions(game, Plugin.Practice, inSession);

        ImGui.Spacing();
        DrawSections(_selectedScenario, inSession, mpGuest);
    }

    private void DrawChainerContent(AnoMech.Core.Game.Game game, bool inSession)
    {
        var chain = Plugin.UmadChain;
#if DEBUG
        if (inSession) game.EventTimeScale = 1f;
#endif
        DrawChainerHeader(game, chain);
        if (inSession) DrawSession(forChainer: true);
        DrawChainerPrimaryActions(game, chain, inSession);
        DrawLocationHint();

        if (inSession)
        {
            var mp = Plugin.Multiplayer;
            if (mp.IsChainWaitingTransition)
            {
                ImGui.Spacing();
                ImGui.TextColored(
                    MistakeColor,
                    $"转场不可选中等待中：即将进入 P{mp.ChainPendingNextStageIndex + 1}（剩余 {mp.ChainTransitionWaitRemaining:F2}s）");
            }
            else if (mp.IsChainRunning && mp.ChainCurrentStageIndex >= 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(
                    RunningColor,
                    $"运行中：{UmadEncounterChain.Stages[mp.ChainCurrentStageIndex].Label}");
            }
        }
        else if (chain.IsWaitingTransition)
        {
            ImGui.Spacing();
            ImGui.TextColored(
                MistakeColor,
                $"转场不可选中等待中：即将进入 P{chain.PendingNextStageIndex + 1}（剩余 {chain.TransitionWaitRemaining:F2}s）");
        }
        else if (chain.IsActive && chain.CurrentStageIndex >= 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(
                RunningColor,
                $"运行中：{UmadEncounterChain.Stages[chain.CurrentStageIndex].Label} | 位置：{chain.FormatRoleLabel()}");
        }

        DrawRunOptions(game, Plugin.Practice, inSession);

        ImGui.Spacing();
        var startRefusal = ChainStartRefusal(inSession);
        var mpLocked = inSession && Plugin.Multiplayer.Session.Started;
        UmadEncounterChainUi.DrawBody(
            chain,
            startRefusal != null,
            startRefusal,
            SyncRoleOverride,
            inSession: inSession,
            isGuest: IsGuest,
            settingsLocked: mpLocked);
    }

    private void DrawMultiplayerTab(AnoMech.Core.Game.Game game, bool inSession)
    {
        DrawMultiplayerHeader(game, inSession);
        if (!inSession && Plugin.UmadChain.IsInChainSession)
        {
            DrawChainerWorkingNotice();
            return;
        }

        ImGui.Spacing();
        string? scenarioLabel;
        if ((inSession && Plugin.Multiplayer.Session.ChainMode) || (!inSession && _chainerSelected))
        {
            var phaseIdx = inSession ? Plugin.Multiplayer.Session.ChainStartPhase : Plugin.UmadChain.StartPhaseIndex;
            var stage = UmadEncounterChain.Stages[Math.Clamp(phaseIdx, 0, UmadEncounterChain.Stages.Length - 1)].Label;
            scenarioLabel = $"串联器（起始：{stage}）";
        }
        else
        {
            scenarioLabel = _selectedScenario is { } s ? FormatScenarioLabel(s) : null;
        }
        multiplayerUi.DrawMultiplayerTab(Selection, scenarioLabel);
    }

    private void DrawMultiplayerHeader(AnoMech.Core.Game.Game game, bool inSession)
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        var contentStart = ImGui.GetCursorScreenPos();

        DrawScenarioPanelToggle();
        ImGui.SameLine();
        ImGui.TextDisabled($"{UmadZone.Instance.Name} —");
        ImGui.SameLine(0f, 4f * uiScale);
        ImGui.TextUnformatted("联机");
        if (inSession)
        {
            DrawRoomStatusIfInSession();
        }
        else
        {
            DrawRunStatus(game);
        }
        DrawBridgeStatus();

        var dividerColor = StyleColor(ImGuiCol.TextDisabled);
        dividerColor.W *= 0.35f;
        var dividerY = contentStart.Y + ImGui.GetFrameHeight();
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(ImGui.GetWindowPos().X, dividerY),
            new Vector2(ImGui.GetWindowPos().X + ImGui.GetWindowSize().X, dividerY),
            ImGui.GetColorU32(dividerColor),
            1f * uiScale);
        ImGui.SetCursorScreenPos(new Vector2(
            contentStart.X,
            dividerY + ImGui.GetStyle().ItemSpacing.Y));
    }

    private void DrawChainerHeader(AnoMech.Core.Game.Game game, UmadEncounterChain chain)
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        var contentStart = ImGui.GetCursorScreenPos();

        DrawScenarioPanelToggle();
        ImGui.SameLine();
        ImGui.TextDisabled($"{UmadZone.Instance.Name} —");
        ImGui.SameLine(0f, 4f * uiScale);
        ImGui.TextUnformatted("串联器");
        if (InSession && Plugin.Multiplayer.IsChainWaitingTransition)
        {
            ImGui.SameLine(0f, 8f * uiScale);
            ImGui.TextColored(MistakeColor, $"· 转场等待中 P{Plugin.Multiplayer.ChainPendingNextStageIndex + 1} ({Plugin.Multiplayer.ChainTransitionWaitRemaining:F2}s)");
        }
        else if (InSession && Plugin.Multiplayer.IsChainRunning && Plugin.Multiplayer.ChainCurrentStageIndex >= 0)
        {
            ImGui.SameLine(0f, 8f * uiScale);
            ImGui.TextColored(RunningColor, $"· 运行中 ({UmadEncounterChain.Stages[Plugin.Multiplayer.ChainCurrentStageIndex].Label})");
        }
        else if (chain.IsWaitingTransition)
        {
            ImGui.SameLine(0f, 8f * uiScale);
            ImGui.TextColored(MistakeColor, $"· 转场等待中 P{chain.PendingNextStageIndex + 1} ({chain.TransitionWaitRemaining:F2}s)");
        }
        else if (chain.IsActive && chain.CurrentStageIndex >= 0)
        {
            ImGui.SameLine(0f, 8f * uiScale);
            ImGui.TextColored(RunningColor, $"· 运行中 ({UmadEncounterChain.Stages[chain.CurrentStageIndex].Label})");
        }
        else
        {
            DrawRunStatus(game);
        }
        DrawRoomStatusIfInSession();
        DrawBridgeStatus();

        var dividerColor = StyleColor(ImGuiCol.TextDisabled);
        dividerColor.W *= 0.35f;
        var dividerY = contentStart.Y + ImGui.GetFrameHeight();
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(ImGui.GetWindowPos().X, dividerY),
            new Vector2(ImGui.GetWindowPos().X + ImGui.GetWindowSize().X, dividerY),
            ImGui.GetColorU32(dividerColor),
            1f * uiScale);
        ImGui.SetCursorScreenPos(new Vector2(
            contentStart.X,
            dividerY + ImGui.GetStyle().ItemSpacing.Y));
    }

    private static string? ChainStartRefusal(bool inSession)
    {
        if (inSession)
        {
            var mp = Plugin.Multiplayer;
            if (mp.Session.Started || mp.IsRunning) return "战斗进行中。";
            if (!mp.IsConnected) return "尚未连接到中继服务器。";
            if (mp.IsRadminRequiredAndOffline) return "Radmin 已关闭或离线，请先重新上线后再开始。";
            if (mp.IsReadyCheckActive) return "正在等待全员准备确认...";
            if (mp.Session.Names.Keys.Any(mp.IsVersionMismatched)) return "有成员的插件版本不一致，开始前全员需保持一致。";
            return null;
        }
        if (ZoneControl.StartBlockedReason(out var settling) is { } blocked)
            return settling != null ? $"等待 {settling} 稳定..." : $"无法开始：{blocked}";
        return null;
    }

    private void DrawChainerPrimaryActions(AnoMech.Core.Game.Game game, UmadEncounterChain chain, bool inSession)
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        var actionSize = new Vector2(140f * uiScale, 32f * uiScale);

        if (inSession)
        {
            if (RunActive)
            {
                if (DrawSemanticButton("停止", actionSize, StopColor))
                    plugin.Runs.Reset();
            }
            else
            {
                multiplayerUi.DrawChainStartButton(actionSize, chain);
            }

            if (game.World.Map.IsInInstance)
            {
                ImGui.SameLine();
                if (DrawSemanticButton("返回旅馆###leave-instance", actionSize, StopColor))
                    plugin.Runs.Leave();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("将全队带回旅馆，所有成员仍保留在联机房间内。");
            }
            return;
        }

        var startRefusal = ChainStartRefusal(inSession);
        var restart = chain.IsActive || game.ActiveScenario != null;
        var startLabel = restart ? "重新开始###chain-start" : "开始###chain-start";

        ImGui.BeginDisabled(startRefusal != null);
        if (DrawSemanticButton(startLabel, actionSize, StartColor))
            chain.StartFromPhase(chain.StartPhaseIndex);
        ImGui.EndDisabled();
        if (startRefusal != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(startRefusal);

        if (chain.IsActive || RunLive(game))
        {
            ImGui.SameLine();
            if (DrawSemanticButton("停止###chain-stop", actionSize, StopRunColor))
                chain.Stop();
        }
        else if (game.World.Map.IsInInstance)
        {
            ImGui.SameLine();
            if (DrawSemanticButton("离开副本###chain-leave-instance", actionSize, StopColor))
                plugin.Runs.Leave();
        }
    }

    private void DrawChainerWorkingNotice()
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        const string notice = "串联器工作中";
        var textSize = ImGui.CalcTextSize(notice);
        var avail = ImGui.GetContentRegionAvail();
        var boxWidth = MathF.Max(avail.X, MathF.Max(300f * uiScale, textSize.X + 40f * uiScale));
        var boxHeight = MathF.Max(avail.Y, 160f * uiScale);
        var start = ImGui.GetCursorScreenPos();

        var textPos = new Vector2(
            start.X + MathF.Max(0f, (boxWidth - textSize.X) * 0.5f),
            start.Y + MathF.Max(0f, (boxHeight - textSize.Y) * 0.5f));
        ImGui.GetWindowDrawList().AddText(
            textPos,
            ImGui.GetColorU32(StyleColor(ImGuiCol.TextDisabled)),
            notice);
        ImGui.Dummy(new Vector2(boxWidth, boxHeight));
    }

    // Every frame, Setup expanded or not: both Start buttons read these.
    // In a session the role comes from the Party panel seat, and only the host's region/strat
    // is broadcast and run; each is reset, not just disabled, so a stale pick can't apply.
    private void ReconcileSetup(bool mpConnected, bool mpGuest)
    {
        if (mpGuest)
        {
            _selectedStrat = 0;
            _selectedStratGroup = null;
        }
        ReconcileStrat();
    }

#if DEBUG
    private void DrawSeedControl()
    {
        ImGui.SetNextItemWidth(120f * ImGuiHelpers.GlobalScale);
        ImGui.InputTextWithHint("Seed##run-seed", "random", ref _seedText, 16, ImGuiInputTextFlags.CharsDecimal);
        if (_seedText.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear##run-seed")) _seedText = "";
        }

        // The world keeps its last run's Rng until the next start reseeds it.
        var lastText = Plugin.Game.World.Rng.Seed.ToString(CultureInfo.InvariantCulture);
        ImGui.TextUnformatted($"Last seed: {lastText}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Reuse##last-seed")) _seedText = lastText;
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy##last-seed")) ImGui.SetClipboardText(lastText);
        ImGui.Separator();
    }

    // In a session MultiplayerManager owns DebugBotControl.Enabled per run, so route through its
    // sticky toggle (as the Party panel does); solo nothing else writes the flag.
    private void DrawBotControlsPlayer(bool inSession)
    {
        var mp = Plugin.Multiplayer;
        if (inSession)
        {
            var botControlled = mp.DebugBotControlled;
            ImGui.BeginDisabled(mp.Session.Started);
            if (ImGui.Checkbox("Bot controls player##bot-controls-player", ref botControlled))
                mp.SetDebugBotControlled(botControlled);
            ImGui.EndDisabled();
        }
        else
        {
            var enabled = DebugBotControl.Enabled;
            if (ImGui.Checkbox("Bot controls player##bot-controls-player", ref enabled))
                DebugBotControl.Enabled = enabled;
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(inSession
                ? "Your seat is driven by the strat's AI. Locked once the fight starts."
                : "Your character is driven by the strat's AI, like a bot in your role.");
        ImGui.Separator();
    }
#endif

    // _selectedStrat stays an absolute index into AiStrats (what RunScenario consumes): for a
    // grouped scenario, a strat of the selected region (its first when the pick isn't in it, -1
    // when it has none); otherwise in range.
    private void ReconcileStrat()
    {
        if (_selectedScenario is not { } scenario) return;
        var strats = scenario.AiStrats;
        var groups = StratGroups(scenario);
        if (groups.Count == 0)
        {
            if (strats.Count == 0 || _selectedStrat < 0 || _selectedStrat >= strats.Count)
                _selectedStrat = 0;
            return;
        }
        if (!GroupsContain(groups, _selectedStratGroup)) _selectedStratGroup = groups[0];
        var inRegion = RegionStrats(strats);
        if (inRegion.Count == 0) _selectedStrat = -1;
        else if (!inRegion.Contains(_selectedStrat)) _selectedStrat = inRegion[0];
    }

    private List<int> RegionStrats(IReadOnlyList<IScenarioAi> strats)
    {
        var inRegion = new List<int>();
        for (var i = 0; i < strats.Count; i++)
            if (strats[i].Group == _selectedStratGroup) inRegion.Add(i);
        return inRegion;
    }

    // Mirrors the visibility rules of DrawStratSelector and DrawWaymarkSelector.
    private static bool HasStratChoice(IScenario scenario) =>
        StratGroups(scenario).Count > 0 || scenario.AiStrats.Count > 1;

    private static bool HasWaymarkChoice(IScenario scenario) =>
        scenario.Phase.Zone.WaymarkPresets.Count > 1;

    private void DrawSections(IScenario scenario, bool inSession, bool mpGuest)
    {
        if (ImGui.TreeNodeEx("基础设置###scenario-setup-v3",
                ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.FramePadding))
        {
            if (SettingsGrid.Begin("##scenario-setup-grid"))
            {
                if (!inSession) DrawRoleSelector();
                DrawInitialResourceSelector(scenario);
                DrawStratSelector(mpGuest);
                DrawWaymarkSelector();
                SettingsGrid.End();
            }
            ImGui.TreePop();
        }
        ImGui.Spacing();

        if (ImGui.TreeNodeEx("阶段设置###scenario-config-v3",
                ImGuiTreeNodeFlags.FramePadding))
        {
            if (inSession)
                multiplayerUi.DrawScenarioSettings(scenario);
            else
            {
                scenario.DrawSettings();
                scenario.DrawMultiplayerSettings();
            }
            ImGui.TreePop();
        }

#if DEBUG
        ImGui.Spacing();
        if (ImGui.TreeNodeEx("Debug###debug-v3",
                ImGuiTreeNodeFlags.FramePadding))
        {
            DrawSeedControl();
            DrawBotControlsPlayer(inSession);
            ImGui.BeginDisabled(inSession);
            ImGui.BeginGroup();
            debugMenu.DrawSpeedControl();
            ImGui.EndGroup();
            ImGui.EndDisabled();
            if (inSession && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(MpDisabledReason);
            debugMenu.DrawDebugContent();
            ImGui.TreePop();
        }
#endif
    }

    private void DrawScenarioHeader(AnoMech.Core.Game.Game game)
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        var contentStart = ImGui.GetCursorScreenPos();
        var scenario = _selectedScenario!;

        DrawScenarioPanelToggle();
        ImGui.SameLine();
        ImGui.TextDisabled($"{scenario.Phase.Zone.Name} —");
        ImGui.SameLine(0f, 4f * uiScale);
        ImGui.TextUnformatted(FormatScenarioLabel(scenario));
        DrawRunStatus(game);
        DrawRoomStatusIfInSession();
        DrawBridgeStatus();

        var dividerColor = StyleColor(ImGuiCol.TextDisabled);
        dividerColor.W *= 0.35f;
        var dividerY = contentStart.Y + ImGui.GetFrameHeight();
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(ImGui.GetWindowPos().X, dividerY),
            new Vector2(ImGui.GetWindowPos().X + ImGui.GetWindowSize().X, dividerY),
            ImGui.GetColorU32(dividerColor),
            1f * uiScale);
        ImGui.SetCursorScreenPos(new Vector2(
            contentStart.X,
            dividerY + ImGui.GetStyle().ItemSpacing.Y));
    }

    // Left-aligned after the name: a right-aligned widget isn't always given the room to draw.
    private void DrawRunStatus(AnoMech.Core.Game.Game game)
    {
        var (label, color) = RunStatus(game);
        ImGui.SameLine(0f, 8f * ImGuiHelpers.GlobalScale);
        ImGui.TextColored(color, $"· {label}");
        if (game.LastRun is not { Issues.Count: > 0 } run || !ImGui.IsItemHovered()) return;
        ImGui.BeginTooltip();
        foreach (var issue in run.Issues)
            ImGui.TextUnformatted($"{issue.Time,6:F1}s  {issue.Description}");
        ImGui.EndTooltip();
    }

    private static void DrawHeaderDotLabel(Vector4 color, string label, float spacingBefore = 10f)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SameLine(0f, spacingBefore * scale);
        var lineHeight = ImGui.GetTextLineHeight();
        var radius = lineHeight * 0.28f;
        var dotX = ImGui.GetCursorScreenPos().X + radius;
        ImGui.Dummy(new Vector2(radius * 2f, lineHeight));
        ImGui.SameLine(0f, 3f * scale);
        ImGui.TextColored(color, label);
        var centerY = (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) * 0.5f;
        ImGui.GetWindowDrawList().AddCircleFilled(
            new Vector2(dotX, centerY),
            radius,
            ImGui.GetColorU32(color));
    }

    private static void DrawRoomStatusIfInSession()
    {
        var mp = Plugin.Multiplayer;
        if (!mp.InSession) return;
        var color = !mp.IsConnected
            ? (mp.IsReconnecting ? MultiplayerUi.WarnColor : MultiplayerUi.BadColor)
            : (mp.IsRadminRequiredAndOffline || mp.IsHostStale)
                ? MultiplayerUi.BadColor
                : RunningColor;
        DrawHeaderDotLabel(color, $"房间中 ({mp.Session.Names.Count}/8)");
        if (ImGui.IsItemHovered())
        {
            if (mp.IsRadminRequiredAndOffline)
                ImGui.SetTooltip(mp.Embedded.IsRunning
                    ? "Radmin 已关闭或离线，队友将无法连接当前房间。"
                    : "Radmin 已关闭或离线，当前房间连接已断开。");
            else if (mp.IsHostStale)
                ImGui.SetTooltip($"长时间未收到房主响应（{mp.SecondsSinceHostMessage:F0} 秒），房主可能已掉线或 Radmin 离线。");
            else if (!mp.IsConnected)
                ImGui.SetTooltip(mp.IsReconnecting ? $"正在重连中继服务器...（第 {mp.ReconnectAttempt} 次）" : "未连接到联机房间。");
        }
    }

    // Three states: grey = bridge off, amber = on but nothing accepted a line yet, green = the
    // Endpoint answered. The label spells the state out so the colour is only a fast hint.
    private static void DrawBridgeStatus()
    {
        var mpSuppressed = AnoMech.Core.Game.ActLogBridge.SuppressedByMultiplayer;
        var configured = Plugin.Config?.EnableActBridge ?? false;
        var enabled = configured && !mpSuppressed;
        var connected = enabled && AnoMech.Core.Game.ActLogBridge.IsConnected;
        var color = !enabled
            ? new Vector4(0.55f, 0.55f, 0.55f, 1f)
            : connected
                ? new Vector4(0.40f, 0.85f, 0.40f, 1f)
                : new Vector4(0.95f, 0.72f, 0.25f, 1f);
        var label = !enabled
            ? "桥接功能已禁用"
            : connected
                ? "桥接功能已启用"
                : "桥接功能已启用，仍等待Endpoint";

        DrawHeaderDotLabel(color, label);

        if (!ImGui.IsItemHovered()) return;
        ImGui.BeginTooltip();
        if (mpSuppressed)
            ImGui.TextUnformatted(configured
                ? "联机模式下暂不适配宝宝椅桥接，已自动禁用（退出房间后自动恢复）。"
                : "联机模式下暂不适配宝宝椅桥接，不可用。");
        else if (!enabled)
            ImGui.TextUnformatted("在设置里勾选「宝宝椅桥接 (Endpoint)」即可启用。");
        else if (connected)
            ImGui.TextUnformatted($"已连通 Triggernometry，已发送 {AnoMech.Core.Game.ActLogBridge.SentCount} 行。");
        else
            ImGui.TextUnformatted("等待 Endpoint —— 请在 Triggernometry 设置里启用 Endpoint（默认端口 51423）。");
        if (enabled) ImGui.TextDisabled(Plugin.Config?.ActBridgeEndpointUrl ?? "");
        ImGui.EndTooltip();
    }

    // The live run's state, else how the selected scenario's last run ended.
    private (string Label, Vector4 Color) RunStatus(AnoMech.Core.Game.Game game)
    {
        var idle = ("待机", StyleColor(ImGuiCol.TextDisabled));
        if (game.LastRun is not { } run) return RunActive ? ("运行中", RunningColor) : idle;
        if (run.Ended && !_chainerSelected && run.Scenario != _selectedScenario) return idle;
        var status = run.Status;
        if (IsFailed(status)) return ("已失败", FailedColor);
        return status switch
        {
            SessionStatus.Succeeded => ("已通过", RunningColor),
            SessionStatus.CompletedWithMistake => ("有失误通过", MistakeColor),
            _ when run.Ended => ("已停止", StyleColor(ImGuiCol.TextDisabled)),
            SessionStatus.RunningWithMistake => ("运行中（有失误）", MistakeColor),
            _ => ("运行中", RunningColor),
        };
    }

    private static bool IsFailed(SessionStatus status)
        => status is SessionStatus.Failed or SessionStatus.Frozen or SessionStatus.CompletedFailed;

    // A run still playing, as opposed to one frozen or finished and only left standing.
    private static bool RunLive(AnoMech.Core.Game.Game game)
        => game.Status is SessionStatus.Running or SessionStatus.RunningWithMistake or SessionStatus.Failed;

    private void DrawScenarioPanelToggle()
    {
        if (DrawQuietIconButton(
                "scenario-panel-toggle",
                FontAwesomeIcon.Columns,
                active: ScenarioPanel.RequestedOpen))
            ScenarioPanel.ToggleRequested();
    }

    private static bool DrawQuietIconButton(string id, FontAwesomeIcon icon, bool active = false)
    {
        var button = StyleColor(ImGuiCol.Button);
        if (active)
        {
            var activeColor = StyleColor(ImGuiCol.ButtonActive);
            button = BlendColor(button, activeColor, 0.72f);
            button.W = MathF.Max(button.W, activeColor.W * 0.9f);
        }
        else
        {
            button.W *= 0.42f;
        }
        var hovered = StyleColor(ImGuiCol.ButtonHovered);
        if (active)
            hovered = BlendColor(hovered, StyleColor(ImGuiCol.ButtonActive), 0.55f);
        else
            hovered.W *= 0.78f;
        ImGui.PushStyleColor(ImGuiCol.Button, button);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hovered);
        if (active)
        {
            var border = AdjustColor(StyleColor(ImGuiCol.ButtonActive), 1.18f);
            border.W = 0.9f;
            ImGui.PushStyleColor(ImGuiCol.Border, border);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f * ImGuiHelpers.GlobalScale);
        }
        ImGui.PushStyleVar(
            ImGuiStyleVar.FramePadding,
            new Vector2(5f, 2f) * ImGuiHelpers.GlobalScale);
        var clicked = ImGuiComponents.IconButton(id, icon);
        ImGui.PopStyleVar(active ? 2 : 1);
        ImGui.PopStyleColor(active ? 3 : 2);
        return clicked;
    }

    private void DrawPrimaryActions(AnoMech.Core.Game.Game game, bool inSession)
    {
        var uiScale = ImGuiHelpers.GlobalScale;
        var actionSize = new Vector2(140f * uiScale, 32f * uiScale);
        if (!inSession)
            DrawStartButton(game, actionSize);
        else if (RunActive)
        {
            if (DrawSemanticButton("停止", actionSize, StopColor))
                plugin.Runs.Reset();
        }
        else
            multiplayerUi.DrawStartButton(actionSize, Selection);

        if (!inSession && RunLive(game))
        {
            ImGui.SameLine();
            if (DrawSemanticButton("停止###stop", actionSize, StopRunColor))
                plugin.Runs.Reset();
        }
        else if (game.World.Map.IsInInstance)
        {
            ImGui.SameLine();
            if (DrawSemanticButton(inSession ? "返回旅馆###leave-instance" : "离开副本###leave-instance", actionSize, StopColor))
                plugin.Runs.Leave();
            if (inSession && ImGui.IsItemHovered())
                ImGui.SetTooltip("将全队带回旅馆，所有成员仍保留在联机房间内。");
        }
    }

    private void DrawSession(bool forChainer = false)
    {
        multiplayerUi.DrawSessionStrip();
        multiplayerUi.DrawSessionMessages(Selection, forChainer ? Plugin.UmadChain : null);
    }

    private bool SoloSelected => false;

    // A start replaces whatever run is standing, so it needs no Stop first.
    private void DrawStartButton(AnoMech.Core.Game.Game game, Vector2 size)
    {
        var solo = SoloSelected;
        var selection = Selection;
        var refusal = plugin.Runs.StartRefusal(selection, solo);
        var restart = game.ActiveScenario is { } active && active == _selectedScenario;
        var label = plugin.Runs.StartWaitingOn != null ? "准备开始..." : restart ? "重新开始" : "开始";
        ImGui.BeginDisabled(refusal != null);
        if (DrawSemanticButton($"{label}###start", size, StartColor))
            plugin.Runs.Start(selection, solo);
        ImGui.EndDisabled();
        if (refusal != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(refusal);
    }

    private static bool DrawSemanticButton(string label, Vector2 size, Vector4 color)
    {
        PushSemanticColors(color);
        var clicked = ImGui.Button(label, size);
        PopSemanticColors();
        return clicked;
    }

    internal static void PushSemanticColors(Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, color);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AdjustColor(color, 1.16f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, AdjustColor(color, 0.84f));
    }

    internal static void PopSemanticColors() => ImGui.PopStyleColor(3);

    private static void PushSelectedScenarioStyle()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, BlendColor(StyleColor(ImGuiCol.Button), SelectionColor, 0.78f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, SelectionHoveredColor);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, SelectionActiveColor);
    }

    private static void PushScenarioHoverStyle()
    {
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, HoverColor);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, SelectionActiveColor);
    }

    private static void DrawSelectionAccent()
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var accentWidth = 3f * ImGuiHelpers.GlobalScale;
        ImGui.GetWindowDrawList().AddRectFilled(
            min,
            new Vector2(min.X + accentWidth, max.Y),
            ImGui.GetColorU32(SelectionColor));
    }

    private bool ZoneContains(IZone zone, IScenario? scenario) =>
        scenario != null && Plugin.Game.Catalog.PhasesOf(zone).Any(p => Plugin.Game.Catalog.ScenariosOf(p).Contains(scenario));

    private static Vector4 StyleColor(ImGuiCol color) => *ImGui.GetStyleColorVec4(color);

    private static Vector4 BlendColor(Vector4 from, Vector4 to, float amount) =>
        Vector4.Lerp(from, to, amount);

    private static Vector4 AdjustColor(Vector4 color, float factor) => new(
        Math.Clamp(color.X * factor, 0f, 1f),
        Math.Clamp(color.Y * factor, 0f, 1f),
        Math.Clamp(color.Z * factor, 0f, 1f),
        color.W);

    private void DrawSoloOption(AnoMech.Core.Game.Game game)
    {
        if (!_selectedScenario!.SupportsSolo) return;
        var running = RunLive(game);
        ImGui.BeginDisabled(running);
        ImGui.Checkbox("Solo", ref _soloMode);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(running
                ? "Stop the current scenario before changing the run mode."
                : "Run without simulated party members or party AI.");
    }

    // God mode is disabled while a session is being set up or is live; forced
    // off, not just disabled, so a stale value can't apply.
    private static void DrawRunOptions(AnoMech.Core.Game.Game game, PracticeLoop practice, bool mpActive)
    {
        practice.AutoRestart = false;
        ImGui.Spacing();
        if (mpActive) game.GodMode = false;
        ImGui.BeginDisabled(mpActive);
        var god = game.GodMode;
        if (ImGui.Checkbox("无敌模式", ref god)) game.GodMode = god;
        ImGui.EndDisabled();
        if (mpActive && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(MpDisabledReason);
    }

    // Drawn below the strat picker for scenarios that declare WaymarkPresets. _selectedWaymark
    // is the index passed to RunScenario on Start; changing it while a scenario is loaded
    // re-places the markers immediately (same live-feedback loop as the position readout).
    private void DrawWaymarkSelector()
    {
        if (_selectedScenario is null) return;
        var presets = _selectedScenario.Phase.Zone.WaymarkPresets;
        if (presets.Count <= 1) return;
        if (_selectedWaymark < 0 || _selectedWaymark >= presets.Count) _selectedWaymark = 0;

        var labels = new string[presets.Count];
        for (var i = 0; i < presets.Count; i++) labels[i] = presets[i].Name;

        SettingsGrid.Row("场标:");
        ImGui.SetNextItemWidth(SetupDropdownWidth * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("##waymarks", ref _selectedWaymark, labels, labels.Length))
        {
            _waymarkMemory[_selectedScenario.Phase.Zone] = _selectedWaymark;
            if (Plugin.Game.World.Map.IsInInstance)
                Plugin.Game.World.PlaceWaymarks(presets[_selectedWaymark].Markers);
        }
    }

    internal void SyncRoleOverride(PartyRole? role)
    {
        _roleOverride = role;
        Plugin.UmadChain.SelectedRole = role;
        Plugin.Config.LastSelectedRole = role;
        if (ScenarioSettingsSync.Serialize(Plugin.UmadChain.Settings) is { } chainJson)
            Plugin.Config.ChainSettings = chainJson;
        Plugin.Config.Save();
    }

    private void DrawRoleSelector()
    {
        var idx = _roleOverride is { } role ? (int)role + 1 : 0;
        SettingsGrid.Row("位置:");
        ImGui.SetNextItemWidth(SetupDropdownWidth * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("##role", ref idx, RoleLabels, RoleLabels.Length))
            SyncRoleOverride(idx == 0 ? null : (PartyRole)(idx - 1));
    }

    private void DrawInitialResourceSelector(IScenario scenario)
    {
        var job = PlayerJob.Current;
        var supported = InitialResourceApplier.IsSupportedJob(job);
        var active = supported && InitialResourceApplier.IsEnabledFor(scenario.FullName(), job);
        SettingsGrid.Row("初始资源:");
        ImGui.BeginDisabled(!supported);
        var label = active ? "自定义初始资源 (已启用)##custom_init_res" : "自定义初始资源##custom_init_res";
        if (ImGui.Button(label))
            InitialResource.OpenFor(scenario);
        ImGui.EndDisabled();
        if (!supported)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("暂未适配当前职业");
        }
    }

    // Only meaningful when a scenario offers more than one strat; hidden otherwise.
    // When the scenario declares StratGroups, a region-button row is drawn above the
    // dropdown and the dropdown is filtered to the selected region.
    private void DrawStratSelector(bool mpGuest)
    {
        if (_selectedScenario is null) return;
        var strats = _selectedScenario.AiStrats;
        var groups = StratGroups(_selectedScenario);
        if (groups.Count == 0 && strats.Count <= 1) return;
        ImGui.BeginDisabled(mpGuest);
        if (groups.Count > 0)
            DrawGroupedStratSelector(strats, groups);
        else
        {
            var labels = new string[strats.Count];
            for (var i = 0; i < strats.Count; i++) labels[i] = strats[i].Name;
            SettingsGrid.Row("打法:");
            ImGui.SetNextItemWidth(SetupDropdownWidth * ImGuiHelpers.GlobalScale);
            if (ImGui.Combo("##strat", ref _selectedStrat, labels, labels.Length))
                RememberStrat(_selectedScenario, _selectedStrat);
        }
        ImGui.EndDisabled();
        if (mpGuest && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("联机模式下统一使用房主的选择。");
    }

    // Region buttons + a region-filtered strat dropdown, over the pick ReconcileStrat keeps valid.
    private void DrawGroupedStratSelector(IReadOnlyList<IScenarioAi> strats, IReadOnlyList<string> groups)
    {
        SettingsGrid.Row("区服:");
        for (var i = 0; i < groups.Count; i++)
        {
            if (i > 0) ImGui.SameLine();
            var group = groups[i];
            var selected = _selectedStratGroup == group;
            if (selected) ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive));
            ImGui.PushID($"region{i}");
            if (ImGui.Button(group))
            {
                _selectedStratGroup = group;
                _stratGroupMemory[_selectedScenario!] = group; // remember across scenario switches
                ReconcileStrat();
                RememberStrat(_selectedScenario!, _selectedStrat);
            }
            ImGui.PopID();
            if (selected) ImGui.PopStyleColor();
        }

        var filtered = RegionStrats(strats);
        SettingsGrid.Row("打法:");
        if (filtered.Count == 0)
        {
            ImGui.TextDisabled("（该区服暂无打法）");
            return;
        }

        var localIdx = filtered.IndexOf(_selectedStrat);
        var labels = new string[filtered.Count];
        for (var i = 0; i < filtered.Count; i++) labels[i] = strats[filtered[i]].Name;
        ImGui.SetNextItemWidth(SetupDropdownWidth * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("##strat", ref localIdx, labels, labels.Length))
        {
            _selectedStrat = filtered[localIdx];
            RememberStrat(_selectedScenario!, _selectedStrat);
        }
    }

    private static void RememberStrat(IScenario scenario, int stratIndex)
    {
        if (stratIndex < 0) return;
        Plugin.Config.SelectedStratByScenario ??= new();
        var key = scenario.FullName();
        if (Plugin.Config.SelectedStratByScenario.TryGetValue(key, out var existing) && existing == stratIndex)
            return;
        Plugin.Config.SelectedStratByScenario[key] = stratIndex;
        Plugin.Config.Save();
    }

    // Grouped scenarios need a real strat in the active region.
    private bool HasStartableStrat()
    {
        if (_selectedScenario is not { } scenario) return false;
        if (StratGroups(scenario).Count == 0) return true;
        var strats = scenario.AiStrats;
        return _selectedStrat >= 0 && _selectedStrat < strats.Count
            && strats[_selectedStrat].Group == _selectedStratGroup;
    }

    private static bool GroupsContain(IReadOnlyList<string> groups, string? group)
    {
        if (group is null) return false;
        for (var i = 0; i < groups.Count; i++)
            if (groups[i] == group) return true;
        return false;
    }

    private void DrawLocationHint()
    {
        if (ZoneControl.IsInInn()) return;
        ImGui.TextDisabled("仅可在旅馆内启动模拟场景");
        ImGui.SameLine();
        ImGuiComponents.HelpMarker("请先回到旅馆再启动模拟场景。");
    }

    internal static string FormatScenarioLabel(IScenario scenario) => scenario.DisplayName() switch
    {
        "P1 Full" => "P1 凯夫卡",
        "P2 Full" => "P2 神凯夫卡",
        "P3 Full" => "P3 双神",
        "P4 Full" => "P4 凯夫卡",
        "P5 Full" => "P5 神凯夫卡",
        var other => other,
    };
}
