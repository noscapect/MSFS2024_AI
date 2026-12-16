using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.Procedures;

namespace Msfs2024Ai.Copilot.FullFlight;

internal sealed class FullFlightStep
{
    public FullFlightStep(
        string label,
        Func<AircraftState, bool> verified,
        string? command = null,
        int? fuelPumpIndex = null,
        int timeoutSeconds = 15,
        int settleSeconds = 0,
        bool mustStaySet = true)
    {
        Label = label;
        Verified = verified;
        Command = command;
        FuelPumpIndex = fuelPumpIndex;
        Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        SettleTime = TimeSpan.FromSeconds(settleSeconds);
        MustStaySet = mustStaySet;
    }

    public string Label { get; }
    public Func<AircraftState, bool> Verified { get; }
    public string? Command { get; }
    public int? FuelPumpIndex { get; }
    public TimeSpan Timeout { get; }
    public TimeSpan SettleTime { get; }
    public bool MustStaySet { get; }
}

internal static class A320ParkedDeparture
{
    public static IReadOnlyList<FullFlightStep> Steps { get; } = BuildSteps();

    public static IReadOnlyList<FullFlightStep> FastSteps { get; } = BuildSteps(true);

    private static IReadOnlyList<FullFlightStep> BuildSteps(bool fast = false)
    {
        var setup = A320ProcedureLibrary.PowerUpAndInitialSetup;
        var preflight = A320ProcedureLibrary.FlightComputerAndPreFlight;
        var startApu = new FullFlightStep[]
        {
            new("APU MASTER ON", state => state.ApuMasterSwitchOn, "apu-master on"),
            new("APU master stabilization", state => state.ApuMasterSwitchOn, settleSeconds: 3),
            new("APU START", state => state.ApuStartButtonOn || state.ApuAvailable,
                "apu-start on", mustStaySet: false),
        };
        var steps = new List<FullFlightStep>
        {
            new("BAT 1 AUTO", state => state.Battery1On, "battery-1 on"),
            new("BAT 2 AUTO", state => state.Battery2On, "battery-2 on"),
            new("Cockpit power supplied", state => state.ExternalPowerOn || HasApuElectricalPower(state), "external-power on"),
            Reuse(setup, "fo-adirs-1"),
            new("ADIRS ON BAT extinguished after selector 1", state => !state.AdirsOnBattery,
                settleSeconds: 2, mustStaySet: false),
            Reuse(setup, "fo-adirs-2"),
            new("ADIRS ON BAT extinguished after selector 2", state => !state.AdirsOnBattery,
                settleSeconds: 2, mustStaySet: false),
            Reuse(setup, "fo-adirs-3"),
        };
        if (fast) steps.AddRange(startApu);
        steps.AddRange(new FullFlightStep[]
        {
            Reuse(setup, "fo-oxygen"),
            Reuse(setup, "fo-nav-logo"),
            Reuse(setup, "fo-strobe-auto"),
            new("Cockpit power stabilized", state => state.CockpitDisplaysReady,
                timeoutSeconds: 60, mustStaySet: false),
        });
        if (!fast) steps.AddRange(new FullFlightStep[]
        {
            Reuse(setup, "fo-apu-fire-test", timeoutSeconds: 24),
            Reuse(setup, "fo-engine-one-fire-test", timeoutSeconds: 24),
            Reuse(setup, "fo-engine-two-fire-test", timeoutSeconds: 24),
        });
        steps.AddRange(new FullFlightStep[]
        {
            Reuse(preflight, "fo-seatbelts-auto"),
            Reuse(preflight, "fo-no-smoking-auto"),
            Reuse(preflight, "fo-emergency-lights-armed")
        });

        Func<AircraftState, double>[] fuelPumpReadbacks =
        {
            state => state.FuelPump1State, state => state.FuelPump2State,
            state => state.FuelPump3State, state => state.FuelPump4State,
            state => state.FuelPump5State, state => state.FuelPump6State
        };
        for (var index = 0; index < A320FuelPumpProfile.Pumps.Count; index++)
        {
            var read = fuelPumpReadbacks[index];
            steps.Add(new FullFlightStep($"Fuel pump {A320FuelPumpProfile.Pumps[index].Name} ON",
                state => A320FuelPumpProfile.IsOn(read(state)), fuelPumpIndex: index));
        }

        // Fast Setup defers AVAIL and bleed to the existing Flow 3 checks.
        if (fast) return steps.AsReadOnly();
        steps.AddRange(startApu);
        steps.AddRange(new FullFlightStep[]
        {
            new("APU AVAIL", state => state.ApuAvailable, timeoutSeconds: 150),
            new("APU BLEED ON", state => state.ApuBleedOn, "apu-bleed on")
        });
        return steps.AsReadOnly();
    }

    public static int VerifiedStepCount(ProcedureDefinition flow, AircraftState state)
    {
        if (!state.IsA320NeoV2 || (flow != A320ProcedureLibrary.PowerUpAndInitialSetup
            && flow != A320ProcedureLibrary.FlightComputerAndPreFlight
            && flow != A320ProcedureLibrary.ApuStartAndPushback))
            return 0;
        return flow.Steps.Count(step => step.Id switch
        {
            "captain-fd-qnh" => DepartureInstrumentsVerified(state),
            "captain-displays" => DepartureDisplaysVerified(state),
            _ => step.IsComplete(state)
        });
    }

    public static bool TryGetDepartureQnh(AircraftState state, out int qnh)
    {
        qnh = 0;
        if (!(state.SeaLevelPressureHpa is >= 850 and <= 1100)) return false;
        qnh = (int)Math.Round(state.SeaLevelPressureHpa, MidpointRounding.AwayFromZero);
        return true;
    }

    public static bool QnhVerified(double indicatedHpa, bool standard, int qnh) =>
        !standard && Math.Abs(indicatedHpa - qnh) <= 0.5;

    public static bool DepartureInstrumentsVerified(AircraftState state) =>
        state.IsA320NeoV2 && state.A320CaptainFlightDirectorOn && state.A320FirstOfficerFlightDirectorOn
        && TryGetDepartureQnh(state, out var qnh)
        && QnhVerified(state.CaptainAltimeterHpa, state.CaptainAltimeterStandard, qnh)
        && QnhVerified(state.FirstOfficerAltimeterHpa, state.FirstOfficerAltimeterStandard, qnh);

    public static bool DepartureDisplaysVerified(AircraftState state) =>
        DepartureInstrumentsVerified(state) && state.CockpitDisplaysReady && state.AllAdirsNav
        && !state.AdirsOnBattery && state.DepartureInstrumentGaugesOk;

    public static bool PowerUpVerified(AircraftState state, bool fast = false)
    {
        var flow = A320ProcedureLibrary.PowerUpAndInitialSetup;
        return state.IsA320NeoV2 && flow.Steps.All(step =>
                fast && step.Id is ("fo-apu-fire-test" or "fo-engine-one-fire-test" or "fo-engine-two-fire-test")
                || step.IsComplete(state))
            && ProcedureCatalog.FindChecklist(state, flow.Id)!.Items.All(item =>
                fast && item.Challenge == "Fire tests" || item.Verify(state) == true);
    }

    public static bool HasApuElectricalPower(AircraftState state) =>
        state.ApuMasterSwitchOn && state.ApuAvailable
        && state.ApuGeneratorSwitchOn && state.ApuGeneratorPowerEstablished;

    public static bool HasPushbackPower(AircraftState state) =>
        HasApuElectricalPower(state) && state.ApuBleedOn && !state.ExternalPowerOn;

    public static bool ReadyForPushback(AircraftState state) =>
        Math.Abs(state.GroundSpeedKnots) <= 0.5 && HasPushbackConfiguration(state);

    public static bool HasPushbackConfiguration(AircraftState state) =>
        state.IsA320NeoV2 && state.OnGround
        && state.ParkingBrakeSet && state.EnginesOff
        && !state.Engine1StarterActive && !state.Engine2StarterActive
        && state.Battery1On && state.Battery2On && state.AllAdirsNav && state.FuelPumpsConfigured
        && HasPushbackPower(state) && state.BeaconOn && state.RequiredDoorsClosed
        && state.TransponderModeSelectorPosition is double mode && Math.Abs(mode - 1) < 0.1;

    private static FullFlightStep Reuse(ProcedureDefinition procedure, string id, int timeoutSeconds = 15)
    {
        var step = procedure.Steps.Single(candidate => candidate.Id == id && candidate.Command != null);
        return new FullFlightStep(step.Label, step.IsComplete, step.Command, timeoutSeconds: timeoutSeconds);
    }
}
