using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using Microsoft.FlightSimulator.SimConnect;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.Diagnostics;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Procedures;
using Msfs2024Ai.Copilot.Settings;
using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot;

internal sealed partial class CopilotService
{
    private sealed class FullFlightTaxi(A320TaxiThrottle throttle)
    {
        public readonly A320TaxiThrottle Throttle = throttle;
        public readonly CancellationTokenSource Cancellation = new();
        public readonly A320TaxiFacilities Facilities = new();
        public readonly DateTime Started = DateTime.UtcNow;
        public DateTime LastSensor, LastCommand, StartedAxisCheck, StartedMoving, StopRequested;
        public DateTime? StationaryDemandStarted;
        public double LastThrottleDemand;
        public A320TaxiFacilities.Sensors Sensors;
        public A320TaxiClearance? Clearance;
        public A320TaxiRoute? Route;
        public A320TaxiController? Controller;
        public bool ClearanceRequested, AxisVerified, LeftSteeringVerified, WheelBrakesReleased,
            HoldingShort, ThrottleControlled, MovementVerified;
        public string Status = "Running after-start checks with the parking brake set.";
        public string? StopReason;
    }

    private FullFlightTaxi? _fullFlightTaxi;
    private SimConnect? _taxiRegistration;

    private static bool CanOwnTaxi(AircraftState state) => state.IsA320NeoV2 && state.OnGround
        && BothEnginesStartStabilized(state) && state.EngineModeNormal && state.RequiredDoorsClosed
        && !state.NativePushbackAttached && !state.NativePushbackWaiting
        && !state.GsxPushbackFrozen && !state.GsxBypassPin;

    private bool CanResumeFullFlightTaxi(AircraftState state, DateTime now) =>
        CanOwnTaxi(state) && state.GsxDepartureState is not (4 or 5) && state.ParkingBrakeSet
        && Math.Abs(state.GroundSpeedKnots) <= 0.5
        && _completedProcedureIds.Contains(A320ProcedureLibrary.EngineStartSequence.Id)
        && !_completedProcedureIds.Contains(A320ProcedureLibrary.AfterStartAndTaxi.Id)
        && _procedureSession.ActiveFlightPlan is { } plan
        && FullFlightSession.PlanBlocker(plan, state, now) == null
        && A320NativeSimBrief.MatchesTabletAirports(state, plan);

    private void BeginFullFlightTaxi(ImportedFlightPlan plan)
    {
        if (Connection is not { } connection || _state is not { } state || !CanOwnTaxi(state)
            || !state.ParkingBrakeSet || !HasFullFlightIfr(state))
        {
            var reason = _state is { } current && !HasFullFlightIfr(current)
                ? $"Autonomous taxi requires verified IFR clearance from {(current.SayIntentionsAtcActive ? "SayIntentions" : "MSFS ATC")}."
                : "Full Flight taxi requires both engines stable, the tug clear, and the parking brake set.";
            _fullFlight.Stop(reason);
            AppendDashboardLog(_fullFlight.Activity);
            return;
        }

        var throttle = A320TaxiThrottle.Load();
        if (throttle == null)
        {
            _fullFlight.Stop("Full Flight could not read the iniBuilds A320 throttle calibration. The parking brake remains set.");
            AppendDashboardLog(_fullFlight.Activity);
            return;
        }
        var taxi = new FullFlightTaxi(throttle);
        _fullFlightTaxi = taxi;
        _fullFlight.AcceptPlan(plan);
        _fullFlight.Stop(taxi.Status);
        try
        {
            EnsureFullFlightGroundControls(connection);
            taxi.Facilities.Request(connection, plan.OriginIcao);
            A320TaxiFacilities.SetSensorUpdates(connection, enabled: true);
            state.FullFlightTaxi = true;
            StartProcedure(A320ProcedureLibrary.AfterStartAndTaxi);
            AppendDashboardLog($"Full Flight starting Flow 5 at {plan.OriginIcao}.");
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight taxi registration failed: {ex}");
            EndFullFlightTaxi("Could not start simulator taxi controls. Control returned.", abort: true);
        }
    }

    private void EnsureFullFlightGroundControls(SimConnect connection)
    {
        if (ReferenceEquals(_taxiRegistration, connection)) return;
        A320TaxiFacilities.Register(connection);
        connection.MapClientEventToSimEvent(CopilotEvent.TaxiSteering, "AXIS_STEERING_SET");
        connection.MapClientEventToSimEvent(CopilotEvent.TaxiBrakeLeft, "AXIS_LEFT_BRAKE_SET");
        connection.MapClientEventToSimEvent(CopilotEvent.TaxiBrakeRight, "AXIS_RIGHT_BRAKE_SET");
        // The A320 V2 responds to the EX1 axis events when the legacy events leave the levers idle.
        connection.MapClientEventToSimEvent(CopilotEvent.TaxiThrottle1, "THROTTLE1_AXIS_SET_EX1");
        connection.MapClientEventToSimEvent(CopilotEvent.TaxiThrottle2, "THROTTLE2_AXIS_SET_EX1");
        _taxiRegistration = connection;
    }

    private void AdvanceFullFlightTaxi(AircraftState state, DateTime now)
    {
        if (_fullFlightTaxi is not { } taxi) return;
        state.FullFlightTaxi = true;
        state.FullFlightTaxiClearance = taxi.Controller != null;
        state.FullFlightHoldingShort = taxi.HoldingShort;
        state.FullFlightEcamClear = taxi.LastSensor != default && now - taxi.LastSensor < TimeSpan.FromSeconds(1)
            && taxi.Sensors.WarningsClear && state.RequiredDoorsClosed && !state.Engine1FireWarningLit && !state.Engine2FireWarningLit;

        if (taxi.HoldingShort && _procedureRunner.Status == ProcedureStatus.Completed)
        {
            var departurePlan = _fullFlight.Plan!;
            EndFullFlightTaxi($"Flow 5 complete. Holding short of runway {taxi.Clearance!.Runway} with the parking brake set.", abort: false);
            BeginFullFlightTakeoff(departurePlan, taxi.Facilities, taxi.Route!.HoldLine);
            return;
        }
        if (!CanOwnTaxi(state) || now - taxi.Started > TimeSpan.FromMinutes(25)
            || _procedureRunner.Status == ProcedureStatus.Failed)
            RequestFullFlightTaxiStop(taxi, "Aircraft conditions changed or the taxi flow timed out.");
        if (taxi.StopReason != null || _procedureRunner.CurrentStep is not { } step) return;
        if (step.Id == "fo-taxi-clearance" && !taxi.ClearanceRequested)
        {
            taxi.ClearanceRequested = true;
            taxi.Status = state.SayIntentionsAtcActive ? "Requesting taxi clearance from SayIntentions Ground."
                : "Requesting the IFR taxi clearance from MSFS Ground.";
            _ = GetFullFlightTaxiClearanceAsync(taxi, _fullFlight.Plan!);
        }
        if (step.Id == "fo-ecam" && !state.FullFlightEcamClear)
            taxi.Status = "Waiting for clean ECAM warning indications and closed doors.";
        else if (!taxi.ClearanceRequested)
            taxi.Status = step.Label;

        if (taxi.Controller != null || taxi.Clearance == null || taxi.LastSensor == default) return;
        if (!taxi.Facilities.Received)
        {
            taxi.Status = "Waiting for departure airport taxiways and holding positions.";
            if (now - taxi.Started > TimeSpan.FromSeconds(80))
                RequestFullFlightTaxiStop(taxi, "MSFS did not provide the departure airport taxiway data.");
            return;
        }
        var plan = _fullFlight.Plan!;
        var taxiways = string.Join(" ", taxi.Clearance.Taxiways);
        var start = taxi.Sensors;
        var saved = _procedureSession.DepartureTaxi;
        var resume = saved != null && saved.PlanGeneratedUtc == plan.GeneratedUtc
            && saved.Airport == plan.OriginIcao && saved.Runway == taxi.Clearance.Runway && saved.Taxiways == taxiways
            && saved.StartLatitude is >= -90 and <= 90 && saved.StartLongitude is >= -180 and <= 180
            && saved.StartHeading is >= 0 and <= 360;
        if (resume)
        {
            start.Latitude = saved!.StartLatitude;
            start.Longitude = saved.StartLongitude;
            start.TrueHeading = saved.StartHeading;
            start.SurfaceType = saved.StartSurfaceType ?? double.NaN;
        }
        var route = taxi.Facilities.Plan(start, taxi.Clearance, out var error);
        if (resume && route != null)
        {
            route = route.RemainingFrom(taxi.Facilities.Project(taxi.Sensors.Latitude, taxi.Sensors.Longitude),
                taxi.Sensors.TrueHeading);
            if (route == null) error = "Could not match the aircraft position and heading to the saved taxi route.";
        }
        if (route == null)
        {
            RequestFullFlightTaxiStop(taxi, error);
            return;
        }
        taxi.Route = route;
        taxi.Controller = new A320TaxiController(route);
        if (!resume && plan.GeneratedUtc is DateTime generated)
        {
            _procedureSession.DepartureTaxi = new DepartureTaxiCheckpoint
            {
                PlanGeneratedUtc = generated, Airport = plan.OriginIcao, Runway = taxi.Clearance.Runway, Taxiways = taxiways,
                StartLatitude = start.Latitude, StartLongitude = start.Longitude, StartHeading = start.TrueHeading,
                StartSurfaceType = start.SurfaceType
            };
            SaveProcedureSession();
        }
        taxi.Status = $"Runway {route.Runway} cleared. Checking steering and toe brakes before moving.";
        AppendDashboardLog($"Full Flight verified {route.Legs.Count}{(resume ? " remaining" : "")} taxi segments to runway {route.Runway}. ATC route {taxiways}.");
    }

    private async Task GetFullFlightTaxiClearanceAsync(FullFlightTaxi taxi, ImportedFlightPlan plan)
    {
        try
        {
            var tablet = A320TabletLoading.FromPlan(plan)
                ?? throw new InvalidOperationException("The active SimBrief plan is incomplete.");
            var sayIntentions = _state?.SayIntentionsAtcActive == true;
            var clearance = sayIntentions
                ? await RequestFullFlightSayIntentionsClearanceAsync(plan,
                    "Request taxi clearance to the departure runway with the named taxiway route.",
                    A320TabletLoading.ParseSayIntentionsTaxiClearance, taxi.Cancellation.Token)
                : await tablet.RequestDepartureTaxiAsync(taxi.Cancellation.Token);
            if (_fullFlightTaxi != taxi || taxi.StopReason != null) return;
            if (!clearance.Runway.Equals(plan.OriginRunway, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"ATC assigned runway {clearance.Runway}, but the FMGS is prepared for {plan.OriginRunway}.");
            taxi.Clearance = clearance;
            AppendDashboardLog($"Full Flight verified {(sayIntentions ? "SayIntentions" : "MSFS")} taxi clearance to runway {clearance.Runway} via {string.Join(" ", clearance.Taxiways)}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException)
        {
            if (_fullFlightTaxi != taxi) return;
            AppLog.Write($"Full Flight taxi clearance failed: {ex}");
            RequestFullFlightTaxiStop(taxi, ex is InvalidOperationException ? ex.Message : "Could not verify taxi clearance from the active ATC provider.");
        }
    }

    private void OnFullFlightTaxiSensors(A320TaxiFacilities.Sensors sensors, DateTime now)
    {
        if (_fullFlightTaxi is not { } taxi) return;
        taxi.LastSensor = now;
        taxi.Sensors = sensors;
        if (now - taxi.LastCommand < TimeSpan.FromMilliseconds(125)) return;
        taxi.LastCommand = now;
        try
        {
            if (sensors.OnGround == 0)
            {
                EndFullFlightTaxi("The aircraft is no longer on the ground. Control returned.", abort: true);
                return;
            }
            if (taxi.StopReason != null)
            {
                if (taxi.ThrottleControlled) SendTaxiThrottle(taxi, 0);
                SendTaxiGroundControls(0, 1);
                if (Math.Abs(sensors.GroundSpeed) <= 0.5)
                {
                    if (sensors.ParkingBrake == 0) SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake, 1);
                    else if (!taxi.ThrottleControlled || sensors.ThrottlesIdle)
                        EndFullFlightTaxi(taxi.StopReason + " Aircraft stopped. Control returned.", abort: true);
                }
                if (_fullFlightTaxi == taxi && now - taxi.StopRequested > TimeSpan.FromSeconds(8))
                    EndFullFlightTaxi(taxi.StopReason + " Could not verify the stop. Control returned.", abort: true);
                return;
            }
            if (taxi.Controller == null || _procedureRunner.CurrentStep?.Id != "captain-taxi" || taxi.HoldingShort) return;
            if (!sensors.WarningsClear || !sensors.TaxiPowerInRange)
            {
                RequestFullFlightTaxiStop(taxi, !sensors.TaxiPowerInRange
                    ? $"Taxi thrust exceeded limits (levers {sensors.Throttle1:F1}/{sensors.Throttle2:F1}%, N1 {sensors.N1First:F1}/{sensors.N1Second:F1}%)."
                    : "An aircraft warning interrupted taxi.");
                return;
            }
            if (!taxi.AxisVerified)
            {
                if (!sensors.ThrottlesIdle || sensors.ParkingBrake == 0 || Math.Abs(sensors.GroundSpeed) > 0.5)
                {
                    RequestFullFlightTaxiStop(taxi, "Taxi control checks require idle thrust and a stationary aircraft with the parking brake set.");
                    return;
                }
                if (taxi.StartedAxisCheck == default) taxi.StartedAxisCheck = now;
                if (now - taxi.StartedAxisCheck > TimeSpan.FromSeconds(6))
                {
                    RequestFullFlightTaxiStop(taxi, $"Steering or toe-brake readback failed ({sensors.SteeringAngle:F1}°, brakes {sensors.LeftBrake:P0}/{sensors.RightBrake:P0}).");
                    return;
                }
                if (!taxi.LeftSteeringVerified && sensors.SteeringAngle < -1)
                    taxi.LeftSteeringVerified = true;
                if (taxi.LeftSteeringVerified && sensors.SteeringAngle > 1
                    && sensors.LeftBrake >= 0.5 && sensors.RightBrake >= 0.5)
                {
                    taxi.AxisVerified = true;
                    taxi.StartedMoving = now;
                    taxi.Status = "Releasing the parking brake and checking the wheel brakes.";
                    AppendDashboardLog($"Full Flight verified idle thrust, both A320 steering directions and applied brakes ({sensors.LeftBrake:P0}/{sensors.RightBrake:P0}).");
                    SendTaxiGroundControls(0, 1);
                }
                else SendTaxiGroundControls(taxi.LeftSteeringVerified ? 0.35 : -0.35, 1);
                return;
            }
            if (sensors.ParkingBrake != 0 && now - taxi.StartedMoving <= TimeSpan.FromSeconds(4) && !taxi.ThrottleControlled)
            {
                if (!sensors.ThrottlesIdle)
                {
                    RequestFullFlightTaxiStop(taxi, "Thrust levers moved above idle before the parking brake was released.");
                    return;
                }
                SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake);
                return;
            }
            if (!taxi.WheelBrakesReleased && sensors.ParkingBrake == 0)
            {
                if (!sensors.ThrottlesIdle || now - taxi.StartedMoving > TimeSpan.FromSeconds(8))
                {
                    RequestFullFlightTaxiStop(taxi, "Could not verify idle thrust and released wheel brakes before taxi.");
                    return;
                }
                SendTaxiGroundControls(0, 0);
                if (sensors.LeftBrake > 0.1 || sensors.RightBrake > 0.1) return;
                taxi.WheelBrakesReleased = true;
                taxi.Status = $"Taxiing to runway {taxi.Clearance!.Runway}.";
                AppendDashboardLog("Full Flight verified the parking brake and wheel brakes released for taxi.");
            }
            if (!taxi.MovementVerified && sensors.ForwardSpeed >= 1 && sensors.GroundSpeed >= 1)
            {
                taxi.MovementVerified = true;
                AppendDashboardLog("Full Flight verified forward taxi movement.");
            }
            var position = taxi.Facilities.Project(sensors.Latitude, sensors.Longitude);
            var route = taxi.Route!;
            if (route.StartsOutsideTaxiway && !sensors.PavedSurface && (position - route.Legs[0].Start).Length <= 15)
            {
                RequestFullFlightTaxiStop(taxi, "The aircraft left pavement while joining the cleared taxiway.");
                return;
            }
            var control = taxi.Controller.Update(position,
                sensors.TrueHeading, Math.Abs(sensors.GroundSpeed), sensors.ForwardSpeed, now);
            if (control.Error != null)
            {
                AppLog.Write($"Taxi controller stopped at {sensors.GroundSpeed:F1} kt with thrust demand {taxi.LastThrottleDemand:F3}, "
                    + $"levers {sensors.Throttle1:F1}/{sensors.Throttle2:F1}%, N1 {sensors.N1First:F1}/{sensors.N1Second:F1}%, "
                    + $"and toe brakes {sensors.LeftBrake:P0}/{sensors.RightBrake:P0}. {control.Error}");
                RequestFullFlightTaxiStop(taxi, control.Error);
                return;
            }
            if (sensors.ParkingBrake != 0 && !control.AtHold)
            {
                RequestFullFlightTaxiStop(taxi, "The parking brake is set during taxi.");
                return;
            }
            SendTaxiGroundControls(control.Steering, control.Brake);
            var demand = sensors.ParkingBrake == 0 && control.Brake == 0
                && sensors.LeftBrake <= 0.1 && sensors.RightBrake <= 0.1 ? control.Throttle : 0;
            if (demand > 0 && (sensors.GroundSpeed < 1 || taxi.StationaryDemandStarted.HasValue && sensors.GroundSpeed < 2.5))
            {
                taxi.StationaryDemandStarted ??= now;
                var elapsed = (now - taxi.StationaryDemandStarted.Value).TotalSeconds;
                demand = A320TaxiThrottle.MaximumTaxiDemand * TaxiPosition.Clamp(elapsed / 5, 0, 1);
            }
            else taxi.StationaryDemandStarted = null;
            if (demand > 0 || taxi.ThrottleControlled)
                SendTaxiThrottle(taxi, demand);
            if (control.AtHold)
            {
                if (!sensors.ThrottlesIdle) return;
                if (sensors.ParkingBrake == 0) SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake, 1);
                else taxi.HoldingShort = true;
            }
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight taxi command failed: {ex}");
            EndFullFlightTaxi("A simulator taxi command failed. Control returned.", abort: true);
        }
    }

    private void RequestFullFlightTaxiStop(FullFlightTaxi taxi, string reason)
    {
        if (taxi.StopReason != null) return;
        if (!taxi.AxisVerified) { EndFullFlightTaxi(reason + " Control returned.", abort: true); return; }
        taxi.StopRequested = DateTime.UtcNow;
        taxi.StopReason = reason;
        taxi.Status = reason + " Stopping the aircraft.";
    }

    private void SendTaxiGroundControls(double steering, double brake)
    {
        SendTaxiBrakes(brake);
        SendFullFlightPushbackEvent(CopilotEvent.TaxiSteering, unchecked((uint)A320TaxiController.SteeringAxis(steering)));
    }

    private void SendTaxiBrakes(double brake)
    {
        var brakeAxis = brake <= 0 ? -16383 : brake >= 1 ? 16383
            : brake <= 0.27 ? -16383 + (int)(16383 * brake / 0.27) : (int)(16383 * (brake - 0.27) / 0.73);
        SendFullFlightPushbackEvent(CopilotEvent.TaxiBrakeLeft, unchecked((uint)brakeAxis));
        SendFullFlightPushbackEvent(CopilotEvent.TaxiBrakeRight, unchecked((uint)brakeAxis));
    }

    private void SendTaxiThrottle(FullFlightTaxi taxi, double demand)
    {
        var (first, second) = taxi.Throttle.Commands(demand);
        taxi.LastThrottleDemand = demand;
        taxi.ThrottleControlled = true;
        SendFullFlightPushbackEvent(CopilotEvent.TaxiThrottle1, unchecked((uint)first));
        SendFullFlightPushbackEvent(CopilotEvent.TaxiThrottle2, unchecked((uint)second));
    }

    private void EndFullFlightTaxi(string activity, bool abort)
    {
        if (_fullFlightTaxi is not { } taxi) return;
        _fullFlightTaxi = null;
        taxi.Cancellation.Cancel();
        taxi.Cancellation.Dispose();
        try
        {
            if (Connection != null && ReferenceEquals(_taxiRegistration, Connection))
            {
                if (taxi.ThrottleControlled && taxi.Sensors.OnGround != 0) SendTaxiThrottle(taxi, 0);
                if (taxi.StartedAxisCheck != default) SendTaxiGroundControls(0, 0);
                A320TaxiFacilities.SetSensorUpdates(Connection, enabled: false);
            }
        }
        catch (COMException ex) { AppLog.Write($"Could not release taxi controls: {ex}"); }
        if (abort && _procedureRunner.Definition == A320ProcedureLibrary.AfterStartAndTaxi)
        {
            _automation.DiscardQueuedCommands();
            _procedureRunner.Pause();
        }
        else if (!abort)
        {
            _procedureSession.DepartureTaxi = null;
            SaveProcedureSession();
        }
        _fullFlight.Stop(activity);
        AppendDashboardLog(activity);
        UpdateDashboard();
    }
}
