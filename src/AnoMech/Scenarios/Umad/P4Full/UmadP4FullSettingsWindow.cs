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
        var cd = Overrides.CountdownSeconds;
        if (ImGui.SliderFloat("开怪倒数 (s)##umadp4full_cd", ref cd, 0f, 15f, "%.0f s"))
            Overrides.CountdownSeconds = MathF.Round(cd);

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
