using AnoMech.Scenarios.Umad.P4KefkaSays;

namespace AnoMech.Scenarios.Umad.P4Full;

public enum P4CheatSheetMode
{
    SelfSolution = 0,
    DaohuoTableMacro = 1,
}

public sealed class UmadP4FullStateOverrides
{
    public float CountdownSeconds { get; set; } = 5.0f;
    public bool EnableCheatSheet { get; set; } = true;
    public P4CheatSheetMode CheatSheetMode { get; set; } = P4CheatSheetMode.SelfSolution;
    public UmadP4KefkaSaysStateOverrides KefkaSays { get; } = new();
}
