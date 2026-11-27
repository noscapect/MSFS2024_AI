using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.Diagnostics;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Procedures;

namespace Msfs2024Ai.Copilot;

internal sealed partial class CopilotService
{
    private void FlyInitialClimb(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (data.OnGround != 0 || data.Ias < flight.V2 - 18 || Math.Abs(data.Bank) > 30 || data.Pitch is < -24 or > 5
            || now - flight.Since > TimeSpan.FromSeconds(55))
        {
            StopAirborneAutomation(flight, "Initial climb left the capture envelope before AP1 engaged.");
            return;
        }
        if (data.Autopilot != 0)
        {
            NeutralizeFlightAxes();
            SetDepartureStage(flight, DepartureStage.Managed, "AP1 engaged. Following the FMGS departure.", now);
            AppendDashboardLog("Full Flight verified AP1 engagement after liftoff.");
            return;
        }

        SendFlightThrottle(flight.Throttle.TakeoffCommands());
        var targetPitch = data.DirectorPitch is <= -5 and >= -19 ? -data.DirectorPitch : 12.5;
        if (data.Ias < flight.V2) targetPitch = Math.Min(targetPitch, 9);
        var targetBank = data.Agl > 100 && Math.Abs(data.DirectorBank) is > 1 and <= 25
            ? data.DirectorBank : -TaxiPosition.Clamp(TaxiPosition.Turn(data.Heading, flight.Entry!.Course) * 0.5, -12, 12);
        CommandAttitude(data, targetPitch, targetBank);
        if (data.Agl >= 600 && data.VerticalSpeed >= 300 && data.Ias >= flight.V2 - 3 && Math.Abs(data.Bank) <= 15)
            RequestA320Autopilot(flight, now);
    }

    private void AdvanceManagedDeparture(FullFlightAirborne flight, AircraftState state, DateTime now)
    {
        var data = flight.Sensors;
        state.FullFlightAp1Verified = data.Autopilot != 0;
        state.FullFlightClimbThrust = flight.ClimbDetentCommanded && data.ClimbDetent;
        var transition = flight.Plan.TransitionAltitudeFeet ?? state.TransitionAltitudeFeet;
        var standard = state.CaptainAltimeterStandard && state.FirstOfficerAltimeterStandard;
        state.FullFlightClimbLightsReady = data.Altitude >= 10000 && (data.Altitude < transition || standard);
        if (data.Autopilot == 0) return;

        SetFullFlightAntiIce(flight, now);
        if (!standard && data.Altitude >= transition + 100 && now - flight.LastBaroCommand >= TimeSpan.FromSeconds(6))
        {
            flight.LastBaroCommand = now;
            if (!state.CaptainAltimeterStandard) SendFullFlightPushbackEvent(CopilotEvent.FullFlightBaroStandard, 1);
            if (!state.FirstOfficerAltimeterStandard) SendFullFlightPushbackEvent(CopilotEvent.FullFlightBaroStandard, 2);
        }

        if (data.Agl >= 1500 && !data.ClimbDetent && now - flight.LastClimbCommand >= TimeSpan.FromSeconds(2))
        {
            flight.ClimbDetentCommanded = true;
            flight.LastClimbCommand = now;
            SendFlightThrottle(flight.Throttle.ClimbCommands());
        }
        else if (data.Agl >= 1500 && data.ClimbDetent) flight.ClimbDetentCommanded = true;

        if (_procedureRunner.CurrentStep?.Id == "fo-flaps" && data.Agl >= 1500 && state.FullFlightClimbThrust
            && data.Ias >= Math.Max(flight.V2 + 35, 205) && data.Ias <= 225 && data.VerticalSpeed >= -50
            && now - flight.LastFlapsCommand >= TimeSpan.FromSeconds(8))
        {
            flight.LastFlapsCommand = now;
            ExecuteCommand("flaps clean", fromFullFlight: true);
        }

        var cruiseAltitude = flight.Plan.CruiseAltitudeFeet!.Value;
        var cleared = Math.Min(Volatile.Read(ref flight.ClearedAltitude), cruiseAltitude);
        if (flight.PendingAltitude == 0 && cleared > flight.AppliedAltitude)
        {
            flight.PendingAltitude = cleared;
            flight.Status = $"Setting the cleared climb altitude of {cleared:N0} ft.";
            _ = SetFullFlightClimbAltitudeAsync(flight, cleared);
        }
        if (flight.AltitudeSetBy != default && now > flight.AltitudeSetBy)
        {
            flight.AltitudeSetBy = default;
            if (data.Altitude < flight.AppliedAltitude - 750 && data.VerticalSpeed < 200)
                StopAirborneAutomation(flight, "The A320 did not begin climbing toward the new ATC clearance.");
        }
        if (_fullFlightAirborne != flight) return;

        state.FullFlightCruiseEstablished = data.Autopilot != 0 && data.Nav != 0 && data.AltitudeHold != 0
            && flight.AppliedAltitude >= cruiseAltitude && Math.Abs(data.SelectedAltitude - cruiseAltitude) <= 50
            && Math.Abs(data.Altitude - cruiseAltitude) <= 250 && Math.Abs(data.VerticalSpeed) < 300
            && state.FlapsAtDetent(0) && data.ClimbDetent && (cruiseAltitude < transition || standard);
        state.FullFlightCruiseBelowLightingThreshold = cruiseAltitude < 10000 && state.FullFlightCruiseEstablished;
        state.FullFlightClimbLightsReady |= state.FullFlightCruiseBelowLightingThreshold;
        if (state.FullFlightCruiseEstablished && state.GForce is >= 0.85 and <= 1.15)
            flight.CruiseStableSince ??= now;
        else flight.CruiseStableSince = null;
        state.FullFlightCruiseStable = flight.CruiseStableSince.HasValue && now - flight.CruiseStableSince >= TimeSpan.FromSeconds(15);

        if (_procedureRunner.Definition == A320AirborneFlows.TakeoffAndClimb && _procedureRunner.Status == ProcedureStatus.Completed)
        {
            StartProcedure(A320AirborneFlows.Cruise);
        }
        if (flight.Stage != DepartureStage.Cruise && _procedureRunner.Definition == A320AirborneFlows.Cruise
            && _procedureRunner.Status == ProcedureStatus.Completed)
        {
            flight.CruiseHeading = data.Heading;
            SetDepartureStage(flight, DepartureStage.Cruise, "Flow 8 complete. Monitoring managed cruise.", now);
            AppendDashboardLog($"Full Flight completed Flow 8 at {cruiseAltitude:N0} ft. Managed cruise supervision remains active.");
        }

        if (flight.Stage == DepartureStage.Managed && flight.PendingAltitude == 0 && !flight.ApLostSince.HasValue)
        {
            flight.Status = state.FullFlightCruiseEstablished ? "Verifying stable managed cruise."
                : flight.AppliedAltitude < cruiseAltitude && Math.Abs(data.Altitude - flight.AppliedAltitude) < 250
                    ? $"Holding the cleared altitude of {flight.AppliedAltitude:N0} ft. Waiting for departure ATC."
                    : $"Following the FMGS climb to {flight.AppliedAltitude:N0} ft.";
            if (now - flight.Since > TimeSpan.FromMinutes(40))
                StopAirborneAutomation(flight, $"Managed climb timed out at {_procedureRunner.CurrentStep?.Label ?? "cruise capture"}.");
        }
        else if (flight.Stage == DepartureStage.Cruise)
            MaintainCruise(flight, data, cruiseAltitude, now);
    }

    private void MaintainCruise(FullFlightAirborne flight, A320FlightSensors data, int altitude, DateTime now)
    {
        var deviation = Math.Abs(data.Altitude - altitude);
        if (data.AltitudeHold != 0 && deviation <= 250 && Math.Abs(data.VerticalSpeed) <= 500)
        {
            if (flight.CruiseDeviationSince != default)
            {
                flight.CruiseDeviationSince = default;
                flight.Status = "Monitoring managed cruise.";
                AppendDashboardLog("Full Flight verified cruise altitude hold restored.");
            }
            return;
        }
        if (flight.CruiseDeviationSince == default)
        {
            flight.CruiseDeviationSince = now;
            return;
        }
        var elapsed = now - flight.CruiseDeviationSince;
        if (deviation > 800 || elapsed > TimeSpan.FromSeconds(35))
        {
            StopAirborneAutomation(flight, "The A320 did not restore the cleared cruise altitude.");
            return;
        }
        if (elapsed < TimeSpan.FromSeconds(8) || flight.Status == "Restoring the cleared cruise altitude.") return;
        flight.Status = "Restoring the cleared cruise altitude.";
        if (Math.Abs(data.SelectedAltitude - altitude) > 50)
        {
            flight.PendingAltitude = altitude;
            _ = SetFullFlightClimbAltitudeAsync(flight, altitude);
        }
        else
            SendA320FlightCommand("1 (>L:INI_FCU_ALTITUDE_PUSH_COMMAND)");
    }

    private async Task SetFullFlightClimbAltitudeAsync(FullFlightAirborne flight, int altitude)
    {
        try
        {
            var tablet = A320TabletLoading.FromPlan(flight.Plan)
                ?? throw new InvalidOperationException("The active SimBrief plan is incomplete.");
            await tablet.SetClearedAltitudeAsync(altitude, flight.Cancellation.Token, airborne: true);
            if (_fullFlightAirborne != flight || flight.Stage == DepartureStage.Stopping) return;
            flight.AppliedAltitude = altitude;
            flight.AltitudeSetBy = DateTime.UtcNow.AddSeconds(35);
            SendA320FlightCommand("1 (>L:INI_FCU_ALTITUDE_PUSH_COMMAND)");
            AppendDashboardLog($"Full Flight verified the FCU at the ATC-cleared altitude of {altitude:N0} ft.");
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException or COMException)
        {
            if (_fullFlightAirborne != flight || flight.Stage == DepartureStage.Stopping) return;
            AppLog.Write($"Full Flight FCU altitude: {ex}");
            StopAirborneAutomation(flight, $"Could not verify the cleared climb altitude of {altitude:N0} ft.");
        }
        finally { flight.PendingAltitude = 0; }
    }

    private void MonitorManagedAutopilot(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (data.OnGround != 0)
        {
            StopAirborneAutomation(flight, "Ground contact interrupted airborne Full Flight.");
            return;
        }
        if (data.Autopilot == 0)
        {
            RecoverFullFlightAutopilot(flight, data, now);
            return;
        }
        if (flight.ApLostSince.HasValue)
        {
            NeutralizeFlightAxes();
            flight.ApLostSince = null;
            flight.Status = flight.Stage == DepartureStage.Cruise ? "Monitoring managed cruise." : "Following the FMGS departure.";
            AppendDashboardLog("Full Flight restored AP1 and returned the flight axes to neutral.");
        }
        flight.CruiseHeading = data.Heading;
        if (data.Nav != 0)
        {
            flight.NavLostSince = default;
            return;
        }
        if (flight.NavLostSince == default)
        {
            flight.NavLostSince = now;
            SendA320FlightCommand("1 (>L:INI_FCU_MANAGED_HEADING_BUTTON)");
        }
        else if (now - flight.NavLostSince > TimeSpan.FromSeconds(flight.Stage == DepartureStage.Cruise ? 25 : 45))
            StopAirborneAutomation(flight, "Managed FMGS lateral guidance could not be verified.");
    }

    private void RecoverFullFlightAutopilot(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (!flight.ApLostSince.HasValue)
        {
            flight.ApLostSince = now;
            flight.Status = "AP1 disconnected. Stabilizing the aircraft and attempting recovery.";
            AppendDashboardLog(flight.Status);
        }
        var minimumSpeed = flight.Stage == DepartureStage.Cruise ? 190 : flight.V2 - 3;
        if (now - flight.ApLostSince > TimeSpan.FromSeconds(18) || data.Agl < 600
            || data.Ias < minimumSpeed || data.Ias > 345 || Math.Abs(data.Bank) > 28
            || data.Pitch is < -22 or > 12 || Math.Abs(data.Altitude - flight.AppliedAltitude) > 750 && flight.Stage == DepartureStage.Cruise)
        {
            StopAirborneAutomation(flight, "AP1 recovery exceeded the monitored flight envelope.");
            return;
        }
        var pitch = flight.Stage == DepartureStage.Cruise
            ? TaxiPosition.Clamp(2.5 + (flight.AppliedAltitude - data.Altitude) * 0.014 - data.VerticalSpeed * 0.002, -2, 8)
            : TaxiPosition.Clamp(-data.DirectorPitch, 3, 14);
        var bank = -TaxiPosition.Clamp(TaxiPosition.Turn(data.Heading, flight.CruiseHeading) * 0.6, -12, 12);
        CommandAttitude(data, pitch, bank);
        if (Math.Abs(data.Bank) < 10 && Math.Abs(data.Pitch + pitch) < 6)
            RequestA320Autopilot(flight, now);
    }

    private void RequestA320Autopilot(FullFlightAirborne flight, DateTime now)
    {
        if (now - flight.ApRequested < TimeSpan.FromSeconds(4)) return;
        flight.ApRequested = now;
        SendA320FlightCommand("1 (>L:INI_AP1_BUTTON)");
    }

    private void CommandAttitude(A320FlightSensors data, double pitch, double bank)
    {
        SendA320Elevator(TaxiPosition.Clamp((pitch + data.Pitch) * 0.045, -0.28, 0.48));
        SendFlightAxis(CopilotEvent.FullFlightAileron, TaxiPosition.Clamp((data.Bank - bank) * 0.035, -0.35, 0.35));
    }

    private void NeutralizeFlightAxes()
    {
        SendFlightAxis(CopilotEvent.FullFlightElevator, 0);
        SendFlightAxis(CopilotEvent.FullFlightAileron, 0);
        SendFlightAxis(CopilotEvent.FullFlightRudder, 0);
    }

    private void SendA320FlightCommand(string calculator)
    {
        SendMobiFlightCommand($"MF.SimVars.Set.{calculator}");
        SendMobiFlightCommand("MF.DummyCmd");
    }
}
