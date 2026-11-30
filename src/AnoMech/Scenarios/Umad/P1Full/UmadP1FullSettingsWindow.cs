using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Umad.P1Full;

public sealed class UmadP1FullSettingsWindow
{
    public UmadP1FullStateOverrides Overrides { get; } = new();

    public void Draw()
    {
        var countdown = Overrides.CountdownSeconds;
        if (ImGui.SliderFloat("开怪倒数 (s)", ref countdown, 0f, 15f, "%.0f s"))
            Overrides.CountdownSeconds = countdown;
    }
}
