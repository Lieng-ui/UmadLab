using System;
using System.Collections.Generic;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using FFXIVClientStructs.FFXIV.Component.Shell;
using Lumina.Excel.Sheets;

namespace AnoMech.Core.Native.Implementations;

public sealed unsafe class PartyChatGuard : IDisposable
{
    private const string BlockedNotice = "出于安全考虑，模拟期间已拦截小队聊天，请使用语音或其他沟通手段。";
    private const long NotifyDebounceMs = 1000;

    private readonly HashSet<string> partyCommands;
    private Hook<UIModule.Delegates.ProcessChatBoxEntry>? processChatBoxEntryHook;
    private Hook<ShellCommandModule.Delegates.ExecuteCommandInner>? executeCommandInnerHook;
    private long lastNotifyTickMs;
    private bool disposed;

    public PartyChatGuard()
    {
        partyCommands = BuildPartyCommands();
        DiagnosticLog.Info($"[PartyChatGuard] Party command aliases: {string.Join(", ", partyCommands)}");

        try
        {
            var chatBoxAddr = UIModule.Addresses.ProcessChatBoxEntry.Value;
            if (chatBoxAddr != 0)
            {
                processChatBoxEntryHook = Plugin.GameInterop.HookFromAddress<UIModule.Delegates.ProcessChatBoxEntry>(
                    (nint)chatBoxAddr, ProcessChatBoxEntryDetour);
                processChatBoxEntryHook.Enable();
                DiagnosticLog.Info($"[PartyChatGuard] ProcessChatBoxEntry hooked at 0x{chatBoxAddr:X}");
            }
            else
            {
                DiagnosticLog.Warn("[PartyChatGuard] UIModule.Addresses.ProcessChatBoxEntry resolved to 0.");
            }
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[PartyChatGuard] Failed to hook ProcessChatBoxEntry: {e.Message}");
        }

        try
        {
            var execAddr = ShellCommandModule.Addresses.ExecuteCommandInner.Value;
            if (execAddr != 0)
            {
                executeCommandInnerHook = Plugin.GameInterop.HookFromAddress<ShellCommandModule.Delegates.ExecuteCommandInner>(
                    (nint)execAddr, ExecuteCommandInnerDetour);
                executeCommandInnerHook.Enable();
                DiagnosticLog.Info($"[PartyChatGuard] ExecuteCommandInner hooked at 0x{execAddr:X}");
            }
            else
            {
                DiagnosticLog.Warn("[PartyChatGuard] ShellCommandModule.Addresses.ExecuteCommandInner resolved to 0.");
            }
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[PartyChatGuard] Failed to hook ExecuteCommandInner: {e.Message}");
        }
    }

    private static HashSet<string> BuildPartyCommands()
    {
        var commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "/p",
            "/party",
            "/小队",
        };

        try
        {
            var sheet = Plugin.DataManager.GetExcelSheet<TextCommand>();
            if (sheet != null)
            {
                foreach (var row in sheet)
                {
                    var cmd = row.Command.ExtractText().Trim();
                    var shortCmd = row.ShortCommand.ExtractText().Trim();
                    var alias = row.Alias.ExtractText().Trim();
                    var shortAlias = row.ShortAlias.ExtractText().Trim();

                    if (IsCanonicalPartyToken(cmd)
                        || IsCanonicalPartyToken(shortCmd)
                        || IsCanonicalPartyToken(alias)
                        || IsCanonicalPartyToken(shortAlias))
                    {
                        AddNonEmpty(commands, cmd);
                        AddNonEmpty(commands, shortCmd);
                        AddNonEmpty(commands, alias);
                        AddNonEmpty(commands, shortAlias);
                    }
                }
            }
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[PartyChatGuard] Failed to scan TextCommand sheet: {e.Message}");
        }

        return commands;
    }

    private static bool IsCanonicalPartyToken(string token) =>
        string.Equals(token, "/party", StringComparison.OrdinalIgnoreCase)
        || string.Equals(token, "/p", StringComparison.OrdinalIgnoreCase);

    private static void AddNonEmpty(HashSet<string> set, string token)
    {
        if (!string.IsNullOrEmpty(token))
            set.Add(token);
    }

    private static bool IsSimulationActive() =>
        Plugin.Game?.World.Map.IsInInstance == true
        || ZoneControl.Current?.IsActive == true;

    private void ProcessChatBoxEntryDetour(UIModule* thisPtr, Utf8String* message, nint a4, bool saveToHistory)
    {
        if (IsSimulationActive() && ShouldBlock(message, thisPtr, null, out var reason))
        {
            NotifyBlocked("ProcessChatBoxEntry", reason);
            return;
        }

        processChatBoxEntryHook!.Original(thisPtr, message, a4, saveToHistory);
    }

    private void ExecuteCommandInnerDetour(ShellCommandModule* thisPtr, Utf8String* command, UIModule* uiModule)
    {
        if (IsSimulationActive() && ShouldBlock(command, uiModule, thisPtr, out var reason))
        {
            NotifyBlocked("ExecuteCommandInner", reason);
            return;
        }

        executeCommandInnerHook!.Original(thisPtr, command, uiModule);
    }

    private bool ShouldBlock(Utf8String* rawMessage, UIModule* uiModule, ShellCommandModule* shellModule, out string reason)
    {
        reason = string.Empty;
        var text = ReadUtf8(rawMessage);
        if (string.IsNullOrEmpty(text)) return false;

        if (text[0] == '/')
        {
            var token = ExtractFirstToken(text);
            if (partyCommands.Contains(token))
            {
                reason = $"command:{token}";
                return true;
            }
            return false;
        }

        if (IsActiveChannelParty(uiModule, shellModule))
        {
            reason = "active_channel:party";
            return true;
        }

        return false;
    }

    private bool IsActiveChannelParty(UIModule* uiModule, ShellCommandModule* shellModule)
    {
        try
        {
            var raptureShell = uiModule != null
                ? uiModule->GetRaptureShellModule()
                : RaptureShellModule.Instance();

            if (raptureShell != null && !raptureShell->TempChatCommand.IsEmpty)
            {
                var tempCmd = ReadUtf8(&raptureShell->TempChatCommand);
                return IsPartyCommandText(tempCmd);
            }

            var currentCmdPtr = shellModule != null
                ? &shellModule->CurrentChannel
                : (raptureShell != null ? &raptureShell->CurrentChannel : null);
            if (currentCmdPtr != null && !currentCmdPtr->IsEmpty)
            {
                var currentCmd = ReadUtf8(currentCmdPtr);
                if (IsPartyCommandText(currentCmd))
                    return true;
            }

            var chatLog = AgentChatLog.Instance();
            if (chatLog != null && chatLog->CurrentChannel == ChatChannel.Party)
                return true;
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[PartyChatGuard] IsActiveChannelParty failed: {e.Message}");
        }

        return false;
    }

    private bool IsPartyCommandText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var token = ExtractFirstToken(text.TrimStart());
        return !string.IsNullOrEmpty(token) && partyCommands.Contains(token);
    }

    private static string ExtractFirstToken(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]))
                return text[..i];
        }
        return text;
    }

    private static string? ReadUtf8(Utf8String* str)
    {
        if (str == null || str->IsEmpty) return null;
        try
        {
            return str->ToString();
        }
        catch
        {
            return null;
        }
    }

    private void NotifyBlocked(string source, string reason)
    {
        DiagnosticLog.Info($"[PartyChatGuard] Blocked party chat during simulation (source={source}, reason={reason}).");
        var now = Environment.TickCount64;
        if (now - lastNotifyTickMs < NotifyDebounceMs) return;
        lastNotifyTickMs = now;
        Plugin.ToastGui.ShowError(BlockedNotice);
        Plugin.ChatGui.PrintError(BlockedNotice);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        processChatBoxEntryHook?.Dispose();
        processChatBoxEntryHook = null;
        executeCommandInnerHook?.Dispose();
        executeCommandInnerHook = null;
    }
}
