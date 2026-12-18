namespace Msfs2024Ai.Copilot.FullFlight;

internal sealed class A320PushbackSession
{
    private static readonly TimeSpan BrakeRetryInterval = TimeSpan.FromSeconds(2);
    private const int MaximumBrakeAttempts = 3;
    internal const double MaximumFrozenGsxTowSpeed = 3;
    private bool? _brakeTarget;
    private int _brakeAttempts;
    private DateTime _nextBrakeAttemptUtc;
    private (double Latitude, double Longitude, DateTime Since)? _gsxStopPosition;

    public A320PushbackSession(bool useGsx, AircraftState state, DateTime now)
    {
        UseGsx = useGsx;
        StartedUtc = now;
        StandHeading = state.TrueHeadingDegrees;
        StartLatitude = state.LatitudeDegrees;
        StartLongitude = state.LongitudeDegrees;
    }

    public A320TaxiFacilities Facilities { get; } = new();
    public double StandHeading { get; }
    public PushbackLane? Lane { get; private set; }
    private bool _planned;

    public void PlanLane(string runway)
    {
        if (_planned || !Facilities.Received || StartLatitude is not double lat || StartLongitude is not double lon) return;
        _planned = true;
        Lane = Facilities.FindPushbackLane(Facilities.Project(lat, lon), StandHeading, runway);
    }

    public bool UseGsx { get; }
    public DateTime StartedUtc { get; }
    public DateTime? RouteSelectedUtc { get; set; }
    public bool RouteSelected => RouteSelectedUtc.HasValue;
    public bool DirectionMenuRequested { get; set; }
    public bool StraightGsxRoute { get; set; }
    public bool TugAttached { get; set; }
    public bool BrakeReleaseIssued { get; private set; }
    public bool GsxBrakeReleaseRequested { get; private set; }
    public bool GsxBrakeSetRequested { get; private set; }
    public DateTime? MovementStartedUtc { get; set; }
    public bool StopRequested { get; set; }
    public DateTime StopRequestedUtc { get; set; }
    public bool EngineFlowStarted { get; set; }
    public bool EngineStartDeferred { get; set; }
    public bool GsxEndOfPushbackObserved { get; set; }
    public bool GsxGroundCrewClear { get; set; }
    public bool GsxEngineStartConfirmationPending { get; set; }
    public bool GsxEngineStartMenuRefreshed { get; set; }
    public DateTime? EngineStartCompletedUtc { get; set; }
    public string? EngineStepId { get; set; }
    public DateTime EngineStepStartedUtc { get; set; }
    public string Status { get; set; } = "Waiting for the pushback tug.";
    private double? StartLatitude { get; }
    private double? StartLongitude { get; }

    public static bool IsFrozenGsxTugAtStand(AircraftState state, bool atEndOfPushback = false) =>
        HasFrozenGsxTug(state)
        && (Math.Abs(state.GroundSpeedKnots) <= MaximumFrozenGsxTowSpeed || atEndOfPushback)
        && state.LatitudeDegrees is >= -90 and <= 90 && state.LongitudeDegrees is >= -180 and <= 180
        && A320ParkedDeparture.HasPushbackConfiguration(state)
        && state.EngineModeNormal && !state.A320Engine1MasterOn && !state.A320Engine2MasterOn;

    private static bool HasFrozenGsxTug(AircraftState state) =>
        state.OnGround && state.GsxDepartureState == 5 && state.GsxBypassPin && state.GsxPushbackFrozen
        && !state.NativePushbackAttached && !state.NativePushbackWaiting;

    public double DisplacementMeters(AircraftState state)
    {
        if (StartLatitude is not double startLat || StartLongitude is not double startLon
            || state.LatitudeDegrees is not double latitude || state.LongitudeDegrees is not double longitude)
            return 0;
        return DistanceMeters(startLat, startLon, latitude, longitude);
    }

    private static double DistanceMeters(double startLat, double startLon, double latitude, double longitude)
    {
        const double degreesToRadians = Math.PI / 180;
        var latitudeDelta = (latitude - startLat) * degreesToRadians;
        var longitudeDelta = ((longitude - startLon + 540) % 360 - 180) * degreesToRadians
            * Math.Cos(startLat * degreesToRadians);
        return 6_371_000 * Math.Sqrt(latitudeDelta * latitudeDelta + longitudeDelta * longitudeDelta);
    }

    public bool IsStopped(AircraftState state, DateTime now)
    {
        var speed = Math.Abs(state.GroundSpeedKnots);
        if (!UseGsx || !MovementStartedUtc.HasValue
            || !(GsxBrakeSetRequested || GsxEngineStartConfirmationPending || TugClear(state)))
            return speed <= 0.5;

        // GSX can hold the aircraft at a fixed position while the flight model reports drift.
        var frozenAtEnd = (GsxBrakeSetRequested || GsxEngineStartConfirmationPending)
            && HasFrozenGsxTug(state);
        if (!(speed <= 1 || frozenAtEnd) || state.LatitudeDegrees is not (>= -90 and <= 90)
            || state.LongitudeDegrees is not (>= -180 and <= 180))
        {
            _gsxStopPosition = null;
            return speed <= 0.5;
        }

        var latitude = state.LatitudeDegrees.Value;
        var longitude = state.LongitudeDegrees.Value;
        if (_gsxStopPosition is not { } position
            || DistanceMeters(position.Latitude, position.Longitude, latitude, longitude) > 0.5)
        {
            _gsxStopPosition = (latitude, longitude, now);
            return false;
        }

        return now - position.Since >= TimeSpan.FromSeconds(3);
    }

    public bool IsMovementConfirmed(AircraftState state) =>
        !state.ParkingBrakeSet && (UseGsx
            ? (state.GsxPushbackFrozen || state.GsxBypassPin) && DisplacementMeters(state) >= 1
            : state.NativePushbackAttached && state.LongitudinalVelocityKnots is < -0.15);

    public bool RequiresStop(AircraftState state, DateTime now)
    {
        if (MovementStartedUtc is not DateTime movingSince || GsxEndOfPushbackObserved
            || GsxBrakeSetRequested || GsxEngineStartConfirmationPending) return false;
        bool straight = !UseGsx || StraightGsxRoute;
        if (Lane is { } lane && state.LatitudeDegrees is double lat && state.LongitudeDegrees is double lon)
        {
            var position = Facilities.Project(lat, lon);
            // Allow a turning tug to finish aligning on the lane. Intervene only
            // if it continues beyond the centreline toward the opposite apron.
            var remaining = (lane.Center - position).Dot(lane.AwayFromStand);
            if (!straight) return remaining < -3 && (position - lane.Center).Length < 65;
            return remaining <= 2 || DisplacementMeters(state) >= 98
                || now - movingSince >= TimeSpan.FromSeconds(100);
        }
        return straight && (DisplacementMeters(state) >= 30 || now - movingSince >= TimeSpan.FromSeconds(20));
    }

    public bool TugClear(AircraftState state) =>
        MovementStartedUtc.HasValue && !state.NativePushbackAttached && !state.NativePushbackWaiting
        && (!UseGsx || !state.GsxPushbackFrozen && !state.GsxBypassPin
            && (state.GsxDepartureState is not (4 or 5) || GsxEndOfPushbackObserved && GsxGroundCrewClear));

    public bool TimedOut(DateTime now) =>
        EngineStartCompletedUtc is DateTime enginesReady
            ? now - enginesReady >= TimeSpan.FromSeconds(90)
            : now - StartedUtc >= TimeSpan.FromMinutes(6)
                || !MovementStartedUtc.HasValue && now - StartedUtc >= TimeSpan.FromSeconds(UseGsx ? 180 : 45)
                    && (!RouteSelectedUtc.HasValue || now - RouteSelectedUtc.Value >= TimeSpan.FromMinutes(1));

    public bool CanStartEngines(AircraftState state, bool stopped) =>
        MovementStartedUtc.HasValue && (!EngineStartDeferred
            || state.ParkingBrakeSet && stopped
                && (GsxEndOfPushbackObserved || TugClear(state)));

    private DateTime? _gsxReadySince;

    public bool ShouldRecoverMissingBrakePrompt(AircraftState state, DateTime now, bool responsePending)
    {
        // GSX can lock the gear and close the direction menu without a readable release message.
        if (!UseGsx || !RouteSelected || responsePending || !HasFrozenGsxTug(state)
            || GsxBrakeSetRequested || GsxBrakeReleaseRequested || GsxEngineStartConfirmationPending
            || StopRequested || MovementStartedUtc.HasValue || GsxEndOfPushbackObserved || GsxGroundCrewClear
            || !state.ParkingBrakeSet || BrakeReleaseIssued || StartLatitude == null || StartLongitude == null
            || state.LatitudeDegrees == null || state.LongitudeDegrees == null
            || !(DisplacementMeters(state) < 0.5) || !(Math.Abs(state.GroundSpeedKnots) <= MaximumFrozenGsxTowSpeed))
        {
            _gsxReadySince = null;
            return false;
        }
        _gsxReadySince ??= now;
        return now - _gsxReadySince.Value >= TimeSpan.FromSeconds(20);
    }

    public bool ShouldReleaseBrake(AircraftState state, bool gsxMenuPending = false) =>
        !MovementStartedUtc.HasValue && !StopRequested
        && (UseGsx
            ? GsxBrakeReleaseRequested && !GsxBrakeSetRequested && !gsxMenuPending
                && (state.GsxBypassPin || state.GsxPushbackFrozen || state.GsxDepartureState == 5)
            : state.NativePushbackAttached);

    public void ObserveGsxBrakeInstruction(bool set)
    {
        GsxBrakeSetRequested = set;
        GsxBrakeReleaseRequested = !set;
    }

    public bool ShouldSetGsxBrake(AircraftState state, bool stationary) =>
        UseGsx && GsxBrakeSetRequested && (stationary || !MovementStartedUtc.HasValue && HasFrozenGsxTug(state));

    public bool TryScheduleBrakeCommand(bool set, bool brakeIsSet, DateTime now, out bool expired)
    {
        expired = false;
        if (_brakeTarget != set || brakeIsSet == set)
        {
            _brakeTarget = set;
            _brakeAttempts = 0;
            _nextBrakeAttemptUtc = DateTime.MinValue;
        }
        if (brakeIsSet == set || now < _nextBrakeAttemptUtc) return false;
        if (_brakeAttempts >= MaximumBrakeAttempts)
        {
            expired = true;
            return false;
        }

        _brakeAttempts++;
        _nextBrakeAttemptUtc = now + BrakeRetryInterval;
        if (!set) BrakeReleaseIssued = true;
        return true;
    }
}
