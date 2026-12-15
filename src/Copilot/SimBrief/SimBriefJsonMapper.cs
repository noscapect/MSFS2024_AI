using System.Collections;
using System.Globalization;
using System.Web.Script.Serialization;

namespace Msfs2024Ai.Copilot.SimBrief;

internal static class SimBriefJsonMapper
{
    public static ImportedFlightPlan Parse(string json, DateTime importedUtc)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("SimBrief returned an empty response.");
        }

        var root = new JavaScriptSerializer
        {
            MaxJsonLength = 8 * 1024 * 1024,
            RecursionLimit = 256
        }.DeserializeObject(json) as IDictionary<string, object>
            ?? throw new InvalidDataException("SimBrief returned invalid JSON.");

        if (Text(root, "fetch", "status").Equals("Error", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                Text(root, "fetch", "message") is { Length: > 0 } message
                    ? message
                    : "SimBrief could not find a generated flight plan.");
        }

        var result = new ImportedFlightPlan
        {
            ImportedUtc = importedUtc,
            GeneratedUtc = Timestamp(root, "params", "time_generated"),
            Airac = Text(root, "params", "airac"),
            Units = Text(root, "params", "units"),
            FlightNumber = CombineFlightNumber(
                Text(root, "general", "icao_airline"),
                Text(root, "general", "flight_number")),
            AircraftIcao = Text(root, "aircraft", "icaocode").ToUpperInvariant(),
            AircraftRegistration = Text(root, "aircraft", "reg"),
            OriginIcao = Text(root, "origin", "icao_code").ToUpperInvariant(),
            OriginLatitudeDegrees = Number(root, "origin", "pos_lat"),
            OriginLongitudeDegrees = Number(root, "origin", "pos_long"),
            DestinationIcao = Text(root, "destination", "icao_code").ToUpperInvariant(),
            DestinationLatitudeDegrees = Number(root, "destination", "pos_lat"),
            DestinationLongitudeDegrees = Number(root, "destination", "pos_long"),
            DestinationElevationFeet = Integer(root, "destination", "elevation"),
            AlternateIcao = Text(root, "alternate", "icao_code").ToUpperInvariant(),
            OriginRunway = Text(root, "origin", "plan_rwy").ToUpperInvariant(),
            DestinationRunway = Text(root, "destination", "plan_rwy").ToUpperInvariant(),
            Route = FirstText(root,
                new[] { "general", "route_ifps" },
                new[] { "general", "route" }),
            NavigraphRoute = Text(root, "general", "route_navigraph"),
            SidIdentifier = Text(root, "general", "sid_ident").ToUpperInvariant(),
            SidTransition = Text(root, "general", "sid_trans").ToUpperInvariant(),
            StarIdentifier = Text(root, "general", "star_ident").ToUpperInvariant(),
            StarTransition = Text(root, "general", "star_trans").ToUpperInvariant(),
            CruiseAltitudeFeet = Integer(root, "general", "initial_altitude"),
            CostIndex = Integer(root, "general", "costindex"),
            TransitionAltitudeFeet = Integer(root, "origin", "trans_alt"),
            OriginTransitionLevelFeet = Integer(root, "origin", "trans_level"),
            DestinationTransitionAltitudeFeet = Integer(
                root,
                "destination",
                "trans_alt"),
            DestinationTransitionLevelFeet = Integer(
                root,
                "destination",
                "trans_level"),
            BlockFuel = Number(root, "fuel", "plan_ramp")
                        ?? Number(root, "fuel", "plan_block"),
            TaxiFuel = Number(root, "fuel", "taxi"),
            TakeoffFuel = Number(root, "fuel", "plan_takeoff"),
            LandingFuel = Number(root, "fuel", "plan_landing"),
            PassengerCount = Integer(root, "weights", "pax_count_actual")
                             ?? Integer(root, "weights", "pax_count")
                             ?? Integer(root, "general", "passengers"),
            MaximumPassengerCount = Integer(root, "aircraft", "max_passengers"),
            BaggageCount = Integer(root, "weights", "bag_count_actual")
                           ?? Integer(root, "weights", "bag_count"),
            PassengerWeight = Number(root, "weights", "pax_weight"),
            BaggageWeight = Number(root, "weights", "bag_weight"),
            FreightWeight = Number(root, "weights", "freight_added"),
            CargoWeight = Number(root, "weights", "cargo"),
            PayloadWeight = Number(root, "weights", "payload"),
            OperatingEmptyWeight = Number(root, "weights", "oew"),
            ZeroFuelWeight = Number(root, "weights", "est_zfw"),
            RampWeight = Number(root, "weights", "est_ramp"),
            TakeoffWeight = Number(root, "weights", "est_tow"),
            LandingWeight = Number(root, "weights", "est_ldw")
        };

        result.TakeoffV1Knots = FindInteger(root, "speeds_v1", "v1");
        result.TakeoffVrKnots = FindInteger(root, "speeds_vr", "vr");
        result.TakeoffV2Knots = FindInteger(root, "speeds_v2", "v2");
        result.TakeoffFlaps = FindText(root, "flap_setting", "flaps");
        result.Navlog = Navlog(root);
        return result;
    }

    private static List<ImportedFlightPlanFix> Navlog(
        IDictionary<string, object> root)
    {
        var fixes = Value(root, new[] { "navlog", "fix" }) ?? Value(root, new[] { "navlog" });
        if (fixes is not IEnumerable items || fixes is string)
        {
            return new List<ImportedFlightPlanFix>();
        }

        var result = new List<ImportedFlightPlanFix>();
        foreach (var item in items)
        {
            if (item is not IDictionary<string, object> values)
            {
                continue;
            }

            result.Add(new ImportedFlightPlanFix
            {
                Identifier = Text(values, "ident").ToUpperInvariant(),
                Name = Text(values, "name"),
                Type = Text(values, "type").ToUpperInvariant(),
                Stage = Text(values, "stage").ToUpperInvariant(),
                ViaAirway = Text(values, "via_airway").ToUpperInvariant(),
                IcaoRegion = Text(values, "icao_region").ToUpperInvariant(),
                Latitude = Number(values, "pos_lat"),
                Longitude = Number(values, "pos_long"),
                AltitudeFeet = Integer(values, "altitude_feet"),
                IsSidStar = Boolean(values, "is_sid_star")
            });
        }

        return result;
    }

    private static string CombineFlightNumber(string airline, string number) =>
        string.IsNullOrWhiteSpace(airline) ? number : $"{airline}{number}";

    private static string FirstText(
        IDictionary<string, object> root,
        params string[][] paths)
    {
        foreach (var path in paths)
        {
            var value = Text(root, path);
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return "";
    }

    private static string Text(IDictionary<string, object> root, params string[] path) =>
        Value(root, path)?.ToString()?.Trim() ?? "";

    private static int? Integer(IDictionary<string, object> root, params string[] path)
    {
        var value = Text(root, path).Replace(",", "");
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static double? Number(IDictionary<string, object> root, params string[] path)
    {
        var value = Convert.ToString(Value(root, path), CultureInfo.InvariantCulture)?.Replace(",", "");
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static bool Boolean(
        IDictionary<string, object> root,
        params string[] path)
    {
        var value = Text(root, path);
        return value.Equals("1", StringComparison.OrdinalIgnoreCase)
               || value.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    private static DateTime? Timestamp(IDictionary<string, object> root, params string[] path)
    {
        var value = Text(root, path);
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        return DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp)
            ? timestamp.UtcDateTime
            : null;
    }

    private static object? Value(object current, IReadOnlyList<string> path)
    {
        foreach (var segment in path)
        {
            if (current is not IDictionary<string, object> dictionary
                || !dictionary.TryGetValue(segment, out current!))
            {
                return null;
            }
        }
        return current;
    }

    private static int? FindInteger(object node, params string[] names)
    {
        var text = FindText(node, names);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            && result is >= 50 and <= 300
                ? result
                : null;
    }

    private static string FindText(object? node, params string[] names)
    {
        if (node is IDictionary<string, object> dictionary)
        {
            foreach (var name in names)
            {
                var pair = dictionary.FirstOrDefault(item =>
                    item.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
                var direct = pair.Value?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(direct)
                    && pair.Value is not IDictionary<string, object>
                    && pair.Value is not IEnumerable<object>)
                {
                    return direct!;
                }
            }
            foreach (var value in dictionary.Values)
            {
                var nested = FindText(value, names);
                if (!string.IsNullOrWhiteSpace(nested)) return nested;
            }
        }
        else if (node is IEnumerable enumerable && node is not string)
        {
            foreach (var item in enumerable)
            {
                var nested = FindText(item, names);
                if (!string.IsNullOrWhiteSpace(nested)) return nested;
            }
        }
        return "";
    }
}
