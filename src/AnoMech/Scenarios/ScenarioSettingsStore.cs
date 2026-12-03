using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using AnoMech.Core;
using AnoMech.Core.Game.Party;
using AnoMech.Scenarios.Umad.FullEncounter;
using AnoMech.Scenarios.Umad.P2Full;
using AnoMech.Scenarios.Umad.P3Full;
using AnoMech.Scenarios.Umad.P4Full;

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

    public static void RestoreChain(Configuration config, UmadEncounterChain chain)
    {
        if (string.IsNullOrEmpty(config.ChainSettings)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<ChainSettings>(config.ChainSettings);
            if (saved == null) return;
            CopyInto(saved, chain);
            DiagnosticLog.Info("[ScenarioSettings] Restored chain settings.");
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[ScenarioSettings] Could not read saved chain settings: {e.Message}");
        }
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

        var chainJson = JsonSerializer.Serialize(ChainSettings.From(chain));
        if (chainJson != config.ChainSettings)
        {
            config.ChainSettings = chainJson;
            changed = true;
        }

        if (changed) config.Save();
    }

    private static string KeyOf(object overrides) => overrides.GetType().FullName ?? overrides.GetType().Name;

    private static void CopyInto(object source, object target)
    {
        foreach (var property in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0) continue;
            var sourceProperty = source.GetType().GetProperty(property.Name);
            if (sourceProperty == null || sourceProperty.PropertyType != property.PropertyType) continue;
            property.SetValue(target, sourceProperty.GetValue(source));
        }
    }

    // Snapshot of the chainer's user-facing settings; the chain object itself carries run state
    // that must not be persisted.
    private sealed class ChainSettings
    {
        public float CountdownSeconds { get; set; } = 5f;
        public PartyRole? SelectedRole { get; set; } = PartyRole.MeleeDpsA;
        public bool SoloMode { get; set; }
        public int SelectedWaymark { get; set; }
        public UltimateEmbraceMode P2FirstUltimateEmbrace { get; set; } = UltimateEmbraceMode.DualTankShare;
        public UltimateEmbraceMode P2SecondUltimateEmbrace { get; set; } = UltimateEmbraceMode.DualTankShare;
        public bool EnableP3CheatSheet { get; set; } = true;
        public bool EnableP4CheatSheet { get; set; } = true;
        public P4CheatSheetMode P4CheatSheetMode { get; set; } = P4CheatSheetMode.SelfSolution;
        public BlackHoleTetherPriority P3TetherPriority { get; set; } = BlackHoleTetherPriority.Random;
        public P3TankTargetBoss P3Decisive1MtBoss { get; set; } = P3TankTargetBoss.Exdeath;
        public P3TankTargetBoss P3Decisive2MtBoss { get; set; } = P3TankTargetBoss.Chaos;
        public P3ThunderSoloTank P3Thunder1Solo { get; set; } = P3ThunderSoloTank.Mt;
        public P3ThunderSwapOrder P3Thunder2Swap { get; set; } = P3ThunderSwapOrder.MtThenSt;
        public P3ThunderSwapOrder P3Thunder3Swap { get; set; } = P3ThunderSwapOrder.MtThenSt;
        public P3ThunderSoloTank P3Thunder4Solo { get; set; } = P3ThunderSoloTank.St;
        public P3ThunderSwapOrder P3Thunder5Swap { get; set; } = P3ThunderSwapOrder.StThenMt;
        public float P3ChaosKillDelayAfterBigBangSec { get; set; } = 12.5f;
        public float P3ExdeathKillDelayAfterChaosSec { get; set; } = 6.0f;
        public float P5ClearTimeSec { get; set; } = 205.0f;

        public static ChainSettings From(UmadEncounterChain chain)
        {
            var settings = new ChainSettings();
            CopyInto(chain, settings);
            return settings;
        }
    }
}
