namespace AnoMech.Scenarios.Umad.P1Full;

public enum P1TankBusterTarget
{
    Mt = 0,
    St = 1,
}

public sealed class UmadP1FullStateOverrides
{
    public float CountdownSeconds { get; set; } = 5f;
    public P1TankBusterTarget FirstViciousDestruction { get; set; } = P1TankBusterTarget.Mt;
    public P1TankBusterTarget SecondViciousDestruction { get; set; } = P1TankBusterTarget.St;
    public P1TankBusterTarget FirstOverdrive { get; set; } = P1TankBusterTarget.St;
    public P1TankBusterTarget SecondOverdrive { get; set; } = P1TankBusterTarget.Mt;
    public bool PropsBindDirector { get; set; } = true;

    public void SetFirstViciousDestruction(P1TankBusterTarget tank)
    {
        FirstViciousDestruction = tank;
        SecondViciousDestruction = tank == P1TankBusterTarget.Mt ? P1TankBusterTarget.St : P1TankBusterTarget.Mt;
    }

    public void SetSecondViciousDestruction(P1TankBusterTarget tank)
    {
        SecondViciousDestruction = tank;
        FirstViciousDestruction = tank == P1TankBusterTarget.Mt ? P1TankBusterTarget.St : P1TankBusterTarget.Mt;
    }

    public void SetFirstOverdrive(P1TankBusterTarget tank)
    {
        FirstOverdrive = tank;
        SecondOverdrive = tank == P1TankBusterTarget.Mt ? P1TankBusterTarget.St : P1TankBusterTarget.Mt;
    }

    public void SetSecondOverdrive(P1TankBusterTarget tank)
    {
        SecondOverdrive = tank;
        FirstOverdrive = tank == P1TankBusterTarget.Mt ? P1TankBusterTarget.St : P1TankBusterTarget.Mt;
    }

    public void ResetTankBusterDefaults()
    {
        FirstViciousDestruction = P1TankBusterTarget.Mt;
        SecondViciousDestruction = P1TankBusterTarget.St;
        FirstOverdrive = P1TankBusterTarget.St;
        SecondOverdrive = P1TankBusterTarget.Mt;
    }
}
