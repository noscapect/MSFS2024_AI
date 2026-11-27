namespace Msfs2024Ai.Copilot.FullFlight;

internal readonly record struct TakeoffTracking(double Demand, bool UseRudder, string? Rejection);

internal static class A320TakeoffTracking
{
    public static bool Aligned(double crossTrack, double headingError) =>
        Math.Abs(crossTrack) <= 1.5 && Math.Abs(headingError) <= 1.5;

    // On the iniBuilds A320 V2 a negative AXIS_RUDDER_SET command moves the pedals and surface right.
    public static double RudderAxisDemand(double rightward) => -rightward;

    // The simulator trace showed a nose-down response to positive elevator input at VR.
    public static double ElevatorAxisDemand(double noseUp) => -noseUp;

    public static bool RudderVerified(int direction, double position, double deflection) =>
        direction == 0 ? Math.Abs(position) < 0.035 && Math.Abs(deflection) < 0.015
            : position * direction >= 0.12 && deflection * direction >= 0.045;

    public static TakeoffTracking Update(double crossTrack, double headingError, double yawRate, double lateralSpeed,
        double groundSpeedKnots, double runwayWidth, bool committed, bool usingRudder)
    {
        var speed = Math.Max(0, groundSpeedKnots) * 0.514444;
        var stopTime = speed / 2.5;
        var stopOffset = crossTrack + lateralSpeed * stopTime / 2;
        var stopLimit = runwayWidth / 2 - 8;
        if (!committed && (Math.Abs(crossTrack) >= 5 || Math.Abs(headingError) >= 5
            || Math.Abs(stopOffset) >= stopLimit))
            return new TakeoffTracking(0, usingRudder, "Runway centerline tracking was lost.");

        var lookAhead = 20 + 1.6 * speed;
        var intercept = Math.Atan2(crossTrack, lookAhead) * 180 / Math.PI;
        var turn = headingError - intercept - yawRate * 0.65;
        var rudder = usingRudder || groundSpeedKnots >= 36;
        var limit = rudder ? 0.28 : 0.23;
        var gain = rudder ? 0.048 : 0.036;
        return new TakeoffTracking(TaxiPosition.Clamp(turn * gain, -limit, limit), rudder, null);
    }
}
