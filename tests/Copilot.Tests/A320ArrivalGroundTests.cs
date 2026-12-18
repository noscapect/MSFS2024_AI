using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.FullFlight;

namespace Copilot.Tests;

[TestClass]
public sealed class A320ArrivalGroundTests
{
    [TestMethod]
    public void RolloutExitContinuesPastTheRunwayHoldMarking()
    {
        var runway = new TaxiRunway(new(0, 1000), 0, 2000, 45, "36", "18");
        var nodes = new Dictionary<int, TaxiNode>
        {
            [0] = new(new(0, 1000), 1),
            [1] = new(new(40, 1020), 1),
            [2] = new(new(65, 1030), 2),
            [3] = new(new(106, 1045), 1)
        };
        var edges = new[]
        {
            new TaxiEdge(0, 1, 23, "A6", false, ""),
            new TaxiEdge(1, 2, 23, "A6", false, ""),
            new TaxiEdge(2, 3, 23, "A6", false, "")
        };
        var exit = A320ArrivalGroundRoute.FindExit(new(0, 870), 0, 35, "36", nodes, edges, new[] { runway });
        Assert.IsNotNull(exit);
        Assert.AreEqual("A6", exit!.Taxiway);
        Assert.AreEqual(nodes[3].Position, exit.Route.Legs.Last().End);
        Assert.IsNull(A320ArrivalGroundRoute.FindExit(new(0, 1010), 0, 15, "36", nodes, edges, new[] { runway }));
    }

    [TestMethod]
    public void StandRouteUsesGroundClearanceAndRejectsRunwayCrossing()
    {
        var clearance = A320TabletLoading.ParseArrivalTaxiClearance("Schiphol Ground, Taxi to Gate B36 via V1, V, B2. Good day.");
        Assert.IsNotNull(clearance);
        Assert.AreEqual("B36", clearance!.Stand);
        CollectionAssert.AreEqual(new[] { "V1", "V", "B2" }, clearance.Taxiways.ToArray());
        var nodes = new Dictionary<int, TaxiNode>
        {
            [1] = new(new(0, 0), 1),
            [2] = new(new(0, 60), 1),
            [3] = new(new(0, 120), 1),
            [4] = new(new(0, 180), 1),
            [-1] = new(new(0, 220), 1)
        };
        var edges = new[]
        {
            new TaxiEdge(1, 2, 23, "V1", false, ""),
            new TaxiEdge(2, 3, 23, "V", false, ""),
            new TaxiEdge(3, 4, 23, "B2", false, ""),
            new TaxiEdge(4, -1, 23, "", false, "")
        };
        var route = A320ArrivalGroundRoute.FindStand(new(0, 5), 0, clearance, -1, 0, nodes, edges, Array.Empty<TaxiRunway>());
        Assert.IsNotNull(route);
        Assert.AreEqual(nodes[-1].Position, route!.Position);
        var intersecting = new TaxiRunway(new(0, 90), 90, 2000, 30, "09", "27");
        Assert.IsNull(A320ArrivalGroundRoute.FindStand(new(0, 5), 0, clearance, -1, 0, nodes, edges, new[] { intersecting }));
        Assert.IsNull(A320TabletLoading.ParseArrivalTaxiClearance(
            "Taxi to gate B36 via V1, V, B2. Cross runway 18R."));
    }

    [TestMethod]
    public void TurnaroundEndsAfterDeboardingAndPreservesPoweredDeparture()
    {
        var steps = A320AirborneFlows.Turnaround.Steps;
        Assert.IsTrue(steps.Any(step => step.Id == "captain-engine-shutdown"));
        Assert.AreEqual("turnaround-deboarding", steps.Last().Id);
        Assert.IsFalse(steps.Any(step => step.Id == "secure-apu-master-off"));
        Assert.IsFalse(steps.Any(step => step.Id == "secure-battery-two-off"));
    }
}
