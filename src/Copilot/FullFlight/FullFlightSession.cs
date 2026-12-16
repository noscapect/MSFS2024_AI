using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot.FullFlight;

internal sealed class FullFlightSession
{
    public bool FastSetup { get; private set; }
    private IReadOnlyList<FullFlightStep> Steps => FastSetup ? A320ParkedDeparture.FastSteps : A320ParkedDeparture.Steps;
    private int _completedSteps;
    private DateTime? _stepStartedUtc;
    private DateTime _pausedUtc;

    public bool IsActive { get; private set; }
    public bool IsPaused { get; private set; }
    public bool Completed { get; private set; }
    public ImportedFlightPlan? Plan { get; private set; }
    public string Activity { get; private set; } = "Parked departure preparation";

    public void Begin(bool quickDepart = false, bool fastSetup = false)
    {
        FastSetup = quickDepart && fastSetup;
        Plan = null;
        _completedSteps = 0;
        _stepStartedUtc = null;
        IsPaused = false;
        Completed = false;
        IsActive = true;
        Activity = "Importing latest SimBrief plan";
    }

    public void AcceptPlan(ImportedFlightPlan plan)
    {
        Plan = plan;
        Activity = "Starting parked departure preparation";
    }

    public void ClearPlan() => Plan = null;

    public void TogglePause(DateTime now)
    {
        if (!IsActive || Plan == null) return;
        IsPaused = !IsPaused;
        if (IsPaused)
            _pausedUtc = now;
        else
            _stepStartedUtc += now - _pausedUtc;
    }

    public void Stop(string activity)
    {
        IsActive = false;
        IsPaused = false;
        Activity = activity;
    }

    public FullFlightStep? Update(AircraftState state, DateTime now)
    {
        if (!IsActive || IsPaused || Plan == null) return null;

        var departureError = DepartureBlocker(state);
        if (departureError != null)
        {
            Stop($"{departureError} Control returned.");
            return null;
        }

        var lost = Steps.Take(_completedSteps)
            .FirstOrDefault(step => step.MustStaySet && !step.Verified(state));
        if (lost != null)
        {
            Stop($"Previously verified state changed: {lost.Label}. Control returned.");
            return null;
        }

        while (_completedSteps < Steps.Count)
        {
            var step = Steps[_completedSteps];
            var started = _stepStartedUtc ?? now;
            var elapsed = now - started;
            var verified = step.Verified(state);
            if (verified && elapsed >= step.SettleTime)
            {
                _completedSteps++;
                _stepStartedUtc = null;
                continue;
            }

            if (_stepStartedUtc.HasValue)
            {
                if (elapsed >= step.Timeout)
                    Stop($"Timed out waiting for {step.Label}. Control returned.");
                return null;
            }
            _stepStartedUtc = now;
            Activity = $"Step {_completedSteps + 1}/{Steps.Count} · {step.Label}";
            return !verified && (step.Command != null || step.FuelPumpIndex.HasValue) ? step : null;
        }

        Completed = true;
        Stop("Parked preparation complete.");
        return null;
    }

    public static string? DepartureBlocker(AircraftState state)
    {
        if (!state.IsA320NeoV2)
            return "Load the iniBuilds A320neo V2.";
        if (!state.OnGround || !(Math.Abs(state.GroundSpeedKnots) <= 0.5)
            || !state.ParkingBrakeSet || !state.EnginesOff
            || state.Engine1StarterActive || state.Engine2StarterActive)
            return "The aircraft must be parked with both engines off and the parking brake set.";
        return state.ExternalPowerAvailable || state.ExternalPowerOn || A320ParkedDeparture.HasApuElectricalPower(state)
            ? null
            : "External power or established APU power is needed at the stand.";
    }

    public static string? PlanBlocker(ImportedFlightPlan plan, AircraftState state, DateTime now)
    {
        if (!SimBriefOperationalContext.ExpectedAircraftIcaos(state.Variant)
                .Contains(plan.AircraftIcao, StringComparer.OrdinalIgnoreCase))
            return "Generate a SimBrief plan for the A20N.";
        if (!plan.GeneratedUtc.HasValue || plan.GeneratedUtc.Value < now.AddHours(-24)
            || plan.GeneratedUtc.Value > now.AddMinutes(5))
            return "Generate a current SimBrief flight plan.";
        if (string.IsNullOrWhiteSpace(plan.OriginIcao) || string.IsNullOrWhiteSpace(plan.DestinationIcao)
            || string.IsNullOrWhiteSpace(plan.OriginRunway) || string.IsNullOrWhiteSpace(plan.DestinationRunway)
            || string.IsNullOrWhiteSpace(plan.Route) || !(plan.CruiseAltitudeFeet > 0))
            return "The SimBrief plan needs both airports, both runways, a route and a cruise altitude.";
        if (!ValidPosition(plan.OriginLatitudeDegrees, plan.OriginLongitudeDegrees)
            || !ValidPosition(state.LatitudeDegrees, state.LongitudeDegrees))
            return "Departure airport or aircraft coordinates are unavailable.";

        // Airport reference points can be a few kilometres from the stands.
        const double degreesToRadians = Math.PI / 180;
        var originLatitude = plan.OriginLatitudeDegrees!.Value * degreesToRadians;
        var aircraftLatitude = state.LatitudeDegrees!.Value * degreesToRadians;
        var latitudeSine = Math.Sin((aircraftLatitude - originLatitude) / 2);
        var longitudeSine = Math.Sin((state.LongitudeDegrees!.Value - plan.OriginLongitudeDegrees!.Value) * degreesToRadians / 2);
        var haversine = latitudeSine * latitudeSine
            + Math.Cos(originLatitude) * Math.Cos(aircraftLatitude) * longitudeSine * longitudeSine;
        var distanceKm = 2 * 6371 * Math.Asin(Math.Sqrt(Math.Min(1, haversine)));
        return distanceKm <= 6 ? null : $"The aircraft is outside the departure area for {plan.OriginIcao}.";
    }

    private static bool ValidPosition(double? latitude, double? longitude) =>
        latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;

}
