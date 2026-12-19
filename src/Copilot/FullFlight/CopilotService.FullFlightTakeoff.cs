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
    private enum DepartureStage { Holding, Lineup, CheckingAxes, Stabilizing, Roll, InitialClimb, Rejoining, Managed, Cruise, GoAround, Stopping }

    private sealed class FullFlightAirborne(ImportedFlightPlan plan, A320TaxiThrottle throttle, A320TaxiFacilities facilities)
    {
        public readonly ImportedFlightPlan Plan = plan;
        public readonly A320ArrivalProfile Profile = new(plan);
        public readonly A320SpeedSupervisor SpeedSupervisor = new();
        public readonly A320IlsTracking IlsTracking = new();
        public int? ArrivalHeading;
        public DateTime NextHeadingDial, NextHeadingReport, HeadingRequested, NextHeadingPull;
        public bool UsingFinalHeading, DragOwned, DragRetracting, ReportedConflict, ReachedCruise;
        public DateTime NextDragCommand, VectorDivergingSince;
        public double VectorStartDistance;
        public string AltitudeSource(int target) => target == InterceptAltitude ? "ILS intercept"
            : target == Volatile.Read(ref ClearedAltitude)?.Feet ? "ATC-cleared" : "planned descent";
        public readonly A320TaxiThrottle Throttle = throttle;
        public readonly A320TaxiFacilities Facilities = facilities;
        public readonly CancellationTokenSource Cancellation = new();
        public A320FlightSensors Sensors;
        public DepartureStage Stage;
        public DateTime Since = DateTime.UtcNow;
        public bool WaitingForFrames;
        public DateTime LastFrame, LastControl, LastIceCommand, LastClimbCommand, LastBaroCommand, LastFlapsCommand;
        public string Status = "Verifying the holding point and takeoff performance.";
        public string? AtcError, StopReason;
        public TaxiPosition? VerifiedHold;
        public A320RunwayEntry? Entry;
        public int? IntersectionTakeoffMeters;
        public Task<A320TabletLoading.TakeoffPerformance>? HoldingTakeoffPerformance;
        public A320TabletLoading.TakeoffPerformance? TakeoffPerformance;
        public bool TakeoffPerformanceVerified, TakeoffDetentVerified;
        public A320TaxiController? LineupController;
        public A320TabletLoading.TakeoffAuthority? Authority;
        public string? SayIntentionsSession;
        public bool RequestedSayIntentionsLanding;
        public bool RequestedClearance, ControlsOwned, ClimbDetentCommanded, TakeoffCommitted;
        public bool RotationStarted, BarometersVerified;
        public bool ResumedInFlight;
        public DateTime NeutralAxesSince;
        public bool AntiIceDemand;
        public DateTime? WaitingForIce;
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
        public A320TabletLoading.AltitudeClearance? ClearedAltitude;
        public int AppliedAltitude, PendingAltitude, AtcSpeedLimit;
        public bool AtcSpeedSelected;
        public int InterceptAltitude;
        public DateTime NextDescentCheck;
        public bool DescentStarted;
        public bool ArrivalBaroTransitionReached;
        public int ArrivalAtcQnh, ArrivalMetarQnh, VerifiedArrivalQnh;
        public A320TabletLoading.ArrivalClearance? ApproachClearance, LandingClearance, ArrivalVector;
        public Task<A320TabletLoading.ArrivalIls>? ArrivalIlsLookup;
        public A320TabletLoading.ArrivalIls? ArrivalIls;
        public Task? ArrivalIlsTune;
        public Task<(int Qnh, string Summary)>? DestinationEntry;
        public bool DestinationSubmitted;
        public DateTime NextDestinationEntry;
        public CancellationTokenSource? DestinationCancellation;
        public DateTime NextLsCommand, NextRadioFallback;
        public DateTime NextIlsLookup, NextIlsTune, LastApproachSpeed, LastArrivalVector, NextSecondAutopilot;
        public int LastArrivalSpeedTarget;
        public DateTime NextApproachAttempt;
        public int ApproachAttempts;
        public bool LandingGuidanceVerified, TouchdownVerified, ApproachCommanded, ArrivalRadioVerified;
        public bool ApproachArmedVerified, SecondAutopilotVerified;
        public int VerifiedDescentTarget;
        public A320TabletLoading.ArrivalClearance? TrackedArrivalVector;
        public DateTime ArrivalVectorReceived, NextApproachDisarm;
        public bool ArrivalVectorTakesPriority, ArrivalVectorClearedToJoin;
        public readonly FullFlightGroundArrival GroundArrival = new();
        public double GoAroundStartAltitude;
        public bool GoAroundClimbVerified;
        public bool SchipholVorCleared, GuardingSchipholVor;
        public DateTime LastSchipholVorHeadingPull;
        public DateTime AltitudeSetBy, ApRequested, NavLostSince, CruiseDeviationSince, NextAltitudeRetry;
    }

    private FullFlightAirborne? _fullFlightAirborne;
    private SimConnect? _airborneRegistration;

    private bool CanStartFullFlightTakeoff(AircraftState state, DateTime now) =>
        CanOwnTaxi(state) && state.GsxDepartureState is not (4 or 5) && state.ParkingBrakeSet
        && Math.Abs(state.GroundSpeedKnots) <= 0.5 && HasFullFlightIfr(state)
        && _completedProcedureIds.Contains(A320ProcedureLibrary.AfterStartAndTaxi.Id)
        && !_completedProcedureIds.Contains(A320ProcedureLibrary.TakeoffAndClimb.Id)
        && _procedureSession.ActiveFlightPlan is { } plan
        && FullFlightSession.PlanBlocker(plan, state, now) == null && A320NativeSimBrief.MatchesTabletAirports(state, plan);

    // Opt in for one restart only, tied to the exact saved OFP import.
    private string? _restartImport = Environment.GetEnvironmentVariable("COPILOT_RESUME_IMPORT_UTC");
    private readonly DateTime _restartDeadline = DateTime.UtcNow.AddMinutes(2);
    private int _savedArrivalStep;

    private void TryResumeAirborneRestart(AircraftState state, DateTime now)
    {
        if (_restartImport == null || now > _restartDeadline || _fullFlightAirborne != null
            || _procedureSession.ActiveFlightPlan is not { } plan
            || plan.ImportedUtc.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) != _restartImport
            || !CanResumeFullFlightAirborne(state, now) || FullFlightStartBlocker(now) != null) return;
        _restartImport = null;
        BeginFullFlightAirborneResume(plan);
    }

    private bool CanResumeFullFlightAirborne(AircraftState state, DateTime now) =>
        state.IsA320NeoV2 && !state.OnGround && state.Engine1Running && state.Engine2Running
        && HasFullFlightIfr(state) && state.FlapsAtDetent(0)
        && _completedProcedureIds.Contains(A320ProcedureLibrary.BeforeTakeoff.Id)
        && _procedureSession.ActiveFlightPlan is { CruiseAltitudeFeet: > 0, GeneratedUtc: { } generated } plan
        && generated >= now.AddHours(-24) && A320NativeSimBrief.MatchesTabletAirports(state, plan);

    private void BeginFullFlightAirborneResume(ImportedFlightPlan plan)
    {
        if (Connection is not { } connection || _state is not { } state || !CanResumeFullFlightAirborne(state, DateTime.UtcNow)) return;
        var throttle = A320TaxiThrottle.Load();
        if (throttle == null || !throttle.CalibratedForTakeoff)
        {
            _fullFlight.Stop("The A320 throttle calibration could not be verified.");
            return;
        }
        var flight = new FullFlightAirborne(plan, throttle, new A320TaxiFacilities())
        {
            Stage = DepartureStage.Rejoining, ResumedInFlight = true,
            Status = "Verifying AP1 and the live flight before resuming."
        };
        _fullFlightAirborne = flight;
        _fullFlight.AcceptPlan(plan);
        _fullFlight.Stop(flight.Status);
        try { RegisterFullFlightAirborne(connection); }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight airborne resume registration: {ex}");
            EndFullFlightAirborne("Could not register the A320 flight controls. Control returned.", abort: true);
        }
    }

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
        var flight = new FullFlightAirborne(plan, throttle, verifiedFacilities ?? new A320TaxiFacilities())
        {
            VerifiedHold = verifiedHold,
            TakeoffPerformance = _fullFlightDeparturePerformance is { } departure && ReferenceEquals(departure.Plan, plan)
                ? departure.Performance : null
        };
        _fullFlightAirborne = flight;
        _fullFlight.AcceptPlan(plan);
        _fullFlight.Stop(flight.Status);
        try
        {
            RegisterFullFlightAirborne(connection);
            if (verifiedFacilities == null) flight.Facilities.Request(connection, plan.OriginIcao);
            AppendDashboardLog($"Full Flight is verifying the hold for runway {plan.OriginRunway} before Flow 6.");
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight takeoff registration: {ex}");
            EndFullFlightAirborne("Could not register the A320 flight controls. Control returned.", abort: true);
        }
    }

    private void RegisterFullFlightAirborne(SimConnect connection)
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
            connection.MapClientEventToSimEvent(CopilotEvent.FullFlightSetAltitude, "AP_ALT_VAR_SET_ENGLISH");
            connection.MapClientEventToSimEvent(CopilotEvent.FullFlightSetSpeed, "AP_SPD_VAR_SET");
            _airborneRegistration = connection;
        }
        A320FlightSensors.SetUpdates(connection, true);
    }

    private void AdvanceFullFlightAirborne(AircraftState state, DateTime now)
    {
        if (_fullFlightAirborne is not { } flight) return;
        if (flight.LastFrame != default && now - flight.LastFrame > FullFlightTelemetryTimeout) return;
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
        if (flight.TouchdownVerified)
        {
            AdvanceFullFlightGroundArrival(flight, state, now);
            return;
        }
        if (!state.IsA320NeoV2 || !state.RequiredDoorsClosed
            || flight.SayIntentionsSession is { } session && _sayIntentionsRuntime.Flight?.SessionKey != session
            || !state.Engine1Running || !state.Engine2Running
            || _procedureRunner.Status == ProcedureStatus.Failed)
        {
            StopAirborneAutomation(flight, "Aircraft or procedure conditions changed.");
            return;
        }
        if (flight.Stage is DepartureStage.Stopping or DepartureStage.GoAround) return;
        if (flight.Stage == DepartureStage.Rejoining)
        {
            if (flight.LastFrame == default && now - flight.Since <= TimeSpan.FromSeconds(8)) return;
            if (flight.LastFrame == default || !HasFullFlightIfr(state) || !data.CanResumeManagedFlight)
            {
                StopAirborneAutomation(flight, "Airborne resume requires live AP1, managed heading, clean flaps and IFR clearance.");
                return;
            }
            flight.AppliedAltitude = (int)Math.Round(data.SelectedAltitude);
            flight.DestinationSubmitted = _completedProcedureIds.Contains(A320ProcedureLibrary.DescentPreparation.Id);
            flight.DescentStarted = flight.DestinationSubmitted || data.VerticalSpeed < -300 && data.Altitude - data.SelectedAltitude > 250;
            flight.CruiseHeading = data.Heading;
            flight.ClimbDetentVerified = data.ClimbDetent;
            flight.V1 = data.V1;
            flight.Vr = data.Vr;
            flight.V2 = data.V2;
            flight.SayIntentionsSession = state.SayIntentionsAtcActive ? _sayIntentionsRuntime.Flight?.SessionKey : null;
            SetDepartureStage(flight, DepartureStage.Managed, flight.SayIntentionsSession == null
                ? "Reconnecting to built-in ATC." : "Monitoring SayIntentions ATC.", now);
            if (flight.DestinationSubmitted)
            {
                _procedureRunner.Restore(A320AirborneFlows.ApproachAndLanding, _savedArrivalStep, state);
                _savedArrivalStep = 0;
            }
            else if (!flight.DescentStarted && !_completedProcedureIds.Contains(A320ProcedureLibrary.Cruise.Id))
                StartProcedure(_completedProcedureIds.Contains(A320ProcedureLibrary.TakeoffAndClimb.Id)
                    ? A320AirborneFlows.Cruise : A320AirborneFlows.TakeoffAndClimb);
            flight.TakeoffCommitted = flight.RotationStarted = true;
            if (flight.SayIntentionsSession == null)
                _ = ResumeFullFlightAirborneAtcAsync(flight);
            else
                flight.ClearedAltitude = new A320TabletLoading.AltitudeClearance(flight.AppliedAltitude, flight.DescentStarted);
            return;
        }
        if (flight.LastFrame == default) return;
        if (Volatile.Read(ref flight.AtcError) is { } atcError)
        {
            if (flight.DescentStarted && !flight.TouchdownVerified && data.OnGround == 0
                && atcError.IndexOf("go around", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                BeginFullFlightGoAround(flight, atcError, now);
                return;
            }
            StopAirborneAutomation(flight, atcError);
            return;
        }

        if (flight.Stage == DepartureStage.Holding)
        {
            if (!CanOwnTaxi(state) || !HasFullFlightIfr(state) || data.ParkingBrake == 0 || data.GroundSpeed > 0.5 || !data.Idle)
            {
                StopAirborneAutomation(flight, "Takeoff preparation requires the parking brake set, idle thrust and IFR clearance.");
                return;
            }
            if (now - flight.Since > TimeSpan.FromMinutes(5))
            {
                StopAirborneAutomation(flight, $"Takeoff preparation timed out at {_procedureRunner.CurrentStep?.Label ?? "holding-point verification"}.");
                return;
            }
            if (!flight.Facilities.Received || data.RunwayLength < 5900 || !state.FlapsAtDetent(1)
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
                int? available = remaining < Math.Max(A320RunwayEntry.MinimumTakeoffMeters, published - 280)
                    ? (int)(Math.Floor((remaining - 15) / 10) * 10) : null;
                if (available < A320RunwayEntry.MinimumTakeoffMeters)
                {
                    StopAirborneAutomation(flight, $"Only {remaining:F0} m of runway remains from this lineup.");
                    return;
                }
                if (available.HasValue || flight.TakeoffPerformance is not { } current || !data.MatchesTakeoffPerformance(current))
                {
                    if (!SetFullFlightAntiIce(flight, now)) return;
                    flight.Status = available.HasValue ? $"Calculating takeoff performance for {available:N0} m of runway."
                        : "Calculating and verifying takeoff performance at the holding point.";
                    if (flight.HoldingTakeoffPerformance == null)
                    {
                        var tablet = A320TabletLoading.FromPlan(flight.Plan,
                            verifiedSayIntentionsIfr: state.SayIntentionsAtcActive && HasFullFlightIfr(state));
                        if (tablet == null)
                        {
                            StopAirborneAutomation(flight, "The SimBrief data required for takeoff calculation is missing.");
                            return;
                        }
                        flight.IntersectionTakeoffMeters = available;
                        flight.HoldingTakeoffPerformance = tablet.ConfigureHoldingTakeoffAsync(flight.Plan, available,
                            flight.Cancellation.Token);
                    }
                    if (!flight.HoldingTakeoffPerformance.IsCompleted) return;
                    if (flight.HoldingTakeoffPerformance.Status != TaskStatus.RanToCompletion)
                    {
                        var reason = flight.HoldingTakeoffPerformance.Exception?.GetBaseException().Message;
                        StopAirborneAutomation(flight, reason ?? "The holding-point takeoff calculation timed out.");
                        return;
                    }
                    flight.TakeoffPerformance = flight.HoldingTakeoffPerformance.Result;
                }
                if (flight.TakeoffPerformance is not { } performance || !data.MatchesTakeoffPerformance(performance)) return;
                if (performance.UsesFlex && !flight.Throttle.CalibratedForFlex)
                {
                    StopAirborneAutomation(flight, "The tablet calculated FLEX, but both FLX/MCT detents could not be verified in the A320 throttle calibration.");
                    return;
                }
                AppendDashboardLog($"Full Flight verified MCDU takeoff performance for runway {flight.Plan.OriginRunway}: {performance.Summary}.");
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
            state.FullFlightAntiIceSet = SetFullFlightAntiIce(flight, now);
            state.TakeoffClearanceReceived = flight.Authority != null;
            var step = _procedureRunner.CurrentStep?.Id;
            if (flight.Entry.Route == null)
            {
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

            if (step == "fo-takeoff-clearance") RequestFullFlightTakeoffClearance(flight);
            if (_procedureRunner.Definition == A320AirborneFlows.BeforeTakeoff && _procedureRunner.Status == ProcedureStatus.Completed)
            {
                if (!state.FullFlightAntiIceSet)
                {
                    flight.Status = "Verifying both engine anti-ice switches before lineup.";
                    return;
                }
                if (flight.Authority == null || flight.TakeoffPerformance is not { } performance
                    || !data.MatchesTakeoffPerformance(performance)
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
            var clearance = Volatile.Read(ref flight.ClearedAltitude);
            flight.DescentStarted |= A320AirborneFlows.CanEnterArrival(
                _completedProcedureIds.Contains(A320ProcedureLibrary.Cruise.Id),
                state.ApproachDistanceToTouchdownNm, data.VerticalSpeed,
                clearance?.Descent == true, Volatile.Read(ref flight.ApproachClearance) != null)
                || IsResumedArrival(flight, state);
            flight.ReachedCruise |= flight.Stage == DepartureStage.Cruise ||
                flight.Stage == DepartureStage.Managed && data.FlapsClean && data.VerticalSpeed <= 250
                    && flight.Plan.CruiseAltitudeFeet is int planned
                    && data.Altitude >= Math.Min(planned, flight.AppliedAltitude > 0 ? flight.AppliedAltitude : planned) - 500
                    && (data.Altitude >= planned - 500 || flight.ResumedInFlight || flight.CruiseStableSince.HasValue);
            var established = flight.ReachedCruise && data.VerticalSpeed <= 250;
            if (flight.Profile.Update(data, flight.ArrivalIls, state.ApproachDistanceToTouchdownNm,
                established, flight.DescentStarted) && !flight.DescentStarted)
            {
                flight.DescentStarted = true;
                AppendDashboardLog($"Full Flight planned descent at {flight.Profile.Distance:F1} NM. SimBrief TOD {flight.Profile.TopOfDescent:F1} NM, ATC {clearance?.Feet} ft, profile {flight.Profile.Target} ft.");
            }
            if (flight.DescentStarted && flight.Stage == DepartureStage.Cruise)
                SetDepartureStage(flight, DepartureStage.Managed, "Following the arrival.", now);
            VerifyFullFlightBarometers(flight, state, now);
            state.FullFlightFlapsClean = data.FlapsClean && state.FlapsAtDetent(0);
            if (!flight.TouchdownVerified) AdvanceManagedDeparture(flight, state, now);
            if (_fullFlightAirborne == flight && flight.DescentStarted) AdvanceFullFlightArrival(flight, state, now);
        }
    }

    private void RequestFullFlightTakeoffClearance(FullFlightAirborne flight)
    {
        if (flight.RequestedClearance) return;
        flight.RequestedClearance = true;
        flight.SayIntentionsSession = _state?.SayIntentionsAtcActive == true ? _sayIntentionsRuntime.Flight?.SessionKey : null;
        flight.Status = $"Verifying {(flight.SayIntentionsSession == null ? "MSFS Tower" : "SayIntentions")} takeoff clearance for runway {flight.Plan.OriginRunway}.";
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
            var tablet = A320TabletLoading.FromPlan(flight.Plan, verifiedSayIntentionsIfr: HasVerifiedSayIntentionsIfr(flight))
                ?? throw new InvalidOperationException("The active SimBrief plan is incomplete.");
            var token = flight.Cancellation.Token;
            var clearance = flight.SayIntentionsSession is { } session
                ? await RequestFullFlightSayIntentionsClearanceAsync(flight.Plan,
                    "Report ready at the departure runway holding point and request takeoff clearance.",
                    text => A320TabletLoading.ReadTakeoffRunway(text) is { } runway
                        ? BuildSayIntentionsTakeoffAuthority(flight, session, runway, A320TabletLoading.ReadClimbAltitude(text)) : null,
                    token, runway => BuildSayIntentionsTakeoffAuthority(flight, session, runway))
                : await tablet.RequestTakeoffAsync(flight.Plan.OriginRunway, token);
            if (_fullFlightAirborne != flight || flight.Stage != DepartureStage.Holding) return;
            if (Math.Abs(flight.Sensors.SelectedAltitude - clearance.InitialAltitude) > 50)
                await tablet.SetClearedAltitudeAsync(clearance.InitialAltitude, token);
            if (_fullFlightAirborne != flight || flight.Stage != DepartureStage.Holding) return;
            flight.Authority = clearance;
            flight.ClearedAltitude = new A320TabletLoading.AltitudeClearance(clearance.InitialAltitude);
            flight.AppliedAltitude = clearance.InitialAltitude;
            _takeoffClearanceReceived = true;
            AppendDashboardLog($"Full Flight verified takeoff clearance for runway {clearance.Runway} and initial altitude {clearance.InitialAltitude:N0} ft.");
            if (flight.SayIntentionsSession != null) return;
            await tablet.MonitorAirborneAtcAsync(clearance,
                altitude => Volatile.Write(ref flight.ClearedAltitude, altitude),
                instruction => Volatile.Write(ref flight.AtcError, $"ATC issued an instruction outside Full Flight's managed departure: {instruction}"),
                token, flight.Plan.DestinationIcao == "EHAM" ? () => Volatile.Write(ref flight.SchipholVorCleared, true) : null,
                qnh => Volatile.Write(ref flight.ArrivalAtcQnh, qnh), arrival => ApplyArrivalClearance(flight, arrival),
                speedLimit: speed => Volatile.Write(ref flight.AtcSpeedLimit, speed));
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException or IOException or InvalidOperationException)
        {
            if (_fullFlightAirborne != flight || flight.Stage == DepartureStage.Stopping) return;
            AppLog.Write($"Full Flight departure ATC: {ex}");
            StopAirborneAutomation(flight, ex is InvalidOperationException ? ex.Message : "Could not verify takeoff clearance from the active ATC provider.");
        }
    }

    private A320TabletLoading.TakeoffAuthority BuildSayIntentionsTakeoffAuthority(
        FullFlightAirborne flight, string session, string runway, int? towerAltitude = null)
    {
        if (!string.Equals(runway, flight.Plan.OriginRunway, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"SayIntentions cleared runway {runway}, but the FMGS is prepared for {flight.Plan.OriginRunway}.");
        var altitude = towerAltitude ?? (_sayIntentionsIfrSession == session ? _sayIntentionsInitialAltitude : null)
            ?? throw new InvalidOperationException("SayIntentions takeoff clearance received without a verified initial climb altitude.");
        return new A320TabletLoading.TakeoffAuthority(session, runway, altitude);
    }

    private bool SetFullFlightAntiIce(FullFlightAirborne flight, DateTime now)
    {
        var data = flight.Sensors;
        // Avoid cycling the switches when the OAT fluctuates around 10 C in rain.
        flight.AntiIceDemand = data.IceProtectionRequired || (flight.AntiIceDemand && data.Oat <= 11
            && (data.InCloud != 0 || ((int)data.Precipitation & 12) != 0));
        var first = (data.Engine1AntiIce != 0) == flight.AntiIceDemand;
        var second = (data.Engine2AntiIce != 0) == flight.AntiIceDemand;
        if (_state is { } state) state.FullFlightAntiIceSet = first && second;
        if (first && second) return true;
        if (now - flight.LastIceCommand < TimeSpan.FromSeconds(4)) return false;
        flight.LastIceCommand = now;
        var newState = flight.AntiIceDemand ? 1u : 0u;
        if (!first) SendFullFlightPushbackEvent(CopilotEvent.FullFlightEngine1AntiIce, newState);
        if (!second) SendFullFlightPushbackEvent(CopilotEvent.FullFlightEngine2AntiIce, newState);
        AppLog.Write($"Full Flight {flight.Stage}: requested engine anti-ice {newState}, OAT {data.Oat:F2} C, readback {data.Engine1AntiIce}/{data.Engine2AntiIce}.");
        return false;
    }

    private void OnFullFlightAirborneSensors(A320FlightSensors data, DateTime now)
    {
        if (_fullFlightAirborne is not { } flight) return;
        if (flight.WaitingForFrames)
        {
            flight.WaitingForFrames = false;
            AppendDashboardLog($"Full Flight telemetry resumed after {(now - flight.LastFrame).TotalSeconds:F1} seconds.");
            if (!data.Ap1Engaged || data.OnGround != 0)
            {
                EndFullFlightAirborne("AP1 or airborne state changed during the telemetry gap. Control returned.", abort: true);
                return;
            }
        }
        flight.LastFrame = now;
        if (flight.DescentStarted && flight.Stage == DepartureStage.Managed && flight.ArrivalIls is { } ils)
        {
            var rawLoc = data.LocalizerCaptured;
            var rawGs = data.GlideSlopeCaptured;
            if (flight.IlsTracking.Update(ref data, ils, now))
                AppLog.Write($"Full Flight ILS {flight.Plan.DestinationRunway}: native AP1/AP2 {data.Ap1Light}/{data.Ap2Light}, generic LOC/GS {rawLoc}/{rawGs}, NAV3 CDI/GSI {data.Nav3Cdi:F2}/{data.Nav3Gsi:F2}, NAV4 {data.Nav4Cdi:F2}/{data.Nav4Gsi:F2}, tracking LOC/GS {data.LocalizerCaptured}/{data.GlideSlopeCaptured}.");
        }
        flight.Sensors = data;
        if (now - flight.LastControl < TimeSpan.FromMilliseconds(50)) return;
        flight.LastControl = now;
        try
        {
            if (flight.Stage is DepartureStage.Holding or DepartureStage.Rejoining) return;
            if (flight.Stage == DepartureStage.Stopping)
            {
                StopOnRunway(flight, data, now);
                return;
            }
            if (flight.TouchdownVerified || data.OnGround != 0 && flight.LandingGuidanceVerified)
            {
                RollOutFullFlightLanding(flight, data, now);
                return;
            }
            if (flight.Stage == DepartureStage.GoAround)
            {
                FlyFullFlightGoAround(flight, data, now);
                return;
            }
            if (!data.ValidFlightParameters || !data.WarningsClear)
            {
                StopAirborneAutomation(flight, "An aircraft warning or invalid flight telemetry interrupted Full Flight.");
                return;
            }
            if (!flight.DescentStarted && flight.Stage is (DepartureStage.InitialClimb or DepartureStage.Managed or DepartureStage.Cruise))
                SuperviseManagedSpeed(flight, data, now);
            if (flight.Stage is DepartureStage.Lineup or DepartureStage.CheckingAxes or DepartureStage.Stabilizing or DepartureStage.Roll)
                DriveFullFlightTakeoff(flight, data, now);
            else if (flight.Stage == DepartureStage.InitialClimb)
                FlyInitialClimb(flight, data, now);
            else
            {
                MonitorManagedAutopilot(flight, data, now);
                if (_fullFlightAirborne == flight && flight.DescentStarted)
                    TrackArrivalHeading(flight, data, now);
            }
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
        if (flight.Stage is DepartureStage.Lineup or DepartureStage.CheckingAxes)
            SetFullFlightAntiIce(flight, now);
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
            if (flight.TakeoffPerformance is not { } performance || !data.MatchesTakeoffPerformance(performance))
            {
                StopAirborneAutomation(flight, "MCDU takeoff speeds or thrust setting changed after verification.");
                return;
            }
            if (data.GroundSpeed > 0.5 || !A320TakeoffTracking.Aligned(crossTrack, headingError))
            {
                StopAirborneAutomation(flight, $"Runway position changed: {data.GroundSpeed:F2} kt, offset {crossTrack:F1} m, heading error {headingError:F1} degrees.");
                return;
            }
            if (!SetFullFlightAntiIce(flight, now))
            {
                SendFlightThrottle(flight.Throttle.Commands(0));
                flight.WaitingForIce ??= now;
                flight.Status = "Holding brakes while correcting engine anti-ice.";
                if (now - flight.WaitingForIce.Value > TimeSpan.FromSeconds(30))
                    StopAirborneAutomation(flight, $"Engine anti-ice did not respond after retries. Readback {data.Engine1AntiIce}/{data.Engine2AntiIce}.");
                return;
            }
            if (flight.WaitingForIce.HasValue)
            {
                flight.WaitingForIce = null;
                flight.Since = now;
                elapsed = 0;
                flight.Status = "Holding brakes while both engines stabilize.";
                AppendDashboardLog("Full Flight verified both engine anti-ice switches. Resuming engine stabilization.");
            }
            if (elapsed > 16)
            {
                StopAirborneAutomation(flight, $"Engine stabilization timed out. N1 {data.N1First:F1}/{data.N1Second:F1}%, brakes {data.LeftBrake:P0}/{data.RightBrake:P0}.");
                return;
            }
            if (data.LeftBrake < 0.5 || data.RightBrake < 0.5) return;
            SendFlightThrottle(flight.Throttle.StabilizingCommands(Math.Min(0.6, 0.20 + elapsed * 0.035)));
            if (Math.Min(data.N1First, data.N1Second) >= 38 && Math.Abs(data.N1First - data.N1Second) <= 5)
            {
                if (data.ParkingBrake != 0) SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake);
                else SetDepartureStage(flight, DepartureStage.Roll,
                    $"Taking off on runway {flight.Plan.OriginRunway} using {performance.Thrust}.", now);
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
        var thrust = flight.TakeoffPerformance!;
        var detentVerified = data.TakeoffDetentVerified(thrust.UsesFlex);
        if (detentVerified && !flight.TakeoffDetentVerified)
        {
            flight.TakeoffDetentVerified = true;
            AppendDashboardLog($"Full Flight verified native takeoff detent {thrust.Thrust}.");
        }
        if (elapsed > 12 && (thrust.UsesFlex && !detentVerified || !data.TakeoffThrustVerified(elapsed, thrust.UsesFlex)))
        {
            StopAirborneAutomation(flight, $"Takeoff thrust {thrust.Thrust} or acceleration did not verify at {data.Ias:F0} kt IAS and {data.GroundSpeed:F0} kt groundspeed after {elapsed:F1} s (native detent {detentVerified}, N1 {data.N1First:F1}/{data.N1Second:F1}%).");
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
        SendFlightThrottle(thrust.UsesFlex ? flight.Throttle.FlexCommands() : flight.Throttle.TakeoffCommands());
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
                if (flight.DragOwned) SendA320FlightCommand("0 (>K:SPOILERS_SET)");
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
