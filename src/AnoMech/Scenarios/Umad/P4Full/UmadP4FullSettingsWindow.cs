using System;
using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Umad.P4Full;

public sealed class UmadP4FullSettingsWindow
{
    public UmadP4FullStateOverrides Overrides { get; } = new();

    public void Draw()
    {
        // Every mystery-cast real/fake roll stays at its default (random); the per-cast pickers
        // and the reset button are intentionally not exposed.
        if (SettingsGrid.Begin("##umad_p4full"))
        {
            var cd = Overrides.CountdownSeconds;
            SettingsGrid.Row("开怪倒数 (s)");
            SettingsGrid.ItemWidth(180);
            if (ImGui.SliderFloat("##umadp4full_cd", ref cd, 0f, 15f, "%.0f s"))
                Overrides.CountdownSeconds = MathF.Round(cd);

            SettingsGrid.End();
        }

        ImGui.Spacing();

        var cs = Overrides.EnableCheatSheet;
        if (ImGui.Checkbox("开启P4小抄##umadp4full_cs", ref cs))
            Overrides.EnableCheatSheet = cs;

        if (Overrides.EnableCheatSheet)
        {
            ImGui.Indent();
            var mode = Overrides.CheatSheetMode;
            if (ImGui.RadioButton("打印自身解法##umadp4full_cs_self", mode == P4CheatSheetMode.SelfSolution))
                Overrides.CheatSheetMode = P4CheatSheetMode.SelfSolution;
            if (ImGui.RadioButton("打印盗火1摇8表格宏##umadp4full_cs_daohuo", mode == P4CheatSheetMode.DaohuoTableMacro))
                Overrides.CheatSheetMode = P4CheatSheetMode.DaohuoTableMacro;
            ImGui.Unindent();
        }
    }
}
