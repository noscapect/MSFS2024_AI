using System.Globalization;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed class A320TaxiThrottle
{
    public const double MaximumTaxiDemand = 0.13;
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
        var bounded = demand is > 0 and <= MaximumTaxiDemand ? demand : 0;
        return (_first.Command(bounded), _second.Command(bounded));
    }

    private readonly struct Axis(double idle, double climbLower)
    {
        public static bool TryRead(Dictionary<string, double> settings, out Axis axis)
        {
            axis = default;
            if (!settings.TryGetValue("idle_min", out var low) || !settings.TryGetValue("idle_max", out var high)
                || !settings.TryGetValue("climb_min", out var climb)
                || !(low is >= -1 and <= 1) || !(high >= low && high <= 1) || !(climb > high && climb <= 1))
                return false;
            axis = new Axis((low + high) / 2, climb);
            return true;
        }

        public int Command(double demand)
        {
            var input = idle + (climbLower - idle) * demand;
            return (int)Math.Round(16383 * input);
        }
    }
}
