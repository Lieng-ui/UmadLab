using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Umad.P2Full;

public sealed class UmadP2FullSettingsWindow
{
    public UmadP2FullStateOverrides Overrides { get; } = new();

    private static readonly string[] UltimateEmbraceLabels = ["双T分摊", "MT单吃", "ST单吃"];

    public void Draw()
    {
        var cd = Overrides.CountdownSeconds;
        if (ImGui.SliderFloat("开怪倒数 (s)##p2full_cd", ref cd, 0f, 15f, "%.0f s"))
            Overrides.CountdownSeconds = cd;

        var embrace1 = (int)Overrides.FirstUltimateEmbrace;
        if (ImGui.Combo("第一次终末双腕##p2full_embrace1", ref embrace1, UltimateEmbraceLabels, UltimateEmbraceLabels.Length))
            Overrides.FirstUltimateEmbrace = (UltimateEmbraceMode)embrace1;

        var embrace2 = (int)Overrides.SecondUltimateEmbrace;
        if (ImGui.Combo("第二次终末双腕##p2full_embrace2", ref embrace2, UltimateEmbraceLabels, UltimateEmbraceLabels.Length))
            Overrides.SecondUltimateEmbrace = (UltimateEmbraceMode)embrace2;
    }
}
