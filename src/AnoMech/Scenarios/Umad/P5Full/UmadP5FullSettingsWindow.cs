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
        if (SettingsGrid.Begin("##umad_p5full"))
        {
            var cd = Overrides.CountdownSeconds;
            SettingsGrid.Row("开怪倒数 (s)");
            SettingsGrid.ItemWidth(180);
            if (ImGui.SliderFloat("##umadp5full_cd", ref cd, 0f, 15f, "%.0f s"))
                Overrides.CountdownSeconds = MathF.Round(cd);

            var clearSec = Overrides.ClearTimeSec;
            SettingsGrid.Row("过本击杀时间 (s)");
            SettingsGrid.ItemWidth(180);
            if (ImGui.SliderFloat("##umadp5full_clear", ref clearSec, 160f, 220f, "%.1f s"))
                Overrides.ClearTimeSec = MathF.Round(clearSec * 10f) / 10f;

            SettingsGrid.End();
        }
    }
}
