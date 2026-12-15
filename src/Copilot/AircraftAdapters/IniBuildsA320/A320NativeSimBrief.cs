using System.Globalization;
using System.Xml;
using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal static class A320NativeSimBrief
{
    public const string InitRequest = "Cpt_MCDU_LSK2R";
    private static readonly string StoreWorkFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Packages\Microsoft.Limitless_8wekyb3d8bbwe\LocalState\WASM\MSFS2024\microsoft-aircraft-a320neo\work");
    private static readonly string SteamWorkFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft Flight Simulator 2024\WASM\MSFS2024\microsoft-aircraft-a320neo\work");
    internal static string WorkFolder => Directory.Exists(StoreWorkFolder) ? StoreWorkFolder : SteamWorkFolder;

    public static string? NextInitCommand(AircraftState state) => state.A320McduSubsystem switch
    {
        0 when state.A320McduPage is 1 or 22 => "Cpt_MCDU_LSK1L",
        1 when state.A320McduPage != 2 || state.A320McduInitMode != 0 => "Cpt_MCDU_INIT",
        1 => InitRequest,
        _ => null
    };

    public static bool MatchesTabletAirports(AircraftState state, ImportedFlightPlan plan) =>
        string.Equals(DecodeAirport(state.A320TabletOriginFirst, state.A320TabletOriginSecond),
            plan.OriginIcao, StringComparison.OrdinalIgnoreCase)
        && string.Equals(DecodeAirport(state.A320TabletDestinationFirst, state.A320TabletDestinationSecond),
            plan.DestinationIcao, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(plan.OriginIcao)
        && !string.IsNullOrWhiteSpace(plan.DestinationIcao);

    internal static bool ShouldRefreshTablet(AircraftState state, ImportedFlightPlan plan,
        bool initRequested, TimeSpan sinceRequest)
    {
        if (MatchesTabletAirports(state, plan)) return true;
        if (!initRequested) return false;
        // Allow the native INIT request to finish first. A previous flight's
        // airport pair can survive a simulator reset even with no FMGS error.
        return state.A320SimBriefError != 0 || sinceRequest >= TimeSpan.FromSeconds(12);
    }

    public static bool TabletHasAirportData(AircraftState state) =>
        state.A320TabletOriginFirst != 0 || state.A320TabletOriginSecond != 0
        || state.A320TabletDestinationFirst != 0 || state.A320TabletDestinationSecond != 0;

    public static bool ReceiptMatches(ImportedFlightPlan plan, string? workFolder = null)
    {
        if (!plan.GeneratedUtc.HasValue || !IsIcao(plan.OriginIcao) || !IsIcao(plan.DestinationIcao))
            return false;
        var timestamp = new DateTimeOffset(plan.GeneratedUtc.Value.ToUniversalTime()).ToUnixTimeSeconds();
        var folder = workFolder ?? WorkFolder;
        var routePath = Path.Combine(folder, "flightplans",
            $"{plan.OriginIcao}{plan.DestinationIcao}_INB_{timestamp.ToString(CultureInfo.InvariantCulture)}.fpl");
        try
        {
            using var stream = File.Open(Path.Combine(folder, "simbrief.xml"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 8 * 1024 * 1024
            });
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);
            var ofp = document.DocumentElement;
            if (ofp?.Name != "OFP"
                || !long.TryParse(Text(ofp, "params/time_generated"), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var generated)
                || generated != timestamp
                || !EqualsCode(ofp, "aircraft/icaocode", "A20N")
                || !EqualsCode(ofp, "origin/icao_code", plan.OriginIcao)
                || !EqualsCode(ofp, "destination/icao_code", plan.DestinationIcao)
                || !EqualsCode(ofp, "params/units", plan.Units)
                || !MatchesWeight(Text(ofp, "weights/payload"), plan.PayloadWeight)
                || !MatchesWeight(Text(ofp, "fuel/plan_ramp") is { Length: > 0 } ramp
                    ? ramp : Text(ofp, "fuel/plan_block"), plan.BlockFuel))
                return false;

            var routeHeader = File.ReadLines(routePath).Take(12).ToArray();
            return routeHeader.Contains($"ADEP {plan.OriginIcao}", StringComparer.OrdinalIgnoreCase)
                && routeHeader.Contains($"ADES {plan.DestinationIcao}", StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            // The aircraft can be writing a new receipt while preflight polls.
            return false;
        }
    }

    internal static IReadOnlyList<ImportedFlightPlanFix> ArrivalFixes(ImportedFlightPlan plan, string? folder = null)
    {
        if (plan.Navlog.Any(f => f.Stage == "DSC" && f.Latitude.HasValue && f.Longitude.HasValue))
            return plan.Navlog;
        if (plan.GeneratedUtc == null) return plan.Navlog;
        try
        {
            using var stream = File.Open(Path.Combine(folder ?? WorkFolder, "simbrief.xml"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 8 * 1024 * 1024
            });
            var doc = new XmlDocument { XmlResolver = null };
            doc.Load(reader);
            var ofp = doc.DocumentElement;
            if (ofp?.Name != "OFP" || !EqualsCode(ofp, "origin/icao_code", plan.OriginIcao)
                || !EqualsCode(ofp, "destination/icao_code", plan.DestinationIcao)
                || !EqualsCode(ofp, "aircraft/icaocode", "A20N")
                || Text(ofp, "params/time_generated") != new DateTimeOffset(plan.GeneratedUtc.Value.ToUniversalTime())
                    .ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)) return plan.Navlog;
            var fixes = new List<ImportedFlightPlanFix>();
            foreach (XmlElement fix in ofp.SelectNodes("navlog/fix")!)
            {
                if (!double.TryParse(Text(fix, "pos_lat"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                    || !double.TryParse(Text(fix, "pos_long"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)
                    || !int.TryParse(Text(fix, "altitude_feet"), out var altitude)) continue;
                fixes.Add(new ImportedFlightPlanFix { Identifier = Text(fix, "ident"), Stage = Text(fix, "stage"),
                    Latitude = lat, Longitude = lon, AltitudeFeet = altitude });
            }
            return fixes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return plan.Navlog;
        }
    }

    public static double? PlannedKilograms(double? value, string units) =>
        units.ToLowerInvariant() switch
        {
            "kg" or "kgs" => value,
            "lb" or "lbs" => value * 0.45359237,
            _ => null
        };

    private static string Text(XmlElement element, string path) =>
        element.SelectSingleNode(path)?.InnerText.Trim() ?? "";

    private static bool EqualsCode(XmlElement element, string path, string value) =>
        string.Equals(Text(element, path), value, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesWeight(string text, double? expected) =>
        !expected.HasValue || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight)
        && Math.Abs(weight - expected.Value) <= 1;

    internal static bool IsIcao(string value) =>
        value.Length == 4 && value.All(character => character is >= 'A' and <= 'Z');

    private static string DecodeAirport(double first, double second) =>
        DecodePair(first) + DecodePair(second);

    private static string DecodePair(double value)
    {
        if (!(value is >= 6565 and <= 9090) || value != Math.Truncate(value)) return "";
        var packed = (int)value;
        int left = packed / 100, right = packed % 100;
        return left is >= 'A' and <= 'Z' && right is >= 'A' and <= 'Z'
            ? new string(new[] { (char)left, (char)right })
            : "";
    }
}
