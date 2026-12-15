using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.SimBrief;

namespace Copilot.Tests;

[TestClass]
public sealed class A320NativeSimBriefTests
{
    [TestMethod]
    public void StaleBrusselsTabletRecoversAfterHeathrowInitWithoutAcceptingOldRoute()
    {
        var plan = new ImportedFlightPlan { OriginIcao = "EGLL", DestinationIcao = "EHAM" };
        var state = new AircraftState
        {
            A320TabletOriginFirst = 6966, A320TabletOriginSecond = 6682,
            A320TabletDestinationFirst = 6972, A320TabletDestinationSecond = 6577
        };
        bool Refresh(bool requested, int seconds) =>
            A320NativeSimBrief.ShouldRefreshTablet(state, plan, requested, TimeSpan.FromSeconds(seconds));
        Assert.IsFalse(Refresh(false, 60));
        Assert.IsFalse(Refresh(true, 11));
        Assert.IsTrue(Refresh(true, 12));
        Assert.IsFalse(A320NativeSimBrief.MatchesTabletAirports(state, plan));
        state.A320SimBriefError = 1;
        Assert.IsTrue(Refresh(true, 1));
        state.A320SimBriefError = 0;
        state.A320TabletOriginFirst = 6971;
        state.A320TabletOriginSecond = 7676;
        Assert.IsTrue(A320NativeSimBrief.MatchesTabletAirports(state, plan));
        Assert.IsTrue(Refresh(false, 0));
    }

    [TestMethod]
    public void EmptyTabletCanRecoverWithoutAnExplicitFmgsError()
    {
        var plan = new ImportedFlightPlan { OriginIcao = "EDDF", DestinationIcao = "LEMD" };
        Assert.IsTrue(A320NativeSimBrief.ShouldRefreshTablet(new AircraftState(), plan, true, TimeSpan.FromSeconds(15)));
    }
    [TestMethod]
    [DataRow("KLM 1701, descend to 3300 feet, QNH 1038.", 1038)]
    [DataRow("KLM 1701, QNH 998.", 998)]
    [DataRow("KLM 1701, descend to 3300 feet.", 0)]
    [DataRow("KLM 1701, QNH 3002.", 0)]
    public void ArrivalQnhReadsControllerPressureInHectopascals(string message, int expected) =>
        Assert.AreEqual(expected, A320TabletLoading.ReadArrivalQnh(message) ?? 0);

    [TestMethod]
    [DataRow("KLM 1701, proceed direct SPL.", true)]
    [DataRow("KLM 1701, cleared via SPL.", true)]
    [DataRow("KLM 1701, fly direct to the Schiphol VOR.", true)]
    [DataRow("KLM 1701, cleared ILS runway 06 approach.", false)]
    [DataRow("KLM 1701, cleared ILS runway 06 approach via SPL.", true)]
    [DataRow("KLM 1701, expect direct to SPL.", false)]
    [DataRow("KLM 1701, do not proceed direct SPL.", false)]
    [DataRow("KLM 1701, unable direct to SPL.", false)]
    [DataRow("KLM 1701, proceed direct SPL after RIVER.", false)]
    [DataRow("KLM 1701, proceed direct SPLIT.", false)]
    public void SchipholVorRequiresAnExplicitAtcInstruction(string message, bool expected) =>
        Assert.AreEqual(expected, A320TabletLoading.ClearsSchipholVor(message));

    [TestMethod]
    [DataRow("2 - [ Tune Brussels Clearance on 121.955 ]", "Tune Brussels Clearance on 121.955")]
    [DataRow("1 - Request IFR Clearance", "Request IFR Clearance")]
    [DataRow("0 - [Acknowledge IFR Clearance]", "Acknowledge IFR Clearance")]
    [DataRow("Request Pushback Clearance", "Request Pushback Clearance")]
    public void BuiltInAtcMatchesTheCurrentMenuLabel(string label, string expected) =>
        Assert.AreEqual(expected, A320TabletLoading.NormalizeAtcChoice(label));

    [TestMethod]
    [DataRow("KLM1701, pushback approved", true)]
    [DataRow("KLM 1701, pushback approved", true)]
    [DataRow("Kilo Lima Mike 1701, pushback approved", true)]
    [DataRow("PH-AKA, pushback approved", true)]
    [DataRow("Easy 11701, pushback approved", false)]
    [DataRow("Easy 9986, pushback approved", false)]
    public void BuiltInAtcRecognizesTheAircraftInTheTranscript(string transmission, bool expected) =>
        Assert.AreEqual(expected, A320TabletLoading.AtcCallsignPattern("KLM 1701|1701|PH-AKA").IsMatch(transmission));

    [TestMethod]
    [DataRow("121.66", 121660000)]
    [DataRow("121.660", 121660000)]
    [DataRow("118.055", 118055000)]
    [DataRow("109.500", 0)]
    public void BuiltInAtcComparesGroundFrequenciesInHertz(string label, int expected) =>
        Assert.AreEqual(expected, A320TabletLoading.AtcFrequencyHz(label));

    [TestMethod]
    public void BuiltInAtcReusesPushbackApprovalOnlyWhenTheCurrentMenuHasAdvanced()
    {
        const string approved = "BRUSSELS KLM 1701, Brussels Ground. Pushback approved.";
        const string denied = "BRUSSELS KLM 1701, pushback denied.";
        var taxi = new[] { "1 - [ Tune Brussels ATIS on 121.755 ]", "2 - Request Taxi IFR", "3 - [Ground Services]" };
        Assert.IsTrue(A320TabletLoading.HasCurrentPushbackApproval(taxi, new[] { approved }));
        Assert.IsFalse(A320TabletLoading.HasCurrentPushbackApproval(taxi, new[] { approved, denied }));
        Assert.IsFalse(A320TabletLoading.HasCurrentPushbackApproval(taxi, Array.Empty<string>()));
        Assert.IsFalse(A320TabletLoading.HasCurrentPushbackApproval(taxi.Append("4 - Request Pushback Clearance"), new[] { approved }));
        Assert.IsFalse(A320TabletLoading.HasCurrentPushbackApproval(taxi.Append("4 - Acknowledge Pushback Clearance"), new[] { approved }));
        Assert.IsFalse(A320TabletLoading.HasCurrentPushbackApproval(new[] { "1 - [Ground Services]" }, new[] { approved }));
    }

    [TestMethod]
    [DataRow(0, 1, 0, "Cpt_MCDU_LSK1L")]
    [DataRow(0, 22, 0, "Cpt_MCDU_LSK1L")]
    [DataRow(0, 2, 0, null)]
    [DataRow(1, 22, 0, "Cpt_MCDU_INIT")]
    [DataRow(1, 2, 1, "Cpt_MCDU_INIT")]
    [DataRow(1, 2, 0, "Cpt_MCDU_LSK2R")]
    public void InitRequestUsesTheActiveCaptainMcduPage(int subsystem, int page, int initMode, string? expected)
    {
        var state = new AircraftState
        {
            A320McduSubsystem = subsystem,
            A320McduPage = page,
            A320McduInitMode = initMode
        };
        Assert.AreEqual(expected, A320NativeSimBrief.NextInitCommand(state));
    }

    [TestMethod]
    public void TabletAirportReadbacksUseTheAircraftDecimalAsciiPairs()
    {
        var state = new AircraftState
        {
            A320TabletOriginFirst = 6966,
            A320TabletOriginSecond = 6682,
            A320TabletDestinationFirst = 6972,
            A320TabletDestinationSecond = 6577
        };
        var plan = new ImportedFlightPlan { OriginIcao = "EBBR", DestinationIcao = "EHAM" };
        Assert.IsTrue(A320NativeSimBrief.MatchesTabletAirports(state, plan));
        state.A320TabletDestinationSecond = 0;
        Assert.IsTrue(A320NativeSimBrief.TabletHasAirportData(state));
        Assert.IsFalse(A320NativeSimBrief.MatchesTabletAirports(state, plan));
    }

    [TestMethod]
    public void TabletLoadRequiresValidOfpWeightsAndIndependentAircraftReadbacks()
    {
        var plan = new ImportedFlightPlan
        {
            OriginIcao = "EBBR",
            DestinationIcao = "EHAM",
            Units = "lbs",
            PayloadWeight = 33920,
            BlockFuel = 7815,
            PassengerCount = 157
        };
        var load = A320TabletLoading.FromPlan(plan)!;
        Assert.IsNotNull(load);
        var state = new AircraftState { A320PayloadKg = 15384.66, FuelOnBoardKg = 3544.83, Title = "A320neo V2" };
        Assert.IsTrue(load.IsLoaded(state));
        state.FuelOnBoardKg = 499.58;
        Assert.IsFalse(load.IsLoaded(state));
        state.FuelOnBoardKg = 3544.83;
        state.A320PayloadKg = 0;
        Assert.IsFalse(load.IsLoaded(state));
        plan.PassengerCount = null;
        Assert.IsNull(A320TabletLoading.FromPlan(plan));
    }

    [TestMethod]
    public void NativeReceiptRequiresTheExactA20nOfpAndRouteFileWithMatchingWeights()
    {
        const long timestamp = 1795533041;
        var folder = Path.Combine(Path.GetTempPath(), $"vfo-a320-ofp-{Guid.NewGuid():N}");
        var routes = Directory.CreateDirectory(Path.Combine(folder, "flightplans"));
        try
        {
            var plan = new ImportedFlightPlan
            {
                OriginIcao = "EBBR",
                DestinationIcao = "EHAM",
                GeneratedUtc = DateTimeOffset.FromUnixTimeSeconds(timestamp).UtcDateTime,
                Units = "kgs",
                PayloadWeight = 15386,
                BlockFuel = 3545
            };
            const string xml = """
                <OFP><params><time_generated>1795533041</time_generated><units>kgs</units></params>
                <aircraft><icaocode>A20N</icaocode></aircraft><origin><icao_code>EBBR</icao_code></origin>
                <destination><icao_code>EHAM</icao_code></destination><weights><payload>15386</payload></weights>
                <fuel><plan_ramp>3545</plan_ramp></fuel></OFP>
                """;
            var cachePath = Path.Combine(folder, "simbrief.xml");
            File.WriteAllText(cachePath, xml);
            Assert.IsFalse(A320NativeSimBrief.ReceiptMatches(plan, folder));

            File.WriteAllText(Path.Combine(routes.FullName, $"EBBREHAM_INB_{timestamp}.fpl"),
                "AIRLINE KLM\nADEP EBBR\nADES EHAM\n");
            Assert.IsTrue(A320NativeSimBrief.ReceiptMatches(plan, folder));

            File.WriteAllText(cachePath, xml.Replace("A20N", "A21N"));
            Assert.IsFalse(A320NativeSimBrief.ReceiptMatches(plan, folder));
            File.WriteAllText(cachePath, xml.Replace("15386", "21320"));
            Assert.IsFalse(A320NativeSimBrief.ReceiptMatches(plan, folder));
            File.WriteAllText(cachePath, xml.Replace("1795533041", "1795300356"));
            Assert.IsFalse(A320NativeSimBrief.ReceiptMatches(plan, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
