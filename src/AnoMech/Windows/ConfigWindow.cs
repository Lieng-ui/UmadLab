using System;
using System.Numerics;
using AnoMech.Core.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace AnoMech.Windows;

public class ConfigWindow : Window, IDisposable
{
    private readonly Configuration configuration;

    public ConfigWindow(Plugin plugin) : base("UmadLab 设置###AnoMechConfig")
    {
        Flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar |
                ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysAutoResize;

        var width = 380 * ImGuiHelpers.GlobalScale;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(width, 0), MaximumSize = new Vector2(width, float.MaxValue) };

        configuration = Plugin.Config;
    }

    public void Dispose() { }

    public override void Draw()
    {
        var onInn = configuration.OpenSimMenuOnInn;
        if (ImGui.Checkbox("进入旅馆自动打开主界面", ref onInn))
        {
            configuration.OpenSimMenuOnInn = onInn;
            configuration.Save();
        }

        // Hidden on purpose: 静音场景 BGM / 显示机制成功失败标记 / 启用自身技能结算 /
        // 滑步判定窗口 / 启用坦克减伤判定. Their values are pinned in Plugin load instead.
        ImGui.Separator();

        var logging = configuration.EnableEventLogging;
        if (ImGui.Checkbox("启用事件日志", ref logging))
        {
            configuration.EnableEventLogging = logging;
            configuration.Save();
            if (logging) Plugin.LogManager.Open();
            else Plugin.LogManager.Close();
        }
        ImGui.SameLine();
        if (ImGui.Button("打开日志目录"))
            Plugin.LogManager.OpenLogsFolder();

        var mpActive = Plugin.Multiplayer.InSession;
        var actBridge = !mpActive && configuration.EnableActBridge;
        ImGui.BeginDisabled(mpActive);
        if (ImGui.Checkbox("宝宝椅桥接 (Endpoint)", ref actBridge) && !mpActive)
        {
            configuration.EnableActBridge = actBridge;
            configuration.Save();
            if (actBridge) ActLogBridge.Start();
            else ActLogBridge.Stop();
        }
        ImGui.EndDisabled();
        if (mpActive && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("联机模式下暂不适配宝宝椅桥接，已自动禁用（退出房间后自动恢复）。");
        else if (!mpActive && ImGui.IsItemHovered())
            ImGui.SetTooltip("通过 Triggernometry 自带 Endpoint 转发模拟日志。\n建议关闭bby中“开场自动应用标准场地标点”/一切act自动标点功能，避免与ulab内置标点功能冲突");
        if (!mpActive && configuration.EnableActBridge)
        {
            ImGui.SameLine();
            var status = ActLogBridge.IsConnected ? "已连通" : "等待 Endpoint";
            ImGui.TextDisabled($"({status}, {ActLogBridge.SentCount} 行)");

            var url = configuration.ActBridgeEndpointUrl ?? ActLogBridge.DefaultEndpointUrl;
            ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
            if (ImGui.InputText("Endpoint 地址##act_ep", ref url, 128))
            {
                configuration.ActBridgeEndpointUrl = url;
                configuration.Save();
            }
            // On its own line: sharing the row with the 220px input clipped the label on narrow windows.
            if (ImGui.Button("使用教程##act_ep_guide"))
                Util.OpenLink("https://www.bilibili.com/video/BV1k91VzkE6q/?spm_id_from=333.1387.list.card_archive.click");
            ImGui.SameLine();
            if (ImGui.Button("测试##act_ep_test"))
                ActLogBridge.EmitZoneEnter(1363, "妖星乱舞绝境战");
        }

        ImGui.Separator();

        var syncAppearance = configuration.SyncTeammateAppearance;
        if (ImGui.Checkbox("联机同步队友外观", ref syncAppearance))
        {
            configuration.SyncTeammateAppearance = syncAppearance;
            configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("联机时将真实队友的模型改为其本人当前捏脸、幻化、染色、武器与时尚眼镜（下次进本或重开对局生效）。");

        var syncLookAt = configuration.SyncTeammateLookAt;
        if (ImGui.Checkbox("联机同步队友视线追踪", ref syncLookAt))
        {
            configuration.SyncTeammateLookAt = syncLookAt;
            configuration.Save();
            if (!syncLookAt) Plugin.Multiplayer.ClearLocalPuppetTargets();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("联机时同步队友当前选中目标，使其头部与视线朝向目标（同时同步拔刀/收刀状态）。");

#if DEBUG
        ImGui.Separator();

        var safeMode = configuration.SafeMode;
        if (ImGui.Checkbox("Safe mode (debug)", ref safeMode))
        {
            configuration.SafeMode = safeMode;
            configuration.Save();
        }
        if (safeMode)
            ImGui.TextWrapped(
                "Safe mode cuts you off from server traffic while in the sim zone. " +
                "You won't see players joining or leaving the party, ready checks, " +
                "or duty pops.");
        else
            ImGui.TextWrapped(
                "Safe mode off — server packets reach the engine, so you'll see " +
                "party updates, ready checks, and duty pops. It's easier to break " +
                "the sim zone this way. You still can't send anything to the server " +
                "while in the instance.");
#endif
    }
}
