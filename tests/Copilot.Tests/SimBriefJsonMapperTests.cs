using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot.SimBrief;

namespace Copilot.Tests;

[TestClass]
public sealed class SimBriefJsonMapperTests
{
    private const string OfpJson = """
    {
      "params": { "time_generated": "1752500000", "units": "kgs", "airac": "2507" },
      "general": {
        "icao_airline": "KLM", "flight_number": "1234", "route": "NORKU N873 BETUS",
        "route_navigraph": "NORKU N873 BETUS", "sid_ident": "NORK2S",
        "sid_trans": "NORKU", "star_ident": "BETU2A", "star_trans": "BETUS",
        "initial_altitude": "35000", "costindex": "18"
      },
      "aircraft": { "icaocode": "A20N", "reg": "PH-ABC", "max_passengers": "180" },
      "origin": { "icao_code": "EHAM", "plan_rwy": "24", "trans_alt": "3000", "trans_level": "4500" },
      "destination": { "icao_code": "EBBR", "plan_rwy": "25L", "trans_alt": "4500", "trans_level": "5500" },
      "alternate": { "icao_code": "EHEH" },
      "fuel": { "taxi": "250", "plan_takeoff": "7873", "plan_ramp": "8123", "plan_landing": "4200" },
      "navlog": { "fix": [{
        "ident": "NORKU", "name": "NORKU", "type": "wpt", "stage": "CLB",
        "via_airway": "NORK2S", "icao_region": "EH", "pos_lat": "52.1234",
        "pos_long": "4.5678", "altitude_feet": "12000", "is_sid_star": "1"
      }]},
      "weights": {
        "pax_count": "166", "pax_count_actual": "164",
        "bag_count": "166", "bag_count_actual": "160",
        "pax_weight": "84", "bag_weight": "20", "freight_added": "600",
        "cargo": "3800", "payload": "17576", "oew": "42100",
        "est_zfw": "59676", "est_ramp": "67799", "est_tow": "67549", "est_ldw": "63876"
      },
      "tlr": { "takeoff": { "speeds_v1": "137", "speeds_vr": "139", "speeds_v2": "143", "flap_setting": "1+F" } }
    }
    """;

    [TestMethod]
    public void Parse_NormalizesUsefulDispatchAndTlrValues()
    {
        var imported = new DateTime(2026, 7, 15, 12, 0, 0, DateTimeKind.Utc);
        var plan = SimBriefJsonMapper.Parse(OfpJson, imported);

        Assert.AreEqual("KLM1234", plan.FlightNumber);
        Assert.AreEqual("A20N", plan.AircraftIcao);
        Assert.AreEqual("EHAM", plan.OriginIcao);
        Assert.AreEqual("EBBR", plan.DestinationIcao);
        Assert.AreEqual(35000, plan.CruiseAltitudeFeet);
        Assert.AreEqual(3000, plan.TransitionAltitudeFeet);
        Assert.AreEqual(4500, plan.OriginTransitionLevelFeet);
        Assert.AreEqual(4500, plan.DestinationTransitionAltitudeFeet);
        Assert.AreEqual(5500, plan.DestinationTransitionLevelFeet);
        Assert.AreEqual("NORK2S", plan.SidIdentifier);
        Assert.AreEqual("NORKU", plan.SidTransition);
        Assert.AreEqual("BETU2A", plan.StarIdentifier);
        Assert.AreEqual("BETUS", plan.StarTransition);
        Assert.AreEqual("NORKU N873 BETUS", plan.NavigraphRoute);
        Assert.AreEqual(137, plan.TakeoffV1Knots);
        Assert.AreEqual(139, plan.TakeoffVrKnots);
        Assert.AreEqual(143, plan.TakeoffV2Knots);
        Assert.AreEqual("1+F", plan.TakeoffFlaps);
        Assert.AreEqual(8123d, plan.BlockFuel);
        Assert.AreEqual(250d, plan.TaxiFuel);
        Assert.AreEqual(7873d, plan.TakeoffFuel);
        Assert.AreEqual(4200d, plan.LandingFuel);
        Assert.AreEqual(164, plan.PassengerCount);
        Assert.AreEqual(180, plan.MaximumPassengerCount);
        Assert.AreEqual(160, plan.BaggageCount);
        Assert.AreEqual(84d, plan.PassengerWeight);
        Assert.AreEqual(20d, plan.BaggageWeight);
        Assert.AreEqual(600d, plan.FreightWeight);
        Assert.AreEqual(3800d, plan.CargoWeight);
        Assert.AreEqual(17576d, plan.PayloadWeight);
        Assert.AreEqual(42100d, plan.OperatingEmptyWeight);
        Assert.AreEqual(59676d, plan.ZeroFuelWeight);
        Assert.AreEqual(67799d, plan.RampWeight);
        Assert.AreEqual(67549d, plan.TakeoffWeight);
        Assert.AreEqual(63876d, plan.LandingWeight);
        Assert.AreEqual(imported, plan.ImportedUtc);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1752500000).UtcDateTime, plan.GeneratedUtc);
        Assert.AreEqual(1, plan.Navlog.Count);
        Assert.AreEqual("NORKU", plan.Navlog[0].Identifier);
        Assert.AreEqual("NORK2S", plan.Navlog[0].ViaAirway);
        Assert.AreEqual(52.1234, plan.Navlog[0].Latitude);
        Assert.AreEqual(4.5678, plan.Navlog[0].Longitude);
        Assert.AreEqual(12000, plan.Navlog[0].AltitudeFeet);
        Assert.IsTrue(plan.Navlog[0].IsSidStar);
    }

    [TestMethod]
    public void Parse_JsonV2TimestampAndCoordinatesAreCultureIndependent()
    {
        var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("nl-NL");
            var plan = SimBriefJsonMapper.Parse("""
                {
                  "params": { "time_generated": "2026-11-21T22:32:36Z" },
                  "origin": { "pos_lat": 52.3086, "pos_long": "4.7639" }
                }
                """, DateTime.UtcNow);

            Assert.AreEqual(new DateTime(2026, 11, 21, 22, 32, 36, DateTimeKind.Utc), plan.GeneratedUtc);
            Assert.AreEqual(52.3086, plan.OriginLatitudeDegrees);
            Assert.AreEqual(4.7639, plan.OriginLongitudeDegrees);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [TestMethod]
    public void Parse_MissingOptionalFieldsRemainEmpty()
    {
        var plan = SimBriefJsonMapper.Parse(
            "{\"params\":{},\"general\":{},\"aircraft\":{},\"origin\":{},\"destination\":{}}",
            DateTime.UtcNow);

        Assert.IsNull(plan.TakeoffV1Knots);
        Assert.IsNull(plan.TransitionAltitudeFeet);
        Assert.AreEqual("", plan.AlternateIcao);
        Assert.AreEqual(0, plan.Navlog.Count);
    }
}
