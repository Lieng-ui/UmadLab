using System;
using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Umad.P1Full;

public sealed class UmadP1FullSettingsWindow
{
    public UmadP1FullStateOverrides Overrides { get; } = new();

    private static readonly string[] TankBusterLabels = ["MT", "ST"];

    public void Draw()
    {
        if (SettingsGrid.Begin("##umad_p1full"))
        {
            var countdown = Overrides.CountdownSeconds;
            SettingsGrid.Row("开怪倒数 (s)");
            SettingsGrid.ItemWidth(180);
            if (ImGui.SliderFloat("##p1full_cd", ref countdown, 0f, 15f, "%.0f s"))
                Overrides.CountdownSeconds = MathF.Round(countdown);

            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.Spacing();

            SettingsGrid.Row("死刑配置");
            if (ImGui.SmallButton("恢复默认##p1full_reset_tb"))
                Overrides.ResetTankBusterDefaults();

            var vd1 = (int)Overrides.FirstViciousDestruction;
            SettingsGrid.Row("1恶狠狠毁荡");
            SettingsGrid.ItemWidth(180);
            if (ImGui.Combo("##p1full_vd1", ref vd1, TankBusterLabels, TankBusterLabels.Length))
                Overrides.SetFirstViciousDestruction((P1TankBusterTarget)vd1);

            var od1 = (int)Overrides.FirstOverdrive;
            SettingsGrid.Row("1制裁之光三连死刑");
            SettingsGrid.ItemWidth(180);
            if (ImGui.Combo("##p1full_od1", ref od1, TankBusterLabels, TankBusterLabels.Length))
                Overrides.SetFirstOverdrive((P1TankBusterTarget)od1);

            var vd2 = (int)Overrides.SecondViciousDestruction;
            SettingsGrid.Row("2恶狠狠毁荡");
            SettingsGrid.ItemWidth(180);
            if (ImGui.Combo("##p1full_vd2", ref vd2, TankBusterLabels, TankBusterLabels.Length))
                Overrides.SetSecondViciousDestruction((P1TankBusterTarget)vd2);

            var od2 = (int)Overrides.SecondOverdrive;
            SettingsGrid.Row("2制裁之光三连死刑");
            SettingsGrid.ItemWidth(180);
            if (ImGui.Combo("##p1full_od2", ref od2, TankBusterLabels, TankBusterLabels.Length))
                Overrides.SetSecondOverdrive((P1TankBusterTarget)od2);

            SettingsGrid.End();
        }

        ImGui.TextDisabled("注：1/2恶狠狠毁荡自动互斥，1/2制裁之光三连死刑自动互斥");
    }
}
