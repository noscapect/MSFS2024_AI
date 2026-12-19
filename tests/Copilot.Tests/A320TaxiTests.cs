using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.FullFlight;

namespace Copilot.Tests;

[TestClass]
public sealed class A320TaxiTests
{
    [TestMethod]
    public void SayIntentionsTaxiClearanceReadsHyphenatedTaxiwayNames()
    {
        var clearance = A320TabletLoading.ParseSayIntentionsTaxiClearance(
            "Taxi to holding point runway 25R via Inner four, Inner five, Inner six, Outer seven, Bravo-one. Information Sierra copied.");
        Assert.IsNotNull(clearance);
        Assert.AreEqual("25R", clearance!.Runway);
        CollectionAssert.AreEqual(new[] { "INN4", "INN5", "INN6", "OUT7", "B1" }, clearance.Taxiways.ToArray());

        var arrival = A320TabletLoading.ParseArrivalTaxiClearance(
            "Taxi to gate Bravo three-six via X-ray-one, Whiskey four-one.");
        Assert.IsNotNull(arrival);
        Assert.AreEqual("B36", arrival!.Stand);
        CollectionAssert.AreEqual(new[] { "X1", "W41" }, arrival.Taxiways.ToArray());
    }

    [TestMethod]
    public void SayIntentionsBrusselsClearanceStopsAtEchoSix()
    {
        var clearance = A320TabletLoading.ParseSayIntentionsTaxiClearance(
            "Taxi to holding point runway 19 via Inner Four, Inner Five, Inner Six, Echo Six, Foxtrot Five, Whiskey Four, Whiskey Four One; hold short of runway 19 at Echo Six.");
        Assert.IsNotNull(clearance);
        Assert.AreEqual("19", clearance.Runway);
        Assert.AreEqual("E6", clearance.HoldTaxiway);
        CollectionAssert.AreEqual(new[] { "INN4", "INN5", "INN6", "E6" }, clearance.Taxiways.ToArray());
    }

    [TestMethod]
    public void SayIntentionsTaxiRouteKeepsTheAssignedRunwayAndRejectsCrossings()
    {
        var clearance = A320TabletLoading.ParseSayIntentionsTaxiClearance(
            "Taxi to runway 27 right via A, B2, hold short of runway 27 right.");
        Assert.IsNotNull(clearance);
        Assert.AreEqual("27R", clearance.Runway);
        CollectionAssert.AreEqual(new[] { "A", "B2" }, clearance.Taxiways.ToArray());
        Assert.IsNull(A320TabletLoading.ParseSayIntentionsTaxiClearance(
            "Taxi to runway 27 right via A, B2, cross runway 27 left."));
        Assert.IsNull(A320TabletLoading.ParseSayIntentionsTaxiClearance("Taxi to runway 27 right."));
    }

    [TestMethod]
    public void TaxiSteeringMapsToTheA320NoseWheelDirection()
    {
        Assert.AreEqual(5734, A320TaxiController.SteeringAxis(-0.35));
        Assert.AreEqual(-5734, A320TaxiController.SteeringAxis(0.35));
        Assert.AreEqual(0, A320TaxiController.SteeringAxis(0));
    }

    [TestMethod]
    public void TaxiThrottleUsesBothCalibratedIdleDetentsAndLimitsPositiveTravel()
    {
        var throttle = A320TaxiThrottle.Parse(new[]
        {
            "[axis_1]", "idle_min = -0.55", "idle_max = -0.45", "climb_min = -0.05",
            "[axis_2]", "idle_min = -0.61", "idle_max = -0.51", "climb_min = -0.09"
        });
        Assert.IsNotNull(throttle);
        var idle = throttle!.Commands(0);
        Assert.AreEqual((-8192, -9174), idle);
        var taxi = throttle.Commands(A320TaxiThrottle.MaximumTaxiDemand);
        Assert.IsTrue(taxi.First > idle.First && taxi.First < -4500);
        Assert.IsTrue(taxi.Second > idle.Second && taxi.Second < -4500);
        var rolling = throttle.Commands(A320TaxiThrottle.MaximumRollingDemand);
        Assert.IsTrue(rolling.First > taxi.First && rolling.Second > taxi.Second);
        Assert.AreEqual(idle, throttle.Commands(1));
        Assert.IsNull(A320TaxiThrottle.Parse(new[] { "[axis_1]", "idle_min=-0.55", "idle_max=-0.45", "climb_min=0" }));
    }

    [TestMethod]
    public void TakeoffThrottleUsesEachAxisFlexCalibration()
    {
        var throttle = A320TaxiThrottle.Parse(new[]
        {
            "[axis_1]", "idle_min=-0.55", "idle_max=-0.45", "climb_min=-0.05", "climb_max=0.05",
            "flexmct_min=0.45", "flexmct_max=0.55", "toga_min=0.95", "toga_max=1",
            "[axis_2]", "idle_min=-0.61", "idle_max=-0.51", "climb_min=-0.09", "climb_max=0.01",
            "flexmct_min=0.30", "flexmct_max=0.45", "toga_min=0.95", "toga_max=1"
        });
        Assert.IsNotNull(throttle);
        Assert.IsTrue(throttle.CalibratedForTakeoff);
        Assert.IsTrue(throttle.CalibratedForFlex);
        Assert.AreEqual((8192, 6144), throttle.FlexCommands());
        Assert.AreEqual((15973, 15973), throttle.TakeoffCommands());
    }

    [TestMethod]
    public void HeathrowHoldStopsBeforeTheSameRunwayCrossing()
    {
        const string instruction = "KLM 1701 , taxi to and hold short of runway 27R using taxiway B L21 A A3 A2 cross runway 27R A1. Contact tower on 118.705 when ready.";
        var clearance = A320TabletLoading.ParseDepartureTaxiClearance(instruction);
        Assert.AreEqual("27R", clearance?.Runway);
        CollectionAssert.AreEqual(new[] { "B", "L21", "A", "A3", "A2" }, clearance!.Taxiways.ToArray());
        Assert.IsNull(A320TabletLoading.ParseDepartureTaxiClearance(instruction.Replace("cross runway 27R", "cross runway 27L")));
        Assert.IsNull(A320TabletLoading.ParseDepartureTaxiClearance(instruction + " Cross runway 09L."));
        var nodes = new Dictionary<int, TaxiNode>
        {
            [0] = new(new TaxiPosition(0, 0), 2),
            [1] = new(new TaxiPosition(0, 30), 1),
            [2] = new(new TaxiPosition(0, 55), 1)
        };
        var legs = new[] { new TaxiLeg(new TaxiPosition(0, -24), nodes[0].Position, 25),
            new TaxiLeg(nodes[0].Position, nodes[1].Position, 25), new TaxiLeg(nodes[1].Position, nodes[2].Position, 25) };
        var edges = new[] { new TaxiEdge(0, 1, 25, "A3", false, ""), new TaxiEdge(1, 2, 25, "A2", false, "") };
        Assert.IsTrue(A320TaxiRoute.EntryMatches(legs, 0, 2, clearance.Taxiways, nodes, edges.ToLookup(e => e.Start)));
        edges[1] = edges[1] with { Name = "A1" };
        Assert.IsFalse(A320TaxiRoute.EntryMatches(legs, 0, 2, clearance.Taxiways, nodes, edges.ToLookup(e => e.Start)));
    }

    [TestMethod]
    public void ReadsNamedHoldShortClearanceAndRejectsRunwayCrossing()
    {
        var clearance = A320TabletLoading.ParseDepartureTaxiClearance(
            "KLM 1701, taxi to and hold short of runway 07R via taxiway IN4 IN5 IN8 IN9 IN10 Z. Contact tower when ready.");
        Assert.AreEqual("07R", clearance?.Runway);
        CollectionAssert.AreEqual(new[] { "IN4", "IN5", "IN8", "IN9", "IN10", "Z" }, clearance!.Taxiways.ToArray());
        Assert.IsNull(A320TabletLoading.ParseDepartureTaxiClearance(
            "Taxi to and hold short of runway 07R via taxiway A B. Cross runway 01."));
        Assert.AreEqual(6000, A320TabletLoading.ParseInitialIfrAltitude(
            "KLM 1701, is cleared to Schiphol. Climb via SID maintain 6,000 ft. Expect 15,000 ft ten minutes after departure."));
    }

    [TestMethod]
    public void AddsThrustForSustainedLowSpeedAndDropsTheBoostNearTheHold()
    {
        var route = new A320TaxiRoute("07R", new[]
        {
            new TaxiLeg(new TaxiPosition(0, 0), new TaxiPosition(0, 500), 25)
        }, new TaxiPosition(0, 524));
        var driver = new A320TaxiController(route);
        var now = DateTime.UtcNow;
        var initial = driver.Update(new TaxiPosition(0, 10), 0, 5, 5, now);
        Assert.AreEqual(0.13, initial.Throttle, 0.001);
        var rolling = initial;
        for (var index = 1; index <= 16; index++)
            rolling = driver.Update(new TaxiPosition(0, 10 + index * 1.3), 0, 5, 5, now.AddSeconds(index * 0.5));
        Assert.AreEqual(A320TaxiThrottle.MaximumRollingDemand, rolling.Throttle, 0.001);
        var approach = driver.Update(new TaxiPosition(0, 480), 0, 9, 9, now.AddSeconds(8.5));
        Assert.AreEqual(0, approach.Throttle);
        Assert.IsTrue(approach.Brake > 0);
    }

    [TestMethod]
    public void ContinuesOnTheNextTaxiwayAfterPassingAShortConnector()
    {
        var start = new TaxiPosition(0, 0);
        var connector = new TaxiPosition(0.7, 0.9);
        var next = new TaxiPosition(14.9, 7.7);
        var route = new A320TaxiRoute("19", new[]
        {
            new TaxiLeg(start, connector, 13),
            new TaxiLeg(connector, next, 25),
            new TaxiLeg(next, new TaxiPosition(39.9, 19), 25)
        }, new TaxiPosition(63, 29));
        var driver = new A320TaxiController(route);
        var control = driver.Update(new TaxiPosition(5, 3.3), 60, 5.5, 5.5, DateTime.UtcNow);
        Assert.IsNull(control.Error);
        Assert.IsTrue(Math.Abs(control.Steering) < 0.35);

        driver = new A320TaxiController(route);
        Assert.IsNotNull(driver.Update(new TaxiPosition(8, -9), 160, 5, 5, DateTime.UtcNow).Error);
    }

    [TestMethod]
    public void UsesClearedTaxiwaysAndStopsBeforeTheHoldLine()
    {
        var nodes = new Dictionary<int, TaxiNode>
        {
            [0] = new(new TaxiPosition(0, 0), 1),
            [1] = new(new TaxiPosition(0, 100), 1),
            [2] = new(new TaxiPosition(0, 200), 2)
        };
        var edges = new[] { new TaxiEdge(0, 1, 25, "A", false, ""), new TaxiEdge(1, 2, 25, "B", false, "") };
        var runway = new TaxiRunway(new TaxiPosition(500, 300), 90, 1000, 45, "09", "27");
        var route = A320TaxiRoute.Plan(new TaxiPosition(0, 5), 0, nodes, edges, new[] { runway },
            new A320TaxiClearance("09", new[] { "A", "B" }), out _);
        Assert.IsNotNull(route);
        Assert.AreEqual(176.0, route!.Legs.Last().End.North, 0.01);
        Assert.IsNull(A320TaxiRoute.Plan(new TaxiPosition(0, 5), 0, nodes, edges, new[] { runway },
            new A320TaxiClearance("09", new[] { "A", "C" }), out _));
        var driver = new A320TaxiController(route);
        var now = DateTime.UtcNow;
        Assert.IsTrue(driver.Update(new TaxiPosition(0, 5), 0, 0, 0, now).Throttle > 0);
        Assert.IsFalse(driver.Update(new TaxiPosition(0, 100), 0, 5, 5, now).AtHold);
        var stop = driver.Update(new TaxiPosition(0, 174), 0, 0.2, 0.2, now);
        Assert.IsTrue(stop.AtHold);
        Assert.AreEqual(1.0, stop.Brake);
        Assert.IsNotNull(driver.Update(new TaxiPosition(20, 175), 0, 2, 2, now).Error);
    }

    [TestMethod]
    public void ReconcilesSceneryAliasesAndMultipleShortTaxiwayLinks()
    {
        var nodes = new Dictionary<int, TaxiNode>
        {
            [0] = new(new TaxiPosition(0, 0), 1),
            [1] = new(new TaxiPosition(0, 50), 1),
            [2] = new(new TaxiPosition(0, 85), 1),
            [3] = new(new TaxiPosition(0, 125), 1),
            [4] = new(new TaxiPosition(0, 200), 2)
        };
        var edges = new[]
        {
            new TaxiEdge(0, 1, 25, "IN4", false, ""),
            new TaxiEdge(1, 2, 25, "", false, ""),
            new TaxiEdge(2, 3, 25, "LINK", false, ""),
            new TaxiEdge(3, 4, 25, "A6", false, "")
        };
        var runway = new TaxiRunway(new TaxiPosition(500, 300), 90, 1000, 45, "09", "27");
        var clearance = new A320TaxiClearance("09", new[] { "INN4", "A6" }, "A6");
        var route = A320TaxiRoute.Plan(new TaxiPosition(0, 5), 0, nodes, edges, new[] { runway }, clearance,
            out var reason, pavedStart: true);
        Assert.IsNotNull(route, reason);
        Assert.AreEqual(176.0, route!.Legs.Last().End.North, 0.01);
        edges[2] = edges[2] with { Runway = true };
        Assert.IsNull(A320TaxiRoute.Plan(new TaxiPosition(0, 5), 0, nodes, edges, new[] { runway },
            clearance, out _, pavedStart: true));
    }

    [TestMethod]
    public void PavedPushbackEndpointCanJoinClearanceAndStopAtHoldWithoutLineup()
    {
        var nodes = new Dictionary<int, TaxiNode>
        {
            [0] = new(new TaxiPosition(0, 0), 1),
            [1] = new(new TaxiPosition(0, 100), 1),
            [2] = new(new TaxiPosition(0, 200), 5)
        };
        var edges = new[] { new TaxiEdge(0, 1, 25, "A", false, ""), new TaxiEdge(1, 2, 25, "B", false, "") };
        var runway = new TaxiRunway(new TaxiPosition(1000, 300), 90, 2000, 45, "09", "27");
        var clearance = new A320TaxiClearance("09", new[] { "A", "B" });
        var aircraft = new TaxiPosition(-21, 15);
        A320TaxiRoute? Plan(TaxiPosition start, double heading, bool paved, bool holdOnly) =>
            A320TaxiRoute.Plan(start, heading, nodes, edges, new[] { runway }, clearance, out _,
                requireRunwayEntry: true, pavedStart: paved, allowHoldOnly: holdOnly);

        Assert.IsNull(Plan(aircraft, 60, paved: false, holdOnly: true));
        Assert.IsNull(Plan(aircraft, 60, paved: true, holdOnly: false));
        Assert.IsNull(Plan(aircraft with { East = -25 }, 60, paved: true, holdOnly: true));
        var route = Plan(aircraft, 60, paved: true, holdOnly: true);
        Assert.IsNotNull(route);
        Assert.IsTrue(route!.StartsOutsideTaxiway);
        Assert.AreEqual(aircraft, route.Legs.First().Start);
        Assert.AreEqual(nodes[2].Position, route.HoldLine);
        Assert.AreEqual(176.0, route.Legs.Last().End.North, 0.01);
    }

    [TestMethod]
    public void ClearedRouteContinuesPastAnIntermediateIlsMarkerToTheActualHold()
    {
        var nodes = new Dictionary<int, TaxiNode>
        {
            [0] = new(new TaxiPosition(0, 0), 1),
            [1] = new(new TaxiPosition(0, 100), 6),
            [2] = new(new TaxiPosition(0, 155), 1),
            [3] = new(new TaxiPosition(0, 200), 5)
        };
        var edges = new[]
        {
            new TaxiEdge(0, 1, 25, "OUT1", false, ""),
            new TaxiEdge(1, 2, 25, "B10", false, ""),
            new TaxiEdge(2, 3, 25, "B10", false, "")
        };
        var runway = new TaxiRunway(new TaxiPosition(1000, 260), 90, 2000, 45, "09", "27");
        var clearance = new A320TaxiClearance("09", new[] { "OUT1", "B10" });
        var route = A320TaxiRoute.Plan(new TaxiPosition(0, 5), 0, nodes, edges, new[] { runway }, clearance, out _);
        Assert.IsNotNull(route);
        Assert.AreEqual(nodes[3].Position, route!.HoldLine);
        nodes[1] = nodes[1] with { Type = 5 };
        Assert.IsNull(A320TaxiRoute.Plan(new TaxiPosition(0, 5), 0, nodes, edges, new[] { runway }, clearance, out _));
    }
}
