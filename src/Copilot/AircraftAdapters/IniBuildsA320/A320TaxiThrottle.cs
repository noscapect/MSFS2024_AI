using System.Globalization;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed class A320TaxiThrottle
{
    public const double MaximumTaxiDemand = 0.18;
    public const double MaximumRollingDemand = 0.24;
    private readonly Axis _first;
    private readonly Axis _second;

    private A320TaxiThrottle(Axis first, Axis second)
    {
        _first = first;
        _second = second;
    }

    public static A320TaxiThrottle? Load()
    {
        try
        {
            return Parse(File.ReadLines(Path.Combine(A320NativeSimBrief.WorkFolder, "ThrottleData.ini")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static A320TaxiThrottle? Parse(IEnumerable<string> lines)
    {
        var first = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var second = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double>? axis = null;
        foreach (var line in lines)
        {
            var value = line.Trim();
            if (value.StartsWith("[", StringComparison.Ordinal))
            {
                axis = value.ToLowerInvariant() switch { "[axis_1]" => first, "[axis_2]" => second, _ => null };
                continue;
            }
            if (axis == null) continue;
            var entry = value.Split(new[] { '=' }, 2);
            if (entry.Length == 2 && double.TryParse(entry[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var position))
                axis[entry[0].Trim()] = position;
        }
        return Axis.TryRead(first, out var left) && Axis.TryRead(second, out var right)
            ? new A320TaxiThrottle(left, right) : null;
    }

    public (int First, int Second) Commands(double demand)
    {
        var bounded = demand is > 0 and <= MaximumRollingDemand ? demand : 0;
        return (_first.Command(bounded), _second.Command(bounded));
    }

    public bool CalibratedForTakeoff => _first.Climb.HasValue && _second.Climb.HasValue
        && _first.Toga.HasValue && _second.Toga.HasValue;
    public bool CalibratedForFlex => _first.Flex.HasValue && _second.Flex.HasValue;

    public (int First, int Second) ClimbCommands() => (Axis.Scale(_first.Climb!.Value), Axis.Scale(_second.Climb!.Value));
    public (int First, int Second) TakeoffCommands() => (Axis.Scale(_first.Toga!.Value), Axis.Scale(_second.Toga!.Value));
    public (int First, int Second) FlexCommands() => (Axis.Scale(_first.Flex!.Value), Axis.Scale(_second.Flex!.Value));
    public (int First, int Second) StabilizingCommands(double demand) =>
        (_first.Command(TaxiPositionLimit(demand)), _second.Command(TaxiPositionLimit(demand)));

    private static double TaxiPositionLimit(double demand) => Math.Max(0, Math.Min(demand, 0.60));

    private readonly struct Axis(double idle, double climbLower, double? climb, double? flex, double? toga)
    {
        public double? Climb { get; } = climb;
        public double? Toga { get; } = toga;
        public double? Flex { get; } = flex;

        public static bool TryRead(Dictionary<string, double> settings, out Axis axis)
        {
            axis = default;
            if (!settings.TryGetValue("idle_min", out var low) || !settings.TryGetValue("idle_max", out var high)
                || !settings.TryGetValue("climb_min", out var climb)
                || !(low is >= -1 and <= 1) || !(high >= low && high <= 1) || !(climb > high && climb <= 1))
                return false;
            double? climbCenter = settings.TryGetValue("climb_max", out var climbUpper) && climbUpper >= climb && climbUpper < 1
                ? (climb + climbUpper) / 2 : null;
            var hasTogaLower = settings.TryGetValue("toga_min", out var togaLower);
            double? togaCenter = climbCenter.HasValue && hasTogaLower
                && settings.TryGetValue("toga_max", out var togaUpper) && togaLower > climbUpper
                && togaUpper >= togaLower && togaUpper <= 1 ? (togaLower + togaUpper) / 2 : null;
            double? flexCenter = togaCenter.HasValue && settings.TryGetValue("flexmct_min", out var flexLower)
                && settings.TryGetValue("flexmct_max", out var flexUpper)
                && flexLower > climbUpper && flexUpper >= flexLower && flexUpper < togaLower
                ? (flexLower + flexUpper) / 2 : null;
            axis = new Axis((low + high) / 2, climb, climbCenter, flexCenter, togaCenter);
            return true;
        }

        public int Command(double demand)
        {
            var input = idle + (climbLower - idle) * demand;
            return Scale(input);
        }

        public static int Scale(double input) => (int)Math.Round(16383 * input);
    }
}
