using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

namespace Msfs2024Ai.Copilot.FullFlight;

internal readonly record struct TaxiControl(double Steering, double Throttle, double Brake, bool AtHold, string? Error);

internal sealed class A320TaxiController(A320TaxiRoute route, bool runwayEntry = false, bool stopAtEndpoint = false)
{
    private const double StraightTaxiKnots = 20;
    private const double CornerTaxiKnots = 10;
    private const double NarrowTaxiKnots = 4;
    private const double HardTaxiLimitKnots = StraightTaxiKnots + 4;
    private const double BaseThrustLimit = 0.13;
    private readonly double[] _cornerSpeeds = BuildCornerSpeeds(route.Legs);
    private int _leg;
    private DateTime? _lastProgress;
    private double _bestRemaining = double.MaxValue;
    private double _rollingThrustBoost;
    private DateTime? _lastThrustUpdate;

    // iniBuilds A320 V2 reports positive nose-wheel angle for a negative steering-axis command.
    public static int SteeringAxis(double rightward) => (int)Math.Round(-16383 * TaxiPosition.Clamp(rightward, -1, 1));

    public TaxiControl Update(TaxiPosition position, double heading, double speed, double forwardSpeed, DateTime now)
    {
        TaxiControl Fail(string error) => new(0, 0, 1, false, error);
        if (!(speed is >= 0 and <= HardTaxiLimitKnots) || forwardSpeed < -1)
            return Fail("Aircraft speed is outside the taxi limits.");
        var current = route.Legs[_leg];
        var proportion = position.Projection(current.Start, current.End);
        var delta = current.End - current.Start;
        var projection = current.Start + delta * proportion;
        var final = _leg == route.Legs.Count - 1;
        while (!final && (proportion >= 0.62 && (current.End - position).Length <= Math.Min(6, current.Length * 0.60)
            || proportion == 1 && HasReachedNextLeg(position, heading, projection, route.Legs[_leg + 1])))
        {
            current = route.Legs[++_leg];
            delta = current.End - current.Start;
            proportion = position.Projection(current.Start, current.End);
            projection = current.Start + delta * proportion;
            final = _leg == route.Legs.Count - 1;
        }
        if ((position - projection).Length > TaxiPosition.Clamp(current.Width / 2 - 3, 5, 12))
            return Fail("Aircraft left the verified taxiway corridor.");

        var distanceToEnd = (current.End - position).Length;
        if (final)
        {
            if ((position - current.End).Dot(delta) > 4 * current.Length
                || !runwayEntry && !stopAtEndpoint && (position - route.HoldLine).Length < 18)
                return Fail("Aircraft passed the taxi stopping target.");
            if (distanceToEnd <= 5)
                return new TaxiControl(0, 0, 1, speed <= 0.5, null);
        }

        var remaining = (1 - proportion) * current.Length + route.Legs.Skip(_leg + 1).Sum(leg => leg.Length);
        if (remaining < _bestRemaining - 1 || !_lastProgress.HasValue)
        {
            _bestRemaining = remaining;
            _lastProgress = now;
        }
        if (now - _lastProgress.Value > TimeSpan.FromSeconds(20))
            return Fail("Aircraft did not make progress along the taxi route.");

        var lookAhead = proportion * current.Length + TaxiPosition.Clamp(5 + speed * 0.6, 6, 13);
        var lookLeg = _leg;
        while (lookLeg < route.Legs.Count - 1 && lookAhead > route.Legs[lookLeg].Length)
            lookAhead -= route.Legs[lookLeg++].Length;
        var lookSegment = route.Legs[lookLeg];
        var target = lookSegment.Start + (lookSegment.End - lookSegment.Start)
            * TaxiPosition.Clamp(lookAhead / lookSegment.Length, 0, 1);
        var turn = TaxiPosition.Turn(heading, (target - position).Bearing);
        if (Math.Abs(turn) > 105) return Fail("The next taxiway is behind the aircraft.");
        var wheelAngle = Math.Atan(2 * 12.6 * Math.Sin(turn * Math.PI / 180) / Math.Max(6, (target - position).Length));
        var steering = TaxiPosition.Clamp(wheelAngle / (75 * Math.PI / 180), -0.75, 0.75);
        var targetSpeed = TargetSpeed((1 - proportion) * current.Length, remaining, Math.Abs(turn));
        var error = targetSpeed - speed;
        var throttle = error > 1 ? TaxiPosition.Clamp(error * 0.009 + 0.035, 0.04, BaseThrustLimit) : 0;
        var seconds = _lastThrustUpdate.HasValue ? TaxiPosition.Clamp((now - _lastThrustUpdate.Value).TotalSeconds, 0, 0.5) : 0;
        _lastThrustUpdate = now;
        if (!runwayEntry && speed >= 2.5 && targetSpeed > CornerTaxiKnots && Math.Abs(turn) <= 8 && error > 1)
        {
            // Increase thrust for a persistent speed deficit and taper the boost as speed catches up.
            var boostLimit = Math.Min(A320TaxiThrottle.MaximumRollingDemand - BaseThrustLimit, (error - 1) * 0.025);
            _rollingThrustBoost = TaxiPosition.Clamp(_rollingThrustBoost + (error - 2.5) * seconds * 0.0025, 0, boostLimit);
            throttle += _rollingThrustBoost;
        }
        else _rollingThrustBoost = 0;
        var brake = error < -0.7 ? TaxiPosition.Clamp((-error - 0.4) * 0.10, 0.08, 0.70) : 0;
        return new TaxiControl(steering, throttle, brake, false, null);
    }

    private static bool HasReachedNextLeg(TaxiPosition position, double heading, TaxiPosition previousEnd, TaxiLeg next)
    {
        var progress = position.Projection(next.Start, next.End);
        if (progress <= 0 || Math.Abs(TaxiPosition.Turn(heading, (next.End - next.Start).Bearing)) > 55)
            return false;
        var offset = (position - (next.Start + (next.End - next.Start) * progress)).Length;
        return offset <= TaxiPosition.Clamp(next.Width / 2 - 3, 5, 12)
            && offset < (position - previousEnd).Length;
    }

    private double TargetSpeed(double distanceToLegEnd, double remaining, double headingError)
    {
        var target = route.Legs[_leg].Width < 15 ? NarrowTaxiKnots : StraightTaxiKnots;
        if (headingError > 8)
            target = Math.Min(target, Math.Max(2, CornerTaxiKnots - (headingError - 8) * 0.14));

        var distance = distanceToLegEnd;
        for (var index = _leg; index < route.Legs.Count - 1 && distance <= 150; index++)
        {
            var nextLimit = route.Legs[index + 1].Width < 15
                ? Math.Min(_cornerSpeeds[index], NarrowTaxiKnots) : _cornerSpeeds[index];
            // Start braking before the corner, including curves made up of short scenery segments.
            var approachSpeed = Math.Sqrt(nextLimit * nextLimit + 3 * Math.Max(0, distance - 10));
            target = Math.Min(target, approachSpeed);
            distance += route.Legs[index + 1].Length;
        }

        var holdApproachSpeed = Math.Max(1.2, Math.Sqrt(Math.Max(0, remaining - 4)) * 1.4);
        return Math.Min(runwayEntry ? Math.Min(7, target) : target, holdApproachSpeed);
    }

    private static double[] BuildCornerSpeeds(IReadOnlyList<TaxiLeg> legs)
    {
        var speeds = new double[legs.Count - 1];
        for (var index = 0; index < speeds.Length; index++)
        {
            var course = (legs[index].End - legs[index].Start).Bearing;
            var change = 0.0;
            var distance = 0.0;
            for (var next = index + 1; next < legs.Count && distance <= 18; next++)
            {
                var nextCourse = (legs[next].End - legs[next].Start).Bearing;
                change += Math.Abs(TaxiPosition.Turn(course, nextCourse));
                course = nextCourse;
                distance += legs[next].Length;
            }
            speeds[index] = change < 12 ? StraightTaxiKnots
                : Math.Max(5, CornerTaxiKnots - Math.Max(0, change - 45) * 0.08);
        }
        return speeds;
    }
}
