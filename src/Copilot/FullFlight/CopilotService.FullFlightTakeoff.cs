using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using Microsoft.FlightSimulator.SimConnect;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.Diagnostics;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Procedures;
using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot;

internal sealed partial class CopilotService
{
    private enum DepartureStage { Holding, Lineup, CheckingAxes, Stabilizing, Roll, InitialClimb, Managed, Cruise, Stopping }

    private sealed class FullFlightAirborne(ImportedFlightPlan plan, A320TaxiThrottle throttle, A320TaxiFacilities facilities)
    {
        public readonly ImportedFlightPlan Plan = plan;
        public readonly A320TaxiThrottle Throttle = throttle;
        public readonly A320TaxiFacilities Facilities = facilities;
        public readonly CancellationTokenSource Cancellation = new();
        public A320FlightSensors Sensors;
        public DepartureStage Stage;
        public DateTime Since = DateTime.UtcNow;
        public DateTime LastFrame, LastControl, LastIceCommand, LastClimbCommand, LastBaroCommand, LastFlapsCommand;
        public string Status = "Verifying the holding point and takeoff performance.";
        public string? AtcError, StopReason;
        public TaxiPosition? VerifiedHold;
        public A320RunwayEntry? Entry;
        public int? IntersectionTakeoffMeters;
        public Task<string>? IntersectionPerformance;
        public bool TakeoffPerformanceVerified;
        public A320TaxiController? LineupController;
        public A320TabletLoading.TakeoffAuthority? Authority;
        public bool RequestedClearance, ControlsOwned, ClimbDetentCommanded, TakeoffCommitted;
        public bool RotationStarted, BarometersVerified;
        public DateTime NeutralAxesSince;
        public double V1, Vr, V2, RollStart, CruiseHeading;
        public bool UsingRollRudder;
        public bool LimitingClimbSpeed, ClimbDetentVerified;
        public int AxisCheckStep, AileronPolarity;
        public bool ManagedNavVerified;
        public DateTime AxisCheckCommanded, LastAttitudeSample;
        public double LastBank, BankRate;
        public double LastRollHeading, LastCrossTrack, RollYawRate, RollLateralSpeed;
        public DateTime LastRollSample;
        public DateTime? LineupPowerSince, ApLostSince, CruiseStableSince;
        public int ClearedAltitude, AppliedAltitude, PendingAltitude;
        public DateTime AltitudeSetBy, ApRequested, NavLostSince, CruiseDeviationSince, NextAltitudeRetry;
    }

    private FullFlightAirborne? _fullFlightAirborne;
    private SimConnect? _airborneRegistration;

    private bool CanStartFullFlightTakeoff(AircraftState state, DateTime now) =>
        CanOwnTaxi(state) && state.GsxDepartureState is not (4 or 5) && state.ParkingBrakeSet
        && Math.Abs(state.GroundSpeedKnots) <= 0.5 && state.AtcClearedIfr && !state.SayIntentionsAtcActive
        && _completedProcedureIds.Contains(A320ProcedureLibrary.AfterStartAndTaxi.Id)
        && !_completedProcedureIds.Contains(A320ProcedureLibrary.TakeoffAndClimb.Id)
        && _procedureSession.ActiveFlightPlan is { } plan
        && FullFlightSession.PlanBlocker(plan, state, now) == null && A320NativeSimBrief.MatchesTabletAirports(state, plan);

    private void BeginFullFlightTakeoff(ImportedFlightPlan plan, A320TaxiFacilities? verifiedFacilities = null,
        TaxiPosition? verifiedHold = null)
    {
        if (Connection is not { } connection || _state is not { } state || !CanStartFullFlightTakeoff(state, DateTime.UtcNow))
        {
            _fullFlight.Stop("Full Flight needs a completed taxi, a stationary A320 and current MSFS IFR clearance at the holding point.");
            AppendDashboardLog(_fullFlight.Activity);
            return;
        }
        var throttle = A320TaxiThrottle.Load();
        if (throttle == null || !throttle.CalibratedForTakeoff)
        {
            _fullFlight.Stop("The A320 CLB and TOGA detents could not be verified in the throttle calibration.");
            AppendDashboardLog(_fullFlight.Activity);
            return;
        }
        var flight = new FullFlightAirborne(plan, throttle, verifiedFacilities ?? new A320TaxiFacilities()) { VerifiedHold = verifiedHold };
        _fullFlightAirborne = flight;
        _fullFlight.AcceptPlan(plan);
        _fullFlight.Stop(flight.Status);
        try
        {
            EnsureFullFlightGroundControls(connection);
            if (!ReferenceEquals(_airborneRegistration, connection))
            {
                A320FlightSensors.Register(connection);
                connection.MapClientEventToSimEvent(CopilotEvent.FullFlightElevator, "AXIS_ELEVATOR_SET");
                connection.MapClientEventToSimEvent(CopilotEvent.FullFlightAileron, "AXIS_AILERONS_SET");
                connection.MapClientEventToSimEvent(CopilotEvent.FullFlightRudder, "AXIS_RUDDER_SET");
                connection.MapClientEventToSimEvent(CopilotEvent.FullFlightEngine1AntiIce, "ANTI_ICE_SET_ENG1");
                connection.MapClientEventToSimEvent(CopilotEvent.FullFlightEngine2AntiIce, "ANTI_ICE_SET_ENG2");
                _airborneRegistration = connection;
            }
            if (verifiedFacilities == null) flight.Facilities.Request(connection, plan.OriginIcao);
            A320FlightSensors.SetUpdates(connection, true);
            AppendDashboardLog($"Full Flight is verifying the hold for runway {plan.OriginRunway} before Flow 6.");
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight takeoff registration: {ex}");
            EndFullFlightAirborne("Could not register the A320 flight controls. Control returned.", abort: true);
        }
    }

    private void AdvanceFullFlightAirborne(AircraftState state, DateTime now)
    {
        if (_fullFlightAirborne is not { } flight) return;
        try { AdvanceOwnedDeparture(flight, state, now); }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight cockpit command: {ex}");
            StopAirborneAutomation(flight, "An A320 cockpit command failed.");
        }
    }

    private void AdvanceOwnedDeparture(FullFlightAirborne flight, AircraftState state, DateTime now)
    {
        var data = flight.Sensors;
        if (!state.IsA320NeoV2 || state.SayIntentionsAtcActive || !state.RequiredDoorsClosed
            || !state.Engine1Running || !state.Engine2Running
            || _procedureRunner.Status == ProcedureStatus.Failed)
        {
            StopAirborneAutomation(flight, "Aircraft or procedure conditions changed.");
            return;
        }
        if (flight.Stage == DepartureStage.Stopping || flight.LastFrame == default) return;
        if (Volatile.Read(ref flight.AtcError) is { } atcError)
        {
            StopAirborneAutomation(flight, atcError);
            return;
        }

        if (flight.Stage == DepartureStage.Holding)
        {
            if (!CanOwnTaxi(state) || !state.AtcClearedIfr || data.ParkingBrake == 0 || data.GroundSpeed > 0.5 || !data.Idle)
            {
                StopAirborneAutomation(flight, "Takeoff preparation requires the parking brake set, idle thrust and IFR clearance.");
                return;
            }
            if (now - flight.Since > TimeSpan.FromMinutes(5))
            {
                StopAirborneAutomation(flight, $"Takeoff preparation timed out at {_procedureRunner.CurrentStep?.Label ?? "holding-point verification"}.");
                return;
            }
            if (!flight.Facilities.Received || (!data.ValidPerformance && flight.IntersectionPerformance == null) || !state.FlapsAtDetent(1)
                || !state.GroundSpoilersArmed || !state.GearHandleDown || !data.WarningsClear) return;
            if (flight.Entry == null)
            {
                flight.Entry = flight.VerifiedHold == null && _completedProcedureIds.Contains(A320ProcedureLibrary.BeforeTakeoff.Id)
                    ? flight.Facilities.VerifyRunwayLineup(data, flight.Plan.OriginRunway) : null;
                flight.Entry ??= flight.Facilities.PlanRunwayEntry(data, flight.Plan.OriginRunway, flight.VerifiedHold);
                if (flight.Entry == null)
                {
                    StopAirborneAutomation(flight, "Could not verify a connected entry to the assigned runway with enough pavement remaining.");
                    return;
                }
            }
            if (!flight.TakeoffPerformanceVerified)
            {
                var entry = flight.Entry;
                var lineup = entry.Route?.Legs.Last().End ?? flight.Facilities.Project(data.Latitude, data.Longitude);
                var published = data.RunwayLength * 0.3048;
                var remaining = entry.RemainingMeters(lineup, published);
                if (remaining < Math.Max(A320RunwayEntry.MinimumTakeoffMeters, published - 280))
                {
                    var available = (int)(Math.Floor((remaining - 15) / 10) * 10);
                    if (available < A320RunwayEntry.MinimumTakeoffMeters)
                    {
                        StopAirborneAutomation(flight, $"Only {remaining:F0} m of runway remains from this lineup.");
                        return;
                    }
                    SetFullFlightAntiIce(flight, now);
                    if (!data.IceProtectionSet) return;
                    flight.Status = $"Calculating takeoff performance for {available:N0} m of runway.";
                    if (flight.IntersectionPerformance == null)
                    {
                        var tablet = A320TabletLoading.FromPlan(flight.Plan);
                        if (tablet == null)
                        {
                            StopAirborneAutomation(flight, "The SimBrief data required for takeoff calculation is missing.");
                            return;
                        }
                        flight.IntersectionTakeoffMeters = available;
                        flight.IntersectionPerformance = tablet.ConfigureIntersectionTakeoffAsync(flight.Plan, available,
                            flight.Cancellation.Token);
                    }
                    if (!flight.IntersectionPerformance.IsCompleted) return;
                    if (flight.IntersectionPerformance.Status != TaskStatus.RanToCompletion)
                    {
                        var reason = flight.IntersectionPerformance.Exception?.GetBaseException().Message;
                        StopAirborneAutomation(flight, reason ?? "The shorter-runway takeoff calculation timed out.");
                        return;
                    }
                    if (!data.ValidPerformance) return;
                    AppendDashboardLog($"Full Flight verified {flight.IntersectionPerformance.Result} using {flight.IntersectionTakeoffMeters:N0} m of runway.");
                }
                flight.TakeoffPerformanceVerified = true;
                flight.V1 = data.V1;
                flight.Vr = data.Vr;
                flight.V2 = data.V2;
                if (flight.Entry.Route != null)
                {
                    state.BeforeTakeoffHoldEligible = true;
                    state.FullFlightTakeoffBriefed = true;
                    StartProcedure(A320AirborneFlows.BeforeTakeoff);
                }
                AppendDashboardLog($"Full Flight verified runway {flight.Plan.OriginRunway} entry and FMGS V1/VR/V2 {data.V1:F0}/{data.Vr:F0}/{data.V2:F0}.");
            }
            if (flight.Entry.Route != null) state.BeforeTakeoffHoldEligible = true;
            state.FullFlightTakeoffBriefed = true;
            state.FullFlightAntiIceSet = data.IceProtectionSet;
            state.TakeoffClearanceReceived = flight.Authority != null;
            var step = _procedureRunner.CurrentStep?.Id;
            if (flight.Entry.Route == null)
            {
                SetFullFlightAntiIce(flight, now);
                var beforeTakeoffReady = state.TcasAltitudeReportingOn == true && state.TcasMode is >= 1.9 and <= 2.1
                    && state.NoseLightSelectorPosition is >= -0.1 and <= 0.1
                    && state.LeftLandingLightSelectorPosition is >= -0.1 and <= 0.1
                    && state.RightLandingLightSelectorPosition is >= -0.1 and <= 0.1
                    && state.RunwayTurnoffLightsOn && state.FullFlightAntiIceSet;
                if (!beforeTakeoffReady)
                {
                    flight.Status = "Verifying the existing before-takeoff configuration for the runway retry.";
                    return;
                }
                if (flight.Authority == null)
                {
                    RequestFullFlightTakeoffClearance(flight);
                    return;
                }
                StartProcedure(A320AirborneFlows.TakeoffAndClimb);
                BeginRunwayStabilization(flight, data, now);
                return;
            }
            if (step == "fo-engine-anti-ice") SetFullFlightAntiIce(flight, now);
            if (step == "fo-takeoff-clearance") RequestFullFlightTakeoffClearance(flight);
            if (_procedureRunner.Definition == A320AirborneFlows.BeforeTakeoff && _procedureRunner.Status == ProcedureStatus.Completed)
            {
                if (flight.Authority == null || !data.IceProtectionSet || !data.ValidPerformance
                    || data.V1 != flight.V1 || data.Vr != flight.Vr || data.V2 != flight.V2)
                {
                    StopAirborneAutomation(flight, "Takeoff clearance or configuration changed before runway entry.");
                    return;
                }
                flight.LineupController = new A320TaxiController(flight.Entry.Route, runwayEntry: true);
                SetDepartureStage(flight, DepartureStage.Lineup, $"Lining up on runway {flight.Plan.OriginRunway}.", now);
                StartProcedure(A320AirborneFlows.TakeoffAndClimb);
            }
            else if (flight.Authority != null || !flight.RequestedClearance)
                flight.Status = _procedureRunner.CurrentStep?.Label ?? "Completing the before-takeoff flow.";
            return;
        }

        state.TakeoffV1SpeedKnots = (int)flight.V1;
        state.TakeoffRotateSpeedKnots = (int)flight.Vr;
        state.TakeoffV2SpeedKnots = (int)flight.V2;
        state.FullFlightV1Reached = flight.TakeoffCommitted;
        state.FullFlightRotationStarted = flight.RotationStarted;
        if (flight.Stage is DepartureStage.InitialClimb or DepartureStage.Managed or DepartureStage.Cruise)
        {
            VerifyFullFlightBarometers(flight, state, now);
            state.FullFlightFlapsClean = data.FlapsClean && state.FlapsAtDetent(0);
            AdvanceManagedDeparture(flight, state, now);
        }
    }

    private void RequestFullFlightTakeoffClearance(FullFlightAirborne flight)
    {
        if (flight.RequestedClearance) return;
        flight.RequestedClearance = true;
        flight.Status = $"Verifying MSFS Tower takeoff clearance for runway {flight.Plan.OriginRunway}.";
        _ = GetFullFlightTakeoffClearanceAsync(flight);
    }

    private void BeginRunwayStabilization(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        var entry = flight.Entry!;
        var position = flight.Facilities.Project(data.Latitude, data.Longitude);
        var crossTrack = entry.CrossTrack(position);
        var headingError = TaxiPosition.Turn(data.Heading, entry.Course);
        var published = data.RunwayLength * 0.3048;
        var available = flight.IntersectionTakeoffMeters ?? Math.Max(A320RunwayEntry.MinimumTakeoffMeters, published - 280);
        var remaining = flight.IntersectionTakeoffMeters.HasValue ? entry.RemainingMeters(position, published)
            : entry.Runway.Length - entry.Along(position);
        if (!A320TakeoffTracking.Aligned(crossTrack, headingError) || remaining < available)
        {
            StopAirborneAutomation(flight, $"Runway lineup did not verify (offset {crossTrack:F1} m, heading error {headingError:F1}°, {remaining:F0} m remaining, {available:F0} m required).");
            return;
        }
        flight.ControlsOwned = true;
        flight.RollStart = entry.Along(position);
        AppendDashboardLog($"Full Flight verified runway {flight.Plan.OriginRunway} lineup {flight.RollStart:F0} m from threshold, offset {crossTrack:F1} m, heading error {headingError:F1}°.");
        SetDepartureStage(flight, DepartureStage.CheckingAxes, "Verifying rudder and aileron response with the brakes held.", now);
    }

    private async Task GetFullFlightTakeoffClearanceAsync(FullFlightAirborne flight)
    {
        try
        {
            var tablet = A320TabletLoading.FromPlan(flight.Plan)
                ?? throw new InvalidOperationException("The active SimBrief plan is incomplete.");
            var token = flight.Cancellation.Token;
            var clearance = await tablet.RequestTakeoffAsync(flight.Plan.OriginRunway, token);
            if (_fullFlightAirborne != flight || flight.Stage != DepartureStage.Holding) return;
            if (Math.Abs(flight.Sensors.SelectedAltitude - clearance.InitialAltitude) > 50)
                await tablet.SetClearedAltitudeAsync(clearance.InitialAltitude, token);
            if (_fullFlightAirborne != flight || flight.Stage != DepartureStage.Holding) return;
            flight.Authority = clearance;
            flight.ClearedAltitude = flight.AppliedAltitude = clearance.InitialAltitude;
            _takeoffClearanceReceived = true;
            AppendDashboardLog($"Full Flight verified takeoff clearance for runway {clearance.Runway} and initial altitude {clearance.InitialAltitude:N0} ft.");
            await tablet.MonitorClimbAtcAsync(clearance,
                altitude => Volatile.Write(ref flight.ClearedAltitude, altitude),
                instruction => Volatile.Write(ref flight.AtcError, $"ATC issued an instruction outside Full Flight's managed departure: {instruction}"),
                token);
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException or IOException or InvalidOperationException)
        {
            if (_fullFlightAirborne != flight || flight.Stage == DepartureStage.Stopping) return;
            AppLog.Write($"Full Flight departure ATC: {ex}");
            StopAirborneAutomation(flight, ex is InvalidOperationException ? ex.Message : "Could not verify MSFS Tower or departure ATC.");
        }
    }

    private void SetFullFlightAntiIce(FullFlightAirborne flight, DateTime now)
    {
        var data = flight.Sensors;
        if (data.IceProtectionSet || now - flight.LastIceCommand < TimeSpan.FromSeconds(4)) return;
        flight.LastIceCommand = now;
        var newState = data.IceProtectionRequired ? 1u : 0u;
        if ((data.Engine1AntiIce != 0) != data.IceProtectionRequired)
            SendFullFlightPushbackEvent(CopilotEvent.FullFlightEngine1AntiIce, newState);
        if ((data.Engine2AntiIce != 0) != data.IceProtectionRequired)
            SendFullFlightPushbackEvent(CopilotEvent.FullFlightEngine2AntiIce, newState);
    }

    private void OnFullFlightAirborneSensors(A320FlightSensors data, DateTime now)
    {
        if (_fullFlightAirborne is not { } flight) return;
        flight.LastFrame = now;
        flight.Sensors = data;
        if (now - flight.LastControl < TimeSpan.FromMilliseconds(50)) return;
        flight.LastControl = now;
        try
        {
            if (flight.Stage == DepartureStage.Holding) return;
            if (flight.Stage == DepartureStage.Stopping)
            {
                StopOnRunway(flight, data, now);
                return;
            }
            if (!data.ValidFlightParameters || !data.WarningsClear)
            {
                StopAirborneAutomation(flight, "An aircraft warning or invalid flight telemetry interrupted Full Flight.");
                return;
            }
            if (flight.Stage is DepartureStage.Lineup or DepartureStage.CheckingAxes or DepartureStage.Stabilizing or DepartureStage.Roll)
                DriveFullFlightTakeoff(flight, data, now);
            else if (flight.Stage == DepartureStage.InitialClimb)
                FlyInitialClimb(flight, data, now);
            else
                MonitorManagedAutopilot(flight, data, now);
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight flight control: {ex}");
            EndFullFlightAirborne("A simulator flight-control command failed. Control returned.", abort: true);
        }
    }

    private void DriveFullFlightTakeoff(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        var entry = flight.Entry!;
        var position = flight.Facilities.Project(data.Latitude, data.Longitude);
        var elapsed = (now - flight.Since).TotalSeconds;
        var headingError = TaxiPosition.Turn(data.Heading, entry.Course);
        var crossTrack = entry.CrossTrack(position);
        if (data.OnGround == 0)
        {
            if (flight.Stage != DepartureStage.Roll || data.Ias < flight.Vr - 3)
            {
                EndFullFlightAirborne("Unexpected liftoff before rotation. Control returned.", abort: true);
                return;
            }
            SendTaxiGroundControls(0, 0);
            SendFlightAxis(CopilotEvent.FullFlightRudder, 0);
            flight.TakeoffCommitted = true;
            flight.RotationStarted = true;
            AppendDashboardLog($"Full Flight verified liftoff at {data.Ias:F1} kt IAS (VR {flight.Vr:F0} kt).");
            SetDepartureStage(flight, DepartureStage.InitialClimb, "Flying the initial climb and verifying AP1.", now);
            return;
        }
        if (flight.Stage == DepartureStage.Lineup)
        {
            if (elapsed > 210 || flight.Authority == null || !data.TaxiThrust || data.GroundSpeed > 10)
            {
                StopAirborneAutomation(flight, "Could not complete runway lineup within its control limits.");
                return;
            }
            flight.ControlsOwned = true;
            if (data.ParkingBrake != 0)
            {
                SendTaxiGroundControls(0, 1);
                if (data.Idle) SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake);
                return;
            }
            var steering = flight.LineupController!.Update(position, data.Heading, data.GroundSpeed, data.GroundSpeed, now);
            if (steering.Error != null)
            {
                StopAirborneAutomation(flight, steering.Error);
                return;
            }
            SendTaxiGroundControls(steering.Steering, steering.Brake);
            var demand = steering.Brake == 0 && data.LeftBrake < 0.1 && data.RightBrake < 0.1
                && (steering.Throttle > 0 || data.GroundSpeed < 0.35);
            if (demand) flight.LineupPowerSince ??= now;
            else flight.LineupPowerSince = null;
            var ramp = flight.LineupPowerSince.HasValue ? (now - flight.LineupPowerSince.Value).TotalSeconds / 4 : 0;
            var power = demand ? A320TaxiThrottle.MaximumTaxiDemand * Math.Min(1, ramp) : 0;
            SendFlightThrottle(flight.Throttle.Commands(power));
            if (steering.AtHold && data.Idle)
                BeginRunwayStabilization(flight, data, now);
            return;
        }

        if (flight.Stage == DepartureStage.CheckingAxes)
        {
            VerifyFullFlightLateralControls(flight, data, now);
            return;
        }

        if (flight.Stage == DepartureStage.Stabilizing)
        {
            SendTaxiGroundControls(0, 1);
            if (elapsed > 16 || data.GroundSpeed > 0.5 || !A320TakeoffTracking.Aligned(crossTrack, headingError)
                || !data.IceProtectionSet)
            {
                StopAirborneAutomation(flight, "Engine stabilization or takeoff configuration did not verify.");
                return;
            }
            if (data.LeftBrake < 0.5 || data.RightBrake < 0.5) return;
            SendFlightThrottle(flight.Throttle.StabilizingCommands(Math.Min(0.6, 0.20 + elapsed * 0.035)));
            if (Math.Min(data.N1First, data.N1Second) >= 38 && Math.Abs(data.N1First - data.N1Second) <= 5)
            {
                if (data.ParkingBrake != 0) SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake);
                else SetDepartureStage(flight, DepartureStage.Roll, $"Taking off on runway {flight.Plan.OriginRunway}.", now);
            }
            return;
        }

        var distance = entry.Along(position) - flight.RollStart;
        flight.TakeoffCommitted |= data.Ias >= flight.V1;
        if (flight.LastRollSample != default && now - flight.LastRollSample < TimeSpan.FromSeconds(0.5))
        {
            var sampleSeconds = (now - flight.LastRollSample).TotalSeconds;
            flight.RollYawRate = flight.RollYawRate * 0.7
                + TaxiPosition.Turn(flight.LastRollHeading, data.Heading) / sampleSeconds * 0.3;
            flight.RollLateralSpeed = flight.RollLateralSpeed * 0.7 + (crossTrack - flight.LastCrossTrack) / sampleSeconds * 0.3;
        }
        flight.LastRollSample = now;
        flight.LastRollHeading = data.Heading;
        flight.LastCrossTrack = crossTrack;
        var tracking = A320TakeoffTracking.Update(crossTrack, headingError, flight.RollYawRate, flight.RollLateralSpeed,
            data.GroundSpeed, entry.Runway.Width, flight.TakeoffCommitted, flight.UsingRollRudder);
        if (tracking.Rejection != null)
        {
            StopAirborneAutomation(flight, $"{tracking.Rejection} {data.Ias:F0} kt, offset {crossTrack:F1} m, heading error {headingError:F1}°, yaw {flight.RollYawRate:F1}°/s, rudder readback {data.Rudder:F3} (surface {data.RudderDeflection:F3} rad).");
            return;
        }
        if (elapsed > 65 || Math.Abs(crossTrack) > entry.Runway.Width / 2 - 7
            || Math.Abs(headingError) > 14 || entry.Runway.Length - entry.Along(position) < 225
            || data.ParkingBrake != 0)
        {
            StopAirborneAutomation(flight, $"Runway roll outside limits at {data.Ias:F0} kt, {distance:F0} m into the roll, offset {crossTrack:F1} m, heading error {headingError:F1}°, parking brake {(data.ParkingBrake != 0 ? "set" : "released")}.");
            return;
        }
        // The calibrated TOGA axis commands the detent. The generic lever percentage is
        // an engine-simulation value, so verify the resulting N1 and forward acceleration.
        if (elapsed > 12 && !data.TakeoffThrustVerified(elapsed))
        {
            StopAirborneAutomation(flight, $"Takeoff thrust or acceleration did not verify at {data.Ias:F0} kt IAS and {data.GroundSpeed:F0} kt groundspeed after {elapsed:F1} s (N1 {data.N1First:F1}/{data.N1Second:F1}%, lever readback {data.Throttle1:F1}/{data.Throttle2:F1}%).");
            return;
        }
        SendTaxiBrakes(0);
        if (tracking.UseRudder)
        {
            if (!flight.UsingRollRudder)
            {
                flight.UsingRollRudder = true;
                SendFullFlightPushbackEvent(CopilotEvent.TaxiSteering, 0);
                AppendDashboardLog($"Full Flight transferred runway steering to rudder at {data.GroundSpeed:F0} kt groundspeed.");
            }
            SendFlightAxis(CopilotEvent.FullFlightRudder, A320TakeoffTracking.RudderAxisDemand(tracking.Demand));
        }
        else
            SendFullFlightPushbackEvent(CopilotEvent.TaxiSteering, unchecked((uint)A320TaxiController.SteeringAxis(tracking.Demand)));
        if (data.LeftBrake > 0.1 || data.RightBrake > 0.1)
        {
            if (elapsed > 4) StopAirborneAutomation(flight, "Toe brakes did not release for the takeoff roll.");
            return;
        }
        SendFlightThrottle(flight.Throttle.TakeoffCommands());
        if (!flight.RotationStarted && data.Ias >= flight.Vr)
        {
            flight.RotationStarted = true;
            AppendDashboardLog($"Full Flight started rotation at {data.Ias:F1} kt IAS.");
        }
        SendA320Elevator(A320TakeoffTracking.RotationDemand(flight.RotationStarted, data.Pitch));
    }

    private void VerifyFullFlightLateralControls(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        SendTaxiBrakes(1);
        if (!data.Idle || data.GroundSpeed > 0.5 || now - flight.Since > TimeSpan.FromSeconds(9))
        {
            StopAirborneAutomation(flight, $"Lateral control check failed at idle (step {flight.AxisCheckStep + 1}, rudder {data.Rudder:F3}/{data.RudderDeflection:F3} rad, aileron {data.Aileron:F3}).");
            return;
        }
        if (data.LeftBrake < 0.5 || data.RightBrake < 0.5)
        {
            NeutralizeFlightAxes();
            flight.AxisCheckCommanded = default;
            return;
        }

        var step = flight.AxisCheckStep;
        var aileronCheck = step >= 3;
        var axis = aileronCheck ? CopilotEvent.FullFlightAileron : CopilotEvent.FullFlightRudder;
        var direction = step switch { 0 or 4 => -1, 1 or 3 => 1, _ => 0 };
        if (flight.AxisCheckCommanded != default && now - flight.AxisCheckCommanded >= TimeSpan.FromMilliseconds(250))
        {
            var response = A320TakeoffTracking.PositiveAileronResponse(data.Aileron);
            var verified = step switch
            {
                3 => response != 0,
                4 => response == -flight.AileronPolarity,
                5 => Math.Abs(data.Aileron) < 0.035,
                _ => A320TakeoffTracking.RudderVerified(direction, data.Rudder, data.RudderDeflection)
            };
            if (verified)
            {
                if (step == 3) flight.AileronPolarity = response;
                if (step == 5)
                {
                    AppendDashboardLog($"Full Flight verified both directions and neutral for rudder and aileron with brakes held. Aileron polarity {flight.AileronPolarity:+0;-0}.");
                    SetDepartureStage(flight, DepartureStage.Stabilizing, "Holding brakes while both engines stabilize.", now);
                }
                else
                {
                    flight.AxisCheckStep++;
                    flight.AxisCheckCommanded = default;
                }
                return;
            }
        }
        if (flight.AxisCheckCommanded == default) flight.AxisCheckCommanded = now;
        var demand = direction * 0.20;
        SendFlightAxis(axis, aileronCheck ? demand : A320TakeoffTracking.RudderAxisDemand(demand));
    }

    private static void SetDepartureStage(FullFlightAirborne flight, DepartureStage stage, string status, DateTime now)
    {
        flight.Stage = stage;
        flight.Since = now;
        flight.Status = status;
    }

    private void SendFlightAxis(CopilotEvent command, double demand) =>
        SendFullFlightPushbackEvent(command, unchecked((uint)(int)Math.Round(16383 * TaxiPosition.Clamp(demand, -1, 1))));

    private void SendA320Elevator(double noseUp) =>
        SendFlightAxis(CopilotEvent.FullFlightElevator, A320TakeoffTracking.ElevatorAxisDemand(noseUp));

    private void SendFlightThrottle((int First, int Second) command)
    {
        SendFullFlightPushbackEvent(CopilotEvent.TaxiThrottle1, unchecked((uint)command.First));
        SendFullFlightPushbackEvent(CopilotEvent.TaxiThrottle2, unchecked((uint)command.Second));
    }

    private void StopAirborneAutomation(FullFlightAirborne flight, string reason)
    {
        if (flight.Stage == DepartureStage.Stopping) return;
        if (flight.LastFrame == default || flight.Sensors.OnGround == 0 || !flight.ControlsOwned || flight.TakeoffCommitted)
        {
            EndFullFlightAirborne(reason + " Control returned.", abort: true);
            return;
        }
        flight.StopReason = reason;
        SetDepartureStage(flight, DepartureStage.Stopping, reason + " Stopping the aircraft.", DateTime.UtcNow);
    }

    private void StopOnRunway(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (data.OnGround == 0 || now - flight.Since > TimeSpan.FromSeconds(35))
        {
            EndFullFlightAirborne(flight.StopReason + " Stop unverified. Control returned.", abort: true);
            return;
        }
        SendFlightThrottle(flight.Throttle.Commands(0));
        SendFlightAxis(CopilotEvent.FullFlightElevator, 0);
        SendFlightAxis(CopilotEvent.FullFlightRudder, 0);
        SendTaxiGroundControls(0, 1);
        if (data.GroundSpeed > 0.5) return;
        if (data.ParkingBrake == 0) SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake, 1);
        else if (data.Idle) EndFullFlightAirborne(flight.StopReason + " Aircraft stopped. Control returned.", abort: true);
    }

    private void EndFullFlightAirborne(string activity, bool abort)
    {
        if (_fullFlightAirborne is not { } flight) return;
        _fullFlightAirborne = null;
        flight.Cancellation.Cancel();
        flight.Cancellation.Dispose();
        try
        {
            if (Connection != null && ReferenceEquals(_airborneRegistration, Connection))
            {
                if (flight.ControlsOwned)
                {
                    SendFlightAxis(CopilotEvent.FullFlightElevator, 0);
                    SendFlightAxis(CopilotEvent.FullFlightAileron, 0);
                    SendFlightAxis(CopilotEvent.FullFlightRudder, 0);
                    SendTaxiGroundControls(0, 0);
                }
                A320FlightSensors.SetUpdates(Connection, false);
            }
        }
        catch (COMException ex) { AppLog.Write($"Could not release Full Flight controls: {ex}"); }
        _automation.DiscardQueuedCommands();
        _pendingAircraftVerifications.Reset();
        if (abort && A320AirborneFlows.RegularFlow(_procedureRunner.Definition) is { } regular && IsProcedureActive(_procedureRunner.Status))
            _procedureRunner.RestorePaused(regular, _procedureRunner.CurrentStepIndex);
        _fullFlight.Stop(activity);
        AppendDashboardLog(activity);
        UpdateDashboard();
    }
}
