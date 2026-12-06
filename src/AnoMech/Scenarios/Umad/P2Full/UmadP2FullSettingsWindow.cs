using System;
using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Umad.P2Full;

public sealed class UmadP2FullSettingsWindow
{
    public UmadP2FullStateOverrides Overrides { get; } = new();

    private static readonly string[] UltimateEmbraceLabels = ["双T分摊", "MT单吃", "ST单吃"];

    public void Draw()
    {
        if (SettingsGrid.Begin("##umad_p2full"))
        {
            var cd = Overrides.CountdownSeconds;
            SettingsGrid.Row("开怪倒数 (s)");
            SettingsGrid.ItemWidth(180);
            if (ImGui.SliderFloat("##p2full_cd", ref cd, 0f, 15f, "%.0f s"))
                Overrides.CountdownSeconds = MathF.Round(cd);

            var embrace1 = (int)Overrides.FirstUltimateEmbrace;
            SettingsGrid.Row("第一次终末双腕");
            SettingsGrid.ItemWidth(180);
            if (ImGui.Combo("##p2full_embrace1", ref embrace1, UltimateEmbraceLabels, UltimateEmbraceLabels.Length))
                Overrides.FirstUltimateEmbrace = (UltimateEmbraceMode)embrace1;

            var embrace2 = (int)Overrides.SecondUltimateEmbrace;
            SettingsGrid.Row("第二次终末双腕");
            SettingsGrid.ItemWidth(180);
            if (ImGui.Combo("##p2full_embrace2", ref embrace2, UltimateEmbraceLabels, UltimateEmbraceLabels.Length))
                Overrides.SecondUltimateEmbrace = (UltimateEmbraceMode)embrace2;

            SettingsGrid.End();
        }
    }
}
