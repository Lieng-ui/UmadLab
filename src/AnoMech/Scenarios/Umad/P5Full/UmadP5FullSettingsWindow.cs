using System;
using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Umad.P5Full;

public sealed class UmadP5FullSettingsWindow
{
    public UmadP5FullStateOverrides Overrides { get; } = new();

    public void Draw()
    {
        // Flood / Celestriad / Exaflares rolls stay at their defaults (random); only the pull
        // countdown and the clear time are user-facing. The solo-intro toggle and the reset
        // button are intentionally not exposed either.
        var cd = Overrides.CountdownSeconds;
        if (ImGui.SliderFloat("开怪倒数 (s)##umadp5full_cd", ref cd, 0f, 15f, "%.0f s"))
            Overrides.CountdownSeconds = MathF.Round(cd);

        var clearSec = Overrides.ClearTimeSec;
        if (ImGui.SliderFloat("过本击杀时间 (s)##umadp5full_clear", ref clearSec, 160f, 220f, "%.1f s"))
            Overrides.ClearTimeSec = clearSec;
    }
}
