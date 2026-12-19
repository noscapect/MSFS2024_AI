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
        if (data.Ap1Engaged && data.OnGround == 0)
        {
            NeutralizeFlightAxes();
            SetDepartureStage(flight, DepartureStage.Managed, "AP1 engaged. Verifying FMGS NAV.", now);
            AppendDashboardLog($"Full Flight verified AP1 engagement at {data.Agl:F0} ft AGL.");
            return;
        }
        if (data.OnGround != 0 || data.Ias < flight.V2 - 18 || Math.Abs(data.Bank) > 30 || data.Pitch is < -24 or > 5
            || now - flight.Since > TimeSpan.FromSeconds(55))
        {
            StopAirborneAutomation(flight, $"Initial climb left the capture envelope before AP1 engaged at {data.Agl:F0} ft AGL and {data.Ias:F0} kt (heading {data.Heading:F1}°, bank {data.Bank:F1}°, pitch {data.Pitch:F1}°, aileron {data.Aileron:F3}).");
            return;
        }
        ControlDepartureThrust(flight, data, now);
        if (CaptureA320Autopilot(flight, now, A320TakeoffTracking.CanCaptureAutopilot(data, flight.V2))) return;

        var targetPitch = data.DirectorPitch is <= -5 and >= -19 ? -data.DirectorPitch : 12.5;
        if (data.Ias < flight.V2) targetPitch = Math.Min(targetPitch, 9);
        var entry = flight.Entry!;
        var position = flight.Facilities.Project(data.Latitude, data.Longitude);
        var targetBank = A320TakeoffTracking.RunwayBankTarget(data.Heading, entry.Course, entry.CrossTrack(position));
        CommandAttitude(flight, data, targetPitch, targetBank, now);
    }

    private void AdvanceManagedDeparture(FullFlightAirborne flight, AircraftState state, DateTime now)
    {
        var data = flight.Sensors;
        state.FullFlightAp1Verified = data.Ap1Engaged;
        state.FullFlightClimbThrust = flight.ClimbDetentVerified;
        var transition = flight.Plan.TransitionAltitudeFeet ?? state.TransitionAltitudeFeet;
        var standard = data.CaptainStandard && data.FirstOfficerStandard;
        state.FullFlightClimbLightsReady = data.Altitude >= 10000;
        if (flight.DescentStarted && !flight.TouchdownVerified) ControlDescentDrag(flight, data, state, now);
        if (!data.Ap1Engaged) return;

        var cap = Volatile.Read(ref flight.AtcSpeedLimit);
        var onApproach = flight.DescentStarted && state.ApproachDistanceToTouchdownNm is >= 0 and <= 30 && data.Agl <= 12000;
        if (!onApproach && cap > 0 && data.Agl >= 1000 && data.FlapsClean
            && (flight.AtcSpeedSelected || data.SelectedSpeed > cap || data.Ias > cap))
        {
            flight.AtcSpeedSelected = true;
            var requested = data.SelectedSpeed is >= 120 and <= 350 ? Math.Min(cap, (int)Math.Round(data.SelectedSpeed)) : cap;
            SetFullFlightArrivalSpeed(flight, data, requested, now);
        }
        else if (flight.AtcSpeedSelected && cap == 0 && !onApproach)
        {
            flight.AtcSpeedSelected = false;
            flight.LastArrivalSpeedTarget = 0;
            SendA320FlightCommand("1 (>L:INI_FCU_MANAGED_SPEED_BUTTON)");
        }
        SetFullFlightAntiIce(flight, now);
        if (!flight.DescentStarted && flight.Stage == DepartureStage.Managed && !state.FullFlightFlapsClean && !state.GearHandleDown
            && state.FlapsAtDetent(1) && data.Agl >= 1500 && data.VerticalSpeed >= -50
            && A320ClimbSpeed.CanRetract(data.Ias, flight.V2, data.FlapLimit)
            && now - flight.LastFlapsCommand >= TimeSpan.FromSeconds(8))
        {
            flight.LastFlapsCommand = now;
            ExecuteCommand("flaps clean", fromFullFlight: true);
        }

        var clearance = Volatile.Read(ref flight.ClearedAltitude);
        if (clearance == null) return;
        var cleared = EffectiveAltitude(flight, clearance);
        if (flight.InterceptAltitude != 0 && Volatile.Read(ref flight.ApproachClearance)?.AltitudeRestricted == true)
            flight.InterceptAltitude = 0;
        var cruiseAltitude = A320TabletLoading.EffectiveCruiseAltitude(flight.Plan.CruiseAltitudeFeet!.Value, cleared);
        if (data.GlideSlopeCaptured == 0 && !flight.LandingGuidanceVerified
            && flight.PendingAltitude == 0 && now >= flight.NextAltitudeRetry && cleared != flight.AppliedAltitude)
        {
            flight.PendingAltitude = cleared;
            if (flight.Stage == DepartureStage.Cruise)
            {
                SetDepartureStage(flight, DepartureStage.Managed, "Following the new ATC clearance.", now);
                flight.CruiseDeviationSince = default;
                flight.CruiseStableSince = null;
            }
            flight.Status = $"Setting the {flight.AltitudeSource(cleared)} altitude of {cleared:N0} ft.";
            if (cleared != clearance.Feet)
                AppendDashboardLog($"Full Flight {flight.AltitudeSource(cleared)} at {flight.Profile.Distance:F1} NM: targeting {cleared} ft, last simulated ATC {clearance.Feet} ft.");
            _ = SetFullFlightClimbAltitudeAsync(flight, cleared);
        }
        if (flight.DescentStarted && (clearance.Descent || flight.InterceptAltitude > 0 || flight.Profile.Target > 0) && flight.PendingAltitude == 0 && cleared == flight.AppliedAltitude
            && data.GlideSlopeCaptured == 0 && !flight.LandingGuidanceVerified && data.Altitude > cleared + 350
            && data.VerticalSpeed > -200 && now >= flight.NextDescentCheck && now >= flight.NextAltitudeRetry)
        {
            flight.NextDescentCheck = now.AddSeconds(12);
            if (Math.Abs(data.SelectedAltitude - cleared) <= 50)
            {
                // A managed STAR may deliberately level off above the FCU limit.
                if (OpenDescentAllowed(flight))
                {
                    SendA320FlightCommand("1 (>L:INI_FCU_ALTITUDE_PULL_COMMAND)");
                    AppendDashboardLog($"Full Flight has not started descending to {cleared:N0} ft. Retrying open descent.");
                }
            }
            else
            {
                flight.PendingAltitude = cleared;
                _ = SetFullFlightClimbAltitudeAsync(flight, cleared);
            }
        }
        if (flight.DescentStarted && flight.PendingAltitude == 0 && cleared == flight.AppliedAltitude
            && flight.VerifiedDescentTarget != cleared && Math.Abs(data.SelectedAltitude - cleared) <= 50
            && (Math.Abs(data.Altitude - cleared) <= 250 || data.Altitude > cleared + 250 && data.VerticalSpeed <= -300))
        {
            flight.VerifiedDescentTarget = cleared;
            AppendDashboardLog($"Full Flight verified {(Math.Abs(data.Altitude - cleared) <= 250 ? "level at" : "descending toward")} {cleared:N0} ft.");
        }
        if (!flight.DescentStarted && flight.AltitudeSetBy != default && now > flight.AltitudeSetBy)
        {
            flight.AltitudeSetBy = default;
            var altitudeError = flight.AppliedAltitude - data.Altitude;
            if (Math.Abs(altitudeError) > 750 && Math.Sign(altitudeError) * data.VerticalSpeed < 200)
                StopAirborneAutomation(flight, "The A320 did not begin moving toward the new ATC-cleared altitude.");
        }
        if (_fullFlightAirborne != flight) return;

        state.FullFlightCruiseEstablished = !flight.DescentStarted && data.Ap1Engaged && data.ManagedHeading
            && flight.AppliedAltitude == cruiseAltitude && data.HoldsSelectedAltitude(cruiseAltitude, 300)
            && state.FullFlightFlapsClean && (cruiseAltitude < transition || standard);
        state.FullFlightCruiseBelowLightingThreshold = cruiseAltitude < 10000 && state.FullFlightCruiseEstablished;
        state.FullFlightClimbLightsReady |= state.FullFlightCruiseBelowLightingThreshold;
        if (state.FullFlightCruiseEstablished && state.GForce is >= 0.85 and <= 1.15)
            flight.CruiseStableSince ??= now;
        else flight.CruiseStableSince = null;
        state.FullFlightCruiseStable = flight.CruiseStableSince.HasValue && now - flight.CruiseStableSince >= TimeSpan.FromSeconds(15);

        if (!flight.DescentStarted && _procedureRunner.Definition == A320AirborneFlows.TakeoffAndClimb && _procedureRunner.Status == ProcedureStatus.Completed)
        {
            StartProcedure(A320AirborneFlows.Cruise);
        }
        if (flight.Stage != DepartureStage.Cruise && state.FullFlightCruiseStable
            && (_procedureRunner.Definition == A320AirborneFlows.Cruise && _procedureRunner.Status == ProcedureStatus.Completed
                || flight.ResumedInFlight && _completedProcedureIds.Contains(A320ProcedureLibrary.Cruise.Id)))
        {
            flight.CruiseHeading = data.Heading;
            SetDepartureStage(flight, DepartureStage.Cruise, "Flow 8 complete. Monitoring managed cruise.", now);
            AppendDashboardLog($"Full Flight completed Flow 8 at {cruiseAltitude:N0} ft. Managed cruise supervision remains active.");
        }

        if (flight.Stage == DepartureStage.Managed && flight.PendingAltitude == 0 && !flight.ApLostSince.HasValue)
        {
            flight.Status = flight.DescentStarted ? $"Following the arrival at the selected {flight.AppliedAltitude:N0} ft."
                : flight.LimitingClimbSpeed ? "Managing speed until the flaps and slats are retracted."
                : !flight.ManagedNavVerified ? "AP1 engaged. Verifying FMGS NAV."
                : state.FullFlightCruiseEstablished ? "Verifying stable managed cruise."
                : flight.AppliedAltitude < cruiseAltitude && Math.Abs(data.Altitude - flight.AppliedAltitude) < 250
                    ? $"Holding the cleared altitude of {flight.AppliedAltitude:N0} ft. Waiting for departure ATC."
                    : $"Following the FMGS climb to {flight.AppliedAltitude:N0} ft.";
            if (!flight.DescentStarted && now - flight.Since > TimeSpan.FromMinutes(40))
                StopAirborneAutomation(flight, $"Managed climb timed out at {_procedureRunner.CurrentStep?.Label ?? "cruise capture"}.");
        }
        else if (flight.Stage == DepartureStage.Cruise)
            MaintainCruise(flight, data, cruiseAltitude, now);
    }

    private async Task ResumeFullFlightAirborneAtcAsync(FullFlightAirborne flight)
    {
        try
        {
            var tablet = A320TabletLoading.FromPlan(flight.Plan)
                ?? throw new InvalidOperationException("The saved SimBrief plan is incomplete.");
            var token = flight.Cancellation.Token;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var identity = await tablet.ReadTaxiControllerIdentityAsync(timeout.Token, airborne: true);
            if (_fullFlightAirborne != flight) return;
            flight.ClearedAltitude = new A320TabletLoading.AltitudeClearance(flight.AppliedAltitude);
            var authority = new A320TabletLoading.TakeoffAuthority(identity, flight.Plan.OriginRunway, flight.AppliedAltitude);
            AppendDashboardLog($"Full Flight resumed with AP1 and managed heading at the selected {flight.AppliedAltitude:N0} ft.");
            await tablet.MonitorAirborneAtcAsync(authority, altitude => Volatile.Write(ref flight.ClearedAltitude, altitude),
                line => Volatile.Write(ref flight.AtcError, $"ATC issued an instruction outside Full Flight: {line}"), token,
                schipholVorCleared: flight.Plan.DestinationIcao == "EHAM" ? () => Volatile.Write(ref flight.SchipholVorCleared, true) : null,
                arrivalQnhReported: qnh => Volatile.Write(ref flight.ArrivalAtcQnh, qnh),
                arrivalCleared: clearance => ApplyArrivalClearance(flight, clearance),
                resume: true, resumingDescent: flight.DescentStarted,
                speedLimit: speed => Volatile.Write(ref flight.AtcSpeedLimit, speed));
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException)
        {
            if (_fullFlightAirborne != flight) return;
            AppLog.Write($"Full Flight airborne ATC resume: {ex}");
            StopAirborneAutomation(flight, "Could not reconnect to built-in ATC in flight.");
        }
    }

    private void VerifyFullFlightBarometers(FullFlightAirborne flight, AircraftState state, DateTime now)
    {
        if (flight.Sensors.OnGround != 0) return;
        if (flight.DescentStarted)
        {
            SetFullFlightArrivalBarometers(flight, state, now);
            return;
        }
        var transition = flight.Plan.TransitionAltitudeFeet ?? state.TransitionAltitudeFeet;
        if (flight.Sensors.Altitude < transition) return;
        if (flight.Sensors.CaptainStandard && flight.Sensors.FirstOfficerStandard)
        {
            if (!flight.BarometersVerified && flight.LastBaroCommand != default)
                AppendDashboardLog($"Full Flight verified both barometers in STD above {transition:N0} ft.");
            flight.BarometersVerified = true;
            return;
        }
        flight.BarometersVerified = false;
        if (now - flight.LastBaroCommand < TimeSpan.FromSeconds(6)) return;
        flight.LastBaroCommand = now;
        if (!flight.Sensors.CaptainStandard) SendInputEventPulse(14254533716581065758UL);
        if (!flight.Sensors.FirstOfficerStandard) SendInputEventPulse(7493266465968892513UL);
    }

    private static int ArrivalTransitionAltitude(FullFlightAirborne flight, AircraftState state) =>
        flight.Plan.DestinationTransitionAltitudeFeet ?? state.TransitionAltitudeFeet;

    private static bool IsResumedArrival(FullFlightAirborne flight, AircraftState state) =>
        flight.ResumedInFlight && state.ApproachDistanceToTouchdownNm is >= 0 and <= 45
        && flight.Sensors.Altitude <= flight.Plan.CruiseAltitudeFeet.GetValueOrDefault() - 1000
        && (flight.Sensors.VerticalSpeed < -250 || flight.Sensors.SelectedAltitude <=
            (flight.Plan.DestinationTransitionLevelFeet ?? ArrivalTransitionAltitude(flight, state)));

    private void SetFullFlightArrivalBarometers(FullFlightAirborne flight, AircraftState state, DateTime now)
    {
        var level = flight.Plan.DestinationTransitionLevelFeet ?? ArrivalTransitionAltitude(flight, state);
        // The FCU can hold the transition level with a small positive altitude error.
        flight.ArrivalBaroTransitionReached |= A320AirborneFlows.ReachArrivalQnh(level,
            flight.Sensors.Altitude, flight.Sensors.SelectedAltitude,
            Volatile.Read(ref flight.ApproachClearance) != null || Volatile.Read(ref flight.LandingClearance) != null,
            state.ApproachDistanceToTouchdownNm);
        if (!flight.ArrivalBaroTransitionReached) return;
        var qnh = Volatile.Read(ref flight.ArrivalAtcQnh);
        if (qnh == 0) qnh = flight.ArrivalMetarQnh;
        if (qnh == 0 && (state.ApproachDistanceToTouchdownNm is not (>= 0 and <= 30)
            || !A320ParkedDeparture.TryGetDepartureQnh(state, out qnh))) return;

        var captainSet = A320ParkedDeparture.QnhVerified(state.CaptainAltimeterHpa, flight.Sensors.CaptainStandard, qnh);
        var firstOfficerSet = A320ParkedDeparture.QnhVerified(state.FirstOfficerAltimeterHpa, flight.Sensors.FirstOfficerStandard, qnh);
        if (captainSet && firstOfficerSet)
        {
            if (flight.VerifiedArrivalQnh != qnh)
                AppendDashboardLog($"Full Flight verified arrival QNH {qnh} hPa on both barometers.");
            flight.VerifiedArrivalQnh = qnh;
            return;
        }
        if (now - flight.LastBaroCommand < TimeSpan.FromSeconds(6)) return;
        flight.LastBaroCommand = now;
        if (flight.Sensors.CaptainStandard || flight.Sensors.FirstOfficerStandard)
        {
            if (flight.Sensors.CaptainStandard) SendInputEventPulse(10580266766214260807UL);
            if (flight.Sensors.FirstOfficerStandard) SendInputEventPulse(3529555828385965624UL);
            AppLog.Write($"Full Flight requesting QNH mode for {qnh} hPa. Captain/FO modes {flight.Sensors.CaptainBaroMode}/{flight.Sensors.FirstOfficerBaroMode}.");
            return;
        }
        if (!captainSet) SetFullFlightAltimeter(1, qnh);
        if (!firstOfficerSet) SetFullFlightAltimeter(2, qnh);
    }

    private void SuperviseManagedSpeed(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        var monitor = flight.SpeedSupervisor;
        var action = monitor.Update(data, now, flight.AtcSpeedSelected, flight.LimitingClimbSpeed);
        if (action == A320SpeedSupervisor.Action.ManagedSpeed)
            SendA320FlightCommand("1 (>L:INI_FCU_MANAGED_SPEED_BUTTON)");
        else if (action == A320SpeedSupervisor.Action.EngageThrust)
        {
            AppendDashboardLog($"Full Flight commanded A/THR engagement (attempt {monitor.ThrustEngagementAttempts}). Waiting for an active readback with both levers in CLB.");
            SendInputEventPulse(999117852875246051UL); // AIRLINER_FCU_SEL_ATHR
        }
        if (monitor.ThrustEngagementVerified)
            AppendDashboardLog("Full Flight verified A/THR active with both thrust levers in CLB.");
        if (monitor.Report || action != A320SpeedSupervisor.Action.None)
            AppendDashboardLog($"Full Flight speed: {action}, managed dot/dashes {data.SpeedDot}/{data.SpeedDashed}, native AT/light {data.NativeAtOn}/{data.NativeAthrLight}, generic A/THR active/armed {data.AutoThrottleActive}/{data.AutoThrottleArmed}, CLB {data.ClimbDetent}, IAS {data.Ias:F0}, target {data.SelectedSpeed:F0}, thrust protection {monitor.Limiting}.");
    }

    private void ControlDepartureThrust(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (flight.SpeedSupervisor.Limiting)
        {
            flight.ClimbDetentVerified = false;
            if (now - flight.LastClimbCommand >= TimeSpan.FromSeconds(1))
            {
                flight.LastClimbCommand = now;
                SendFlightThrottle(flight.Throttle.StabilizingCommands(0.55));
            }
            return;
        }
        var protect = !data.FlapsClean && data.Agl >= 350 && data.VerticalSpeed >= -200
            && A320ClimbSpeed.NeedsProtection(data.Ias, flight.V2, data.FlapLimit, flight.LimitingClimbSpeed);
        if (protect && !flight.LimitingClimbSpeed)
        {
            AppendDashboardLog($"Full Flight limiting thrust at {data.Ias:F0} kt. Flap handle {data.FlapHandle:F2}, slats {data.LeftSlat:F3}/{data.RightSlat:F3}, flaps {data.LeftFlap:F3}/{data.RightFlap:F3}.");
            flight.ClimbDetentCommanded = true;
            flight.LastClimbCommand = default;
        }
        flight.LimitingClimbSpeed = protect;
        if (protect)
        {
            flight.ClimbDetentVerified = false;
            if (now - flight.LastClimbCommand < TimeSpan.FromMilliseconds(250)) return;
            flight.LastClimbCommand = now;
            SendFlightThrottle(flight.Throttle.StabilizingCommands(A320ClimbSpeed.LimitedThrust(data.Ias, flight.V2, data.FlapLimit)));
            return;
        }
        // The roll command leaves the levers in TOGA. After liftoff, leave
        // that position alone until the climb schedule or an earlier CLB selection.
        if (flight.ClimbDetentCommanded || data.ClimbDetent || data.Agl >= 1500)
        {
            flight.ClimbDetentCommanded = true;
            if (data.ClimbDetent)
            {
                if (!flight.ClimbDetentVerified) AppendDashboardLog("Full Flight verified both thrust levers in CLB.");
                flight.ClimbDetentVerified = true;
            }
            else
            {
                flight.ClimbDetentVerified = false;
                if (now - flight.LastClimbCommand >= TimeSpan.FromSeconds(2))
                {
                    flight.LastClimbCommand = now;
                    SendFlightThrottle(flight.Throttle.ClimbCommands());
                }
            }
        }
    }

    private void MaintainCruise(FullFlightAirborne flight, A320FlightSensors data, int altitude, DateTime now)
    {
        var deviation = Math.Abs(data.Altitude - altitude);
        if (data.HoldsSelectedAltitude(altitude, 500))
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
        if (elapsed < TimeSpan.FromSeconds(8) || flight.Status == "Restoring the cleared cruise altitude."
            || flight.PendingAltitude != 0 || now < flight.NextAltitudeRetry) return;
        flight.Status = "Restoring the cleared cruise altitude.";
        if (Math.Abs(data.SelectedAltitude - altitude) > 50)
        {
            flight.PendingAltitude = altitude;
            _ = SetFullFlightClimbAltitudeAsync(flight, altitude);
        }
        else SendA320FlightCommand("1 (>L:INI_FCU_ALTITUDE_PUSH_COMMAND)");
    }

    private static bool OpenDescentAllowed(FullFlightAirborne flight) =>
        A320AirborneFlows.UseOpenDescent(flight.Sensors.ManagedHeading, flight.Sensors.GlideSlopeCaptured != 0,
            Volatile.Read(ref flight.ClearedAltitude)?.Descent == true,
            Volatile.Read(ref flight.ArrivalVector) != null, flight.InterceptAltitude > 0,
            Volatile.Read(ref flight.ApproachClearance)?.AltitudeRestricted == true);

    private static int EffectiveAltitude(FullFlightAirborne flight, A320TabletLoading.AltitudeClearance? clearance)
    {
        if (clearance == null) return 0;
        var approach = Volatile.Read(ref flight.ApproachClearance);
        if (clearance.Descent && (Volatile.Read(ref flight.ArrivalVector) != null || approach == null))
            return clearance.Feet;
        return flight.Profile.Resolve(clearance.Feet, approach?.AltitudeRestricted == true, flight.InterceptAltitude);
    }

    private async Task SetFullFlightClimbAltitudeAsync(FullFlightAirborne flight, int altitude)
    {
        try
        {
            var tablet = A320TabletLoading.FromPlan(flight.Plan, verifiedSayIntentionsIfr: HasVerifiedSayIntentionsIfr(flight))
                ?? throw new InvalidOperationException("The active SimBrief plan is incomplete.");
            if (altitude % 1000 != 0)
            {
                // The A320 mode command is a pulse, not the desired scale value.
                if (flight.Sensors.AltitudeThousands == 1)
                {
                    SendA320FlightCommand("1 (>L:INI_FCU_ALTITUDE_MODE_COMMAND)");
                    await Task.Delay(500, flight.Cancellation.Token);
                    if (_fullFlightAirborne != flight || flight.Stage is DepartureStage.Stopping or DepartureStage.GoAround
                        || EffectiveAltitude(flight, Volatile.Read(ref flight.ClearedAltitude)) != altitude || flight.Sensors.GlideSlopeCaptured != 0) return;
                }
                SendFullFlightIndexedTarget(CopilotEvent.FullFlightSetAltitude, (uint)altitude, 1);
            }
            if (flight.ArrivalIlsTune is { IsCompleted: false } tuning)
            {
                await Task.WhenAny(tuning);
                if (_fullFlightAirborne != flight || flight.Stage is DepartureStage.Stopping or DepartureStage.GoAround
                    || EffectiveAltitude(flight, Volatile.Read(ref flight.ClearedAltitude)) != altitude || flight.Sensors.GlideSlopeCaptured != 0) return;
            }
            bool StillCleared() => flight.Stage is not (DepartureStage.Stopping or DepartureStage.GoAround)
                && flight.Sensors.GlideSlopeCaptured == 0 && !flight.LandingGuidanceVerified
                && EffectiveAltitude(flight, Volatile.Read(ref flight.ClearedAltitude)) == altitude;
            await tablet.SetClearedAltitudeAsync(altitude, flight.Cancellation.Token, StillCleared);
            if (!StillCleared()) return;
            if (_fullFlightAirborne != flight || flight.Stage is DepartureStage.Stopping or DepartureStage.GoAround) return;
            if (flight.Sensors.GlideSlopeCaptured == 0 && !flight.LandingGuidanceVerified
                && EffectiveAltitude(flight, Volatile.Read(ref flight.ClearedAltitude)) == altitude)
                SendA320FlightCommand(OpenDescentAllowed(flight) && altitude < flight.Sensors.Altitude - 250
                    ? "1 (>L:INI_FCU_ALTITUDE_PULL_COMMAND)" : "1 (>L:INI_FCU_ALTITUDE_PUSH_COMMAND)");
            if (flight.AppliedAltitude != altitude) flight.VerifiedDescentTarget = 0;
            flight.AppliedAltitude = altitude;
            flight.AltitudeSetBy = DateTime.UtcNow.AddSeconds(35);
            flight.NextDescentCheck = DateTime.UtcNow.AddSeconds(12);
            AppendDashboardLog($"Full Flight verified the FCU at the {flight.AltitudeSource(altitude)} altitude of {altitude:N0} ft.");
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException or COMException)
        {
            if (_fullFlightAirborne != flight || flight.Stage == DepartureStage.Stopping) return;
            AppLog.Write($"Full Flight FCU target {altitude}, selected {flight.Sensors.SelectedAltitude:F0}, thousands {flight.Sensors.AltitudeThousands}: {ex}");
            flight.NextAltitudeRetry = DateTime.UtcNow.AddSeconds(5);
            flight.Status = $"Retrying FCU verification for the cleared altitude of {altitude:N0} ft.";
        }
        finally { flight.PendingAltitude = 0; }
    }

    private void ControlDescentDrag(FullFlightAirborne flight, A320FlightSensors data, AircraftState state, DateTime now)
    {
        var extend = flight.Profile.Target > 0 && !state.GearHandleDown &&
            A320ArrivalProfile.UseDrag(flight.Profile.HeightError, flight.DragOwned, data, state.GroundSpoilersArmed);
        if (!extend && !flight.DragOwned) return;
        if (!extend && data.SpoilerHandle <= 0.02)
        {
            flight.DragOwned = flight.DragRetracting = false;
            return;
        }
        if (extend && data.SpoilerHandle > 0.02) return;
        if (now < flight.NextDragCommand && (extend || flight.DragRetracting)) return;
        flight.DragOwned = true;
        flight.DragRetracting = !extend;
        flight.NextDragCommand = now.AddSeconds(3);
        SendA320FlightCommand(extend ? "4096 (>K:SPOILERS_SET)" : "0 (>K:SPOILERS_SET)");
        AppLog.Write($"Full Flight descent speedbrake {(extend ? "25%" : "retract")}, profile error {flight.Profile.HeightError:F0} ft, handle {data.SpoilerHandle:P0}.");
    }

    private void MonitorManagedAutopilot(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (data.OnGround != 0)
        {
            StopAirborneAutomation(flight, "Ground contact interrupted airborne Full Flight.");
            return;
        }
        if (!flight.DescentStarted && (!flight.ResumedInFlight || data.Ap1Engaged && data.Agl >= 1500))
            ControlDepartureThrust(flight, data, now);
        if (!data.Ap1Engaged)
        {
            if (flight.ResumedInFlight)
            {
                StopAirborneAutomation(flight, "AP1 disconnected after the airborne resume.");
                return;
            }
            flight.ManagedNavVerified = false;
            RecoverFullFlightAutopilot(flight, data, now);
            return;
        }
        if (flight.ApLostSince.HasValue)
        {
            NeutralizeFlightAxes();
            flight.NeutralAxesSince = default;
            flight.ApLostSince = null;
            flight.Status = flight.Stage == DepartureStage.Cruise ? "Monitoring managed cruise." : "AP1 engaged. Verifying FMGS NAV.";
            AppendDashboardLog("Full Flight restored AP1 and returned the flight axes to neutral.");
        }
        flight.CruiseHeading = data.Heading;
        if (flight.DescentStarted && (flight.ArrivalHeading.HasValue || data.ApproachArmed || data.LocalizerCaptured != 0
            || Volatile.Read(ref flight.ArrivalVector) != null))
        {
            flight.NavLostSince = default;
            flight.GuardingSchipholVor = false;
            return;
        }
        if (flight.Plan.DestinationIcao == "EHAM" && !Volatile.Read(ref flight.SchipholVorCleared)
            && (string.Equals(data.NextWaypoint?.Trim(), "SPL", StringComparison.OrdinalIgnoreCase)
                || flight.GuardingSchipholVor && string.IsNullOrWhiteSpace(data.NextWaypoint)))
        {
            if (!flight.GuardingSchipholVor)
                AppendDashboardLog("Full Flight detected SPL as the next FMGS waypoint without an ATC instruction. Selecting heading to avoid the leg.");
            flight.GuardingSchipholVor = true;
            flight.Status = data.ManagedHeading ? "Leaving managed NAV to avoid an uncleared SPL leg."
                : "Holding selected heading. Waiting for an ATC clearance or a new FMGS waypoint.";
            flight.ManagedNavVerified = false;
            flight.NavLostSince = default;
            if (data.ManagedHeading && now - flight.LastSchipholVorHeadingPull >= TimeSpan.FromSeconds(2))
            {
                flight.LastSchipholVorHeadingPull = now;
                SendA320FlightCommand("1 (>L:INI_FCU_SELECTED_HEADING_BUTTON)");
            }
            return;
        }
        flight.GuardingSchipholVor = false;
        if (data.ManagedHeading)
        {
            if (!flight.ManagedNavVerified)
                AppendDashboardLog($"Full Flight verified AP1 and managed heading for departure {flight.Plan.SidIdentifier}.");
            flight.ManagedNavVerified = true;
            flight.NavLostSince = default;
            return;
        }
        flight.ManagedNavVerified = false;
        if (flight.NavLostSince == default)
        {
            flight.NavLostSince = now;
            SendA320FlightCommand("1 (>L:INI_FCU_MANAGED_HEADING_BUTTON)");
        }
        else if (flight.DescentStarted && Volatile.Read(ref flight.ApproachClearance)?.Runway == flight.Plan.DestinationRunway)
        {
            if (now - flight.NavLostSince < TimeSpan.FromSeconds(5)) return;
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
        if (!CaptureA320Autopilot(flight, now, Math.Abs(data.Bank) < 10 && Math.Abs(data.Pitch + pitch) < 6))
            CommandAttitude(flight, data, pitch, bank, now);
    }

    private bool CaptureA320Autopilot(FullFlightAirborne flight, DateTime now, bool ready)
    {
        // Let the neutral sidestick input reach the aircraft before sending the AP1 pulse.
        if (now - flight.ApRequested < TimeSpan.FromSeconds(1)) return true;
        if (!ready || now - flight.ApRequested < TimeSpan.FromSeconds(3))
        {
            flight.NeutralAxesSince = default;
            return false;
        }
        NeutralizeFlightAxes();
        if (flight.NeutralAxesSince == default) flight.NeutralAxesSince = now;
        if (now - flight.NeutralAxesSince >= TimeSpan.FromMilliseconds(250))
        {
            flight.NeutralAxesSince = default;
            flight.ApRequested = now;
            SendA320FlightCommand("1 (>L:INI_AP1_BUTTON)");
            AppendDashboardLog($"Full Flight requested AP1 with neutral sidestick at {flight.Sensors.Agl:F0} ft AGL.");
        }
        return true;
    }

    private void CommandAttitude(FullFlightAirborne flight, A320FlightSensors data, double pitch, double bank, DateTime now)
    {
        var seconds = (now - flight.LastAttitudeSample).TotalSeconds;
        flight.BankRate = seconds is > 0 and < 0.5 ? flight.BankRate * 0.75 + (data.Bank - flight.LastBank) / seconds * 0.25 : 0;
        flight.LastAttitudeSample = now;
        flight.LastBank = data.Bank;
        SendA320Elevator(TaxiPosition.Clamp((pitch + data.Pitch) * 0.045, -0.28, 0.48));
        SendFlightAxis(CopilotEvent.FullFlightAileron, A320TakeoffTracking.AileronAxisDemand(
            data.Bank, bank, flight.BankRate, flight.AileronPolarity));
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

    private void SendFullFlightIndexedTarget(CopilotEvent command, uint value, uint slot) =>
        Connection!.TransmitClientEvent_EX1(Microsoft.FlightSimulator.SimConnect.SimConnect.SIMCONNECT_OBJECT_ID_USER,
            command, Priority.Highest, Microsoft.FlightSimulator.SimConnect.SIMCONNECT_EVENT_FLAG.GROUPID_IS_PRIORITY,
            value, slot, 0, 0, 0);
}
