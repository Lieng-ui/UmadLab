using System;
using System.Text.Json;
using AnoMech.Core;
using AnoMech.Scenarios.Umad.FullEncounter;

namespace AnoMech.Scenarios;

// The settings objects the UI edits live on instances that are rebuilt on every plugin load, so
// their values are mirrored into the config file and put back on the next start. Without this,
// every update, reload or game restart silently reset them to the defaults.
internal static class ScenarioSettingsStore
{
    // Cheap enough to poll: the snapshot is a few hundred bytes per scenario and only written out
    // when it actually differs from what the config already holds.
    private const double CaptureIntervalSeconds = 1.5;
    private static DateTime lastCapture = DateTime.MinValue;

    public static void Restore(Configuration config, ScenarioCatalog catalog)
    {
        var restored = 0;
        foreach (var scenario in catalog.Scenarios)
        {
            if (scenario.SettingsOverrides is not { } overrides) continue;
            if (!config.ScenarioSettings.TryGetValue(KeyOf(overrides), out var json) || string.IsNullOrEmpty(json)) continue;
            if (ScenarioSettingsSync.Apply(overrides, json)) restored++;
        }
        if (restored > 0)
            DiagnosticLog.Info($"[ScenarioSettings] Restored {restored} scenario setting group(s).");
    }

    // UmadChainSettings is a plain config object owned by the chainer, so it needs no snapshot
    // type of its own: it is filled in place, which keeps the chain's forwarding properties valid
    // and avoids re-running the decisive/thunder coupling the user's saved values already encode.
    public static void RestoreChain(Configuration config, UmadEncounterChain chain)
    {
        if (string.IsNullOrEmpty(config.ChainSettings)) return;
        if (ScenarioSettingsSync.Apply(chain.Settings, config.ChainSettings))
            DiagnosticLog.Info("[ScenarioSettings] Restored chain settings.");
    }

    // Called from the frame pump; writes the config only when something actually changed.
    public static void CaptureIfChanged(Configuration config, ScenarioCatalog catalog, UmadEncounterChain chain)
    {
        var now = DateTime.UtcNow;
        if ((now - lastCapture).TotalSeconds < CaptureIntervalSeconds) return;
        lastCapture = now;

        var changed = false;
        foreach (var scenario in catalog.Scenarios)
        {
            if (scenario.SettingsOverrides is not { } overrides) continue;
            var json = ScenarioSettingsSync.Serialize(overrides);
            if (json == null) continue;
            var key = KeyOf(overrides);
            if (config.ScenarioSettings.TryGetValue(key, out var existing) && existing == json) continue;
            config.ScenarioSettings[key] = json;
            changed = true;
        }

        var chainJson = ScenarioSettingsSync.Serialize(chain.Settings);
        if (chainJson != null && chainJson != config.ChainSettings)
        {
            config.ChainSettings = chainJson;
            changed = true;
        }

        if (changed) config.Save();
    }

    private static string KeyOf(object overrides) => overrides.GetType().FullName ?? overrides.GetType().Name;
}
