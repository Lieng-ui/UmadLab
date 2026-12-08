using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AnoMech.Core.Game;
using AnoMech.Core.Native.Interfaces;
using AnoMech.Core.SimObjects;

namespace AnoMech.Core.Map;

// The sim's field markers; present only once a run placed some, so Despawn clears the field
// only after the sim wrote to it. Also restores preset markers if an external plugin (e.g.
// BBY / PostNamazu auto-clear on zone-in) wipes them mid-run.
public sealed class SimWaymarks : ISimObject
{
    private const float CheckIntervalSeconds = 0.35f;
    private const float RestoreCooldownSeconds = 1.0f;
    private const int MaxRestoresPerPlace = 5;

    private readonly Coordinates coordinates;
    private IReadOnlyList<(WaymarkSlot Slot, Vector3 Position)>? placedMarkers;
    private float checkCooldown;
    private float restoreCooldown;
    private int restoreCount;

    internal SimWaymarks(Coordinates coordinates)
    {
        this.coordinates = coordinates;
    }

    public bool IsActive => true;

    // Scenario-local offsets; replaces the whole set.
    public void Place(IReadOnlyList<Waymark> layout)
    {
        var markers = layout.Select(w => (w.Slot, coordinates.ToGlobal(w.Offset))).ToList();
        placedMarkers = markers.Count > 0 ? markers : null;
        checkCooldown = CheckIntervalSeconds;
        restoreCooldown = 0f;
        restoreCount = 0;
        if (!Natives.Waymarks.Place(markers))
            Plugin.Log.Warning("Waymarks: MarkingController unavailable");
    }

    public void Tick(float deltaSeconds)
    {
        if (placedMarkers is not { Count: > 0 } markers || restoreCount >= MaxRestoresPerPlace)
            return;

        if (restoreCooldown > 0f)
            restoreCooldown = MathF.Max(0f, restoreCooldown - deltaSeconds);

        checkCooldown -= deltaSeconds;
        if (checkCooldown > 0f) return;
        checkCooldown = CheckIntervalSeconds;

        if (restoreCooldown > 0f) return;
        if (Natives.Waymarks.ActiveCount() != 0) return;

        if (Natives.Waymarks.Place(markers))
        {
            restoreCount++;
            restoreCooldown = RestoreCooldownSeconds;
            DiagnosticLog.Info($"[Waymarks] Field markers were cleared externally; restored {markers.Count} preset marker(s) (#{restoreCount}).");
        }
    }

    public void Despawn()
    {
        placedMarkers = null;
        Natives.Waymarks.ClearAll();
    }
}
