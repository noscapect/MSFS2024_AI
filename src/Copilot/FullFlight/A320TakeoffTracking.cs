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

    public static double RotationDemand(bool rotationStarted, double pitch) =>
        rotationStarted ? TaxiPosition.Clamp((12.5 + pitch) * 0.042, 0, 0.48) : 0;

    public static bool CanCaptureAutopilot(A320FlightSensors data, double v2) =>
        data.OnGround == 0 && data.Agl >= 400 && data.VerticalSpeed >= 300 && data.Ias >= v2 - 3
        && Math.Abs(data.Bank) <= 12 && data.Pitch is >= -20 and <= -4;

    public static bool RudderVerified(int direction, double position, double deflection) =>
        direction == 0 ? Math.Abs(position) < 0.035 && Math.Abs(deflection) < 0.015
            : position * direction >= 0.12 && deflection * direction >= 0.045;

    public static int PositiveAileronResponse(double position) =>
        position >= 0.12 ? 1 : position <= -0.12 ? -1 : 0;

    public static double RunwayBankTarget(double heading, double runwayCourse, double crossTrack)
    {
        var intercept = TaxiPosition.Clamp(Math.Atan2(crossTrack, 850) * 180 / Math.PI, -4, 4);
        var targetHeading = (runwayCourse - intercept + 360) % 360;
        return -TaxiPosition.Clamp(TaxiPosition.Turn(heading, targetHeading) * 0.65, -8, 8);
    }

    public static double AileronAxisDemand(double bank, double targetBank, double bankRate, int axisPolarity) =>
        axisPolarity * TaxiPosition.Clamp((bank - targetBank) * 0.038 + bankRate * 0.018, -0.30, 0.30);

    public static TakeoffTracking Update(double crossTrack, double headingError, double yawRate, double lateralSpeed,
        double groundSpeedKnots, double runwayWidth, bool committed, bool usingRudder)
    {
        var speed = Math.Max(0, groundSpeedKnots) * 0.514444;
        var stopTime = speed / 2.5;
        var stopOffset = crossTrack + lateralSpeed * stopTime / 2;
        var stopLimit = runwayWidth / 2 - 8;
        // Keep steering through recoverable deviations. Reject if the aircraft
        // is near the edge or its measured drift would carry it there during a stop.
        if (!committed && (Math.Abs(crossTrack) >= stopLimit || Math.Abs(stopOffset) >= stopLimit))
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
