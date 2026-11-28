namespace Msfs2024Ai.Copilot.FullFlight;

internal static class A320ClimbSpeed
{
    private static double MinimumRetractSpeed(double v2) => Math.Max(205, v2 + 35);

    private static double MaximumRetractSpeed(double flapLimit) =>
        flapLimit is >= 200 and <= 255 ? Math.Min(225, flapLimit - 3) : 225;

    public static bool CanRetract(double ias, double v2, double flapLimit) =>
        ias >= MinimumRetractSpeed(v2) && ias <= MaximumRetractSpeed(flapLimit);

    public static bool NeedsProtection(double ias, double v2, double flapLimit, bool alreadyProtecting)
    {
        var target = TargetSpeed(v2, flapLimit);
        return ias >= target + (alreadyProtecting ? -4 : 1);
    }

    public static double LimitedThrust(double ias, double v2, double flapLimit) =>
        TaxiPosition.Clamp(0.52 - (ias - TargetSpeed(v2, flapLimit)) * 0.018, 0.20, 0.60);

    private static double TargetSpeed(double v2, double flapLimit) =>
        Math.Min(MinimumRetractSpeed(v2) + 5, MaximumRetractSpeed(flapLimit) - 2);
}
