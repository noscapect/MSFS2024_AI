using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Procedures;

namespace Copilot.Tests;

[TestClass]
public sealed class A320AirborneTests
{
    [TestMethod]
    public void NativeApproachReadbackAllowsAp2WithGenericApproachFlagsOff()
    {
        var data = new A320FlightSensors { Ap1Light = 1 };
        Assert.IsFalse(data.ApproachArmed);
        Assert.IsFalse(A320AirborneFlows.CanEngageArrivalAp2(data, tuned: true, cleared: true));

        data.NativeApproachButton = 1;
        Assert.IsTrue(data.ApproachArmed);
        Assert.IsTrue(A320AirborneFlows.CanEngageArrivalAp2(data, tuned: true, cleared: true));
        Assert.IsFalse(A320AirborneFlows.CanEngageArrivalAp2(data, tuned: false, cleared: true));
        Assert.IsFalse(A320AirborneFlows.CanEngageArrivalAp2(data, tuned: true, cleared: false));

        data.Ap2Light = 1;
        Assert.IsFalse(A320AirborneFlows.CanEngageArrivalAp2(data, tuned: true, cleared: true));
    }

    [TestMethod]
    public void SchipholApproachUsesPublishedFixAndPreservesAltitudeRestrictions()
    {
        var clear = A320TabletLoading.ReadArrivalClearance("Cleared ILS runway 18R approach, KLM 1701.", true)!;
        var restricted = A320TabletLoading.ReadArrivalClearance("Maintain 4,100 feet until established, cleared ILS runway 18R approach.", true)!;
        Assert.AreEqual(2000, A320AirborneFlows.InterceptTarget(7, 2000, 12, 8, 4100, 4100, clear.AltitudeRestricted, false));
        Assert.IsNull(A320AirborneFlows.InterceptTarget(7, 2000, 12, 8, 4100, 4100, restricted.AltitudeRestricted, false));
        Assert.IsNull(A320AirborneFlows.InterceptTarget(7, 2000, 6.7, 8, 4100, 4100, false, false));
        Assert.IsNull(A320AirborneFlows.InterceptTarget(7, 2000, 14, 8, 4100, 4100, false, true));
        Assert.IsNull(A320AirborneFlows.InterceptTarget(7, null, 14, 8, 4100, 4100, false, false));
        Assert.IsNull(A320AirborneFlows.InterceptTarget(7, 2000, 14, 100, 4100, 4100, false, false));
        Assert.AreEqual(2600, A320AirborneFlows.InterceptTarget(7, 2585, 16, 10, 4100, 4100, false, false));
        Assert.AreEqual(7300, A320AirborneFlows.InterceptTarget(5100, 7300, 17, 15, 9400, 9400, false, false));
    }

    [TestMethod]
    public void IndependentIlsReceiverCanCaptureWhileBothVorRadiosTrackOtherStations()
    {
        var state = new Msfs2024Ai.Copilot.AircraftState { Nav1ActiveFrequencyMhz = 113.30, Nav2ActiveFrequencyMhz = 113.95,
            Nav1HasLocalizer = true, Nav1HasGlideslope = true };
        var sensors = new A320FlightSensors { Nav3Mhz = 110.10, Nav3Loc = 1, Nav3Gs = 1 };
        var hz = A320TabletLoading.NormalizeIlsHz(110099998);
        Assert.AreEqual(110100000, hz);
        Assert.AreEqual(110550000, A320TabletLoading.NormalizeIlsHz(110550003));
        Assert.AreEqual((true, true, true), Msfs2024Ai.Copilot.CopilotService.ReadIlsReceivers(state, sensors, hz));
        sensors.Nav3Loc = 0;
        Assert.AreEqual((true, false, false), Msfs2024Ai.Copilot.CopilotService.ReadIlsReceivers(state, sensors, hz));
        sensors.Nav3Mhz = 109.50;
        Assert.AreEqual((false, false, false), Msfs2024Ai.Copilot.CopilotService.ReadIlsReceivers(state, sensors, hz));
    }

    [TestMethod]
    public void ArrivalQnhAllowsOneHundredFootOffsetOnlyOnClearedApproach()
    {
        Assert.IsTrue(A320AirborneFlows.ReachArrivalQnh(4000, 4109, 4100, true, 6.7));
        Assert.IsFalse(A320AirborneFlows.ReachArrivalQnh(4000, 4109, 4100, false, 6.7));
        Assert.IsFalse(A320AirborneFlows.ReachArrivalQnh(4000, 5100, 4100, true, 6.7));
        Assert.IsFalse(A320AirborneFlows.ReachArrivalQnh(4000, 4100, 4100, true, 50));
        Assert.IsTrue(A320AirborneFlows.ReachArrivalQnh(4000, 4010, 3000, false, null));
    }

    [TestMethod]
    public void ApproachNeedsTunedLocalizerAndClearanceAndDoesNotToggleAnArmedApproach()
    {
        Assert.IsTrue(A320AirborneFlows.CanArmIls(true, true, true, 14, 30, false, false));
        Assert.IsFalse(A320AirborneFlows.CanArmIls(false, true, true, 14, 30, false, false));
        Assert.IsFalse(A320AirborneFlows.CanArmIls(true, false, true, 14, 30, false, false));
        Assert.IsFalse(A320AirborneFlows.CanArmIls(true, true, false, 14, 30, false, false));
        Assert.IsFalse(A320AirborneFlows.CanArmIls(true, true, true, 14, 30, true, false));
        Assert.IsFalse(A320AirborneFlows.CanArmIls(true, true, true, 14, 30, false, true));
    }

    [TestMethod]
    public void EarlyDescentClearanceDoesNotStartApproachDuringClimb()
    {
        Assert.IsFalse(A320AirborneFlows.CanEnterArrival(false, 83.8, 1200, true, true));
        Assert.IsFalse(A320AirborneFlows.CanEnterArrival(false, 83.8, -900, true, false));
        Assert.IsFalse(A320AirborneFlows.CanEnterArrival(false, 30, 1200, false, true));
        Assert.IsTrue(A320AirborneFlows.CanEnterArrival(false, 30, -900, true, false));
        Assert.IsTrue(A320AirborneFlows.CanEnterArrival(true, 85, 0, true, false));
        Assert.IsFalse(A320AirborneFlows.CanEnterArrival(true, 85, 0, false, false));
        var state = new Msfs2024Ai.Copilot.AircraftState { Title = "A320neo V2", IndicatedAltitudeFeet = 9755,
            IndicatedAirspeedKnots = 222, ApproachDistanceToTouchdownNm = 83.8 };
        var gate = A320ProcedureLibrary.ApproachAndLanding.Steps.Single(step => step.Id == "approach-config-start");
        Assert.IsFalse(gate.IsComplete(state));
        state.ApproachDistanceToTouchdownNm = 15;
        Assert.IsTrue(gate.IsComplete(state));
    }

    [TestMethod]
    public void RepeatedClearanceAtANewTranscriptIndexIsANewInstruction()
    {
        var seen = new HashSet<string>();
        var levels = new List<int>();
        foreach (var (sequence, text) in new[] {
            ("10", "Climb and maintain 15,000 ft."), ("11", "Descend and maintain 9300 ft Expect ILS runway 18R approach."),
            ("12", "Climb and maintain 13,000 ft."), ("12", "Climb and maintain 13,000 ft."),
            ("13", "Climb and maintain 15,000 ft.") })
        {
            var message = new A320TabletLoading.RadioMessage { sequence = sequence, text = text };
            if (seen.Add(message.EventKey))
                levels.Add(A320TabletLoading.ReadDescentAltitude(text) ?? A320TabletLoading.ReadClimbAltitude(text) ?? 0);
        }
        CollectionAssert.AreEqual(new[] { 15000, 9300, 13000, 15000 }, levels);
    }

    [TestMethod]
    public void SpeedCeilingAndReleaseAreDistinctFromTrafficAndFutureInstructions()
    {
        Assert.AreEqual(250, A320TabletLoading.ReadSpeedLimit("KLM 1701 , Keep speed not above 250 knots."));
        Assert.AreEqual(210, A320TabletLoading.ReadSpeedLimit("Reduce speed to 210 knots."));
        Assert.AreEqual(210, A320TabletLoading.ReadSpeedLimit("Speed 210 knots or less for sequencing."));
        Assert.AreEqual(170, A320TabletLoading.ReadSpeedLimit("Slow to 170 knots for spacing, Airbus ahead."));
        Assert.AreEqual(0, A320TabletLoading.ReadSpeedLimit("Resume normal speed."));
        Assert.AreEqual(0, A320TabletLoading.ReadSpeedLimit("Cancel speed restrictions"));
        Assert.AreEqual(0, A320TabletLoading.ReadSpeedLimit("Speed restrictions have been lifted."));
        Assert.IsNull(A320TabletLoading.ReadSpeedLimit("Expect speed to 220 knots."));
        Assert.IsNull(A320TabletLoading.ReadSpeedLimit("Expect speed 210 knots or less."));
        Assert.IsNull(A320TabletLoading.ReadSpeedLimit("Traffic passing 250 knots."));
    }

    [TestMethod]
    public void DestinationRequiresPerfSubmissionEvenWhenIlsIsReady()
    {
        var step = A320AirborneFlows.DescentPreparation.Steps.Single(s => s.Id == "captain-destination-data");
        var state = new AircraftState { FullFlightArrivalIlsReady = true };
        Assert.IsFalse(step.IsComplete(state));
        state.FullFlightDestinationSubmitted = true;
        Assert.IsTrue(step.IsComplete(state));
    }

    [TestMethod]
    public void PerfApprUsesDestinationWeatherMagneticWindAndSimulatorMinimum()
    {
        var ils = new A320TabletLoading.ArrivalIls(110100000, 181, 7, 2000, TrueCourse: 183);
        var report = "METAR EHAM 161125Z 21014KT 180V240 9999 FEW017 BKN020 11/07 Q1017 TEMPO BKN022";
        CollectionAssert.AreEqual(new[] { "1017", "11", "208/14", "200" },
            A320TabletLoading.DestinationFields("EHAM", report, ils, 200));
        CollectionAssert.AreEqual(new[] { "1013", "05-", "358/12", "150" },
            A320TabletLoading.DestinationFields("KJFK", "KJFK 161125Z 36012G19KT M05/M10 A2992", ils, 150));
        Assert.ThrowsException<InvalidOperationException>(() => A320TabletLoading.DestinationFields("EBBR", report, ils, 200));
        Assert.ThrowsException<InvalidOperationException>(() => A320TabletLoading.DestinationFields("EHAM", report, ils, 0));
    }

    [TestMethod]
    public void FullFlightUsesRegularChecklistIdentifiersWithAutomaticVerification()
    {
        var fullFlight = new[] { A320AirborneFlows.BeforeTakeoff, A320AirborneFlows.TakeoffAndClimb, A320AirborneFlows.Cruise,
            A320AirborneFlows.DescentPreparation, A320AirborneFlows.ApproachAndLanding };
        foreach (var flow in fullFlight)
        {
            var regular = A320AirborneFlows.RegularFlow(flow)!;
            Assert.AreEqual(regular.Id, flow.Id);
            CollectionAssert.AreEqual(regular.Steps.Select(step => step.Id).ToArray(), flow.Steps.Select(step => step.Id).ToArray());
            Assert.IsTrue(flow.IsFullyAutomated);
        }
        Assert.IsTrue(A320ProcedureLibrary.BeforeTakeoff.ManualStepCount > 0);
    }

    [TestMethod]
    [DataRow("KLM 1701, cleared ILS runway 06 approach.", true, "06", -1, false)]
    [DataRow("KLM 1701, runway 18 right, cleared to land.", true, "18R", -1, true)]
    [DataRow("KLM 1701, turn left heading 055.", true, null, 55, false)]
    [DataRow("KLM 1701, fly heading 360.", true, null, 0, false)]
    [DataRow("10 miles from AM621. Turn right heading 140. Descend to altitude 2,000 feet, speed greater than 160 until established on the localizer. Cleared for the ILS runway 18R approach.", true, "18R", 140, false)]
    [DataRow("Turn right heading 225 to intercept the localizer.", true, null, 225, false)]
    [DataRow("KLM 1701, turn left heading 055.", false, null, -1, false)]
    [DataRow("KLM 1701, expect ILS runway 06 approach.", true, null, -1, false)]
    [DataRow("KLM 1701, runway 06, go around.", true, null, -1, false)]
    public void InterpretsTheArrivalControllerInstruction(string text, bool descending, string? runway, int heading, bool landing)
    {
        var clearance = A320TabletLoading.ReadArrivalClearance(text, descending);
        Assert.AreEqual(runway, clearance?.Runway);
        Assert.AreEqual(heading, clearance?.Heading ?? -1);
        Assert.AreEqual(landing, clearance?.Land ?? false);
        if (heading is 140 or 225) Assert.IsTrue(clearance?.LocalizerIntercept == true);
        if (runway == null && heading < 0) Assert.IsNull(clearance);
    }

    [TestMethod]
    public void ReadsTheAltitudeAssignedWithTheIlsClearance()
    {
        Assert.AreEqual(3300, A320TabletLoading.ReadArrivalAltitude(
            "KLM 1701, maintain 3,300 feet until established, cleared ILS runway 06 approach.", 4000));
        Assert.IsNull(A320TabletLoading.ReadArrivalAltitude("KLM 1701, maintain 3,300 feet.", 4000));
    }

    [TestMethod]
    public void CleanArrivalSpeedTargetProvidesTimeToReachFlapExtensionSpeed()
    {
        var state = new Msfs2024Ai.Copilot.AircraftState { Title = "A320neo V2", FlapsHandleIndex = 0 };
        Assert.AreEqual(220, CopilotService.VectorApproachSpeedTarget(state, 25));
        Assert.AreEqual(state.EffectiveApproachFlaps1SpeedKnots - 10,
            CopilotService.VectorApproachSpeedTarget(state, 20));
    }

    [TestMethod]
    public void ApproachSpeedUsesTheProfileWithinTheAtcCeiling()
    {
        var state = new Msfs2024Ai.Copilot.AircraftState { Title = "A320neo V2", FlapsHandleIndex = 0 };
        var data = new A320FlightSensors { Agl = 1925, Ias = 258, SelectedSpeed = 257, NativeManagedSpeed = 200 };
        Assert.AreEqual(250, CopilotService.FullFlightSpeedTarget(state, data, null, 250, false, false));
        Assert.AreEqual(220, CopilotService.FullFlightSpeedTarget(state, data, 6, 250, true, true));
        Assert.AreEqual(210, CopilotService.FullFlightSpeedTarget(state, data, 6, 210, true, true));
        Assert.AreEqual(220, CopilotService.FullFlightSpeedTarget(state, data, 6, 0, true, true));
        Assert.AreEqual(0, CopilotService.FullFlightSpeedTarget(state, data, 18, 250, false, false));
        Assert.AreEqual(190, CopilotService.FullFlightSpeedTarget(state, data, 18, 190, false, false));

        state.FlapsHandleIndex = 4;
        data.NativeVapp = 143;
        Assert.AreEqual(143, CopilotService.FullFlightSpeedTarget(state, data, 6, 250, true, false));
        Assert.AreEqual(143, CopilotService.FullFlightSpeedTarget(state, data, 6, 130, true, true));
        data.NativeVapp = 0;
        Assert.AreEqual(0, CopilotService.FullFlightSpeedTarget(state, data, 6, 250, true, false));
    }

    [TestMethod]
    public void ManagedIlsWaitsForAFixOnTheLoadedFinalApproach()
    {
        var ils = new A320TabletLoading.ArrivalIls(110100000, 181, 7, 2000,
            FinalFixes: "AM621,RW18R", TransitionFixes: "ABC12");
        Assert.IsTrue(ils.IsFinalFix(" am621 "));
        Assert.IsFalse(ils.IsFinalFix("SPL"));
        Assert.IsFalse(ils.IsFinalFix(null));
        Assert.IsTrue(ils.IsApproachFix("ABC12"));
        Assert.IsFalse(ils.IsFinalFix("ABC12"));
        Assert.AreEqual(2000, A320AirborneFlows.ApproachAltitude(7000, ils.InterceptFeet, true));
        Assert.AreEqual(7000, A320AirborneFlows.ApproachAltitude(7000, ils.InterceptFeet, false));
        Assert.AreEqual(7000, A320AirborneFlows.ApproachAltitude(7000, null, true));
        Assert.AreEqual(1800, A320AirborneFlows.ApproachAltitude(1800, ils.InterceptFeet, true));
        var speedOnly = A320TabletLoading.ReadArrivalClearance(
            "Maintain speed 160 until established, cleared ILS runway 18R approach.", arrivalStarted: true);
        Assert.IsFalse(speedOnly!.AltitudeRestricted);
    }

    [DataTestMethod]
    [DataRow("KLM 1791, runway 07 Right, cleared for takeoff.", "07R")]
    [DataRow("KLM 1791, cleared for takeoff runway 7R.", "07R")]
    [DataRow("KLM 1791, runway 07R, line up and wait.", null)]
    [DataRow("KLM 1791, hold short runway 07R.", null)]
    [DataRow("KLM 1791, cancel takeoff clearance runway 07R.", null)]
    public void RecognizesOnlyPositiveTakeoffClearance(string message, string? runway) =>
        Assert.AreEqual(runway, A320TabletLoading.ReadTakeoffRunway(message));

    [TestMethod]
    public void RecoversOnlyAnAcknowledgedCurrentTakeoffClearanceForThisAircraft()
    {
        var own = A320TabletLoading.AtcCallsignPattern("KLM 1701|1701|PH-AKA");
        var history = new List<A320TabletLoading.RadioMessage>
        {
            new() { text = "KLM 1701 , taxi to and hold short of runway 07R using taxiway Z." },
            new() { text = "KLM 1701 , QNH 1024 . Cleared for takeoff runway 07R." },
            new() { text = "Cleared for takeoff runway 07R, Air Algerie 2063 .", outgoing = true }
        };
        Assert.IsNull(A320TabletLoading.CurrentAcknowledgedTakeoff(history, own));
        history.Add(new() { text = "Cleared for takeoff runway 07R, KLM 1701 .", outgoing = true });
        Assert.AreEqual("07R", A320TabletLoading.CurrentAcknowledgedTakeoff(history, own));
        history.Add(new() { text = "KLM 1701, cancel takeoff clearance, hold position." });
        Assert.IsNull(A320TabletLoading.CurrentAcknowledgedTakeoff(history, own));
    }

    [DataTestMethod]
    [DataRow("KLM 1791, climb and maintain 6,000 feet.", 6000)]
    [DataRow("KLM 1791, climb and maintain flight level 140.", 14000)]
    [DataRow("KLM 1791, climb to FL320.", 32000)]
    [DataRow("KLM 1791, expect flight level 320 in ten minutes.", 0)]
    public void ParsesClearanceWithoutTreatingAnExpectedLevelAsAuthority(string message, int altitude) =>
        Assert.AreEqual(altitude, A320TabletLoading.ReadClimbAltitude(message) ?? 0);

    [TestMethod]
    [DataRow("KLM 1701, descend and maintain 2,000 ft.", 2000)]
    [DataRow("KLM 1701, descend to flight level 70.", 7000)]
    [DataRow("descend FL070", 7000)]
    [DataRow("Descend now and maintain FL060.", 6000)]
    [DataRow("Turn left heading 010, descend to altitude 5000 feet. QNH 984.", 5000)]
    [DataRow("Fly heading 155, descend to altitude 3000 feet.", 3000)]
    [DataRow("Descend 7,000 feet.", 7000)]
    [DataRow("Expect descend FL070 in five minutes.", 0)]
    [DataRow("Do not descend FL070.", 0)]
    [DataRow("KLM 1701, expect descent to flight level 70.", 0)]
    [DataRow("KLM 1701, expect to descend to flight level 70.", 0)]
    [DataRow("KLM 1701, descend via HELEN Two Alpha.", 0)]
    public void ReadsAnExplicitDescentClearance(string message, int altitude) =>
        Assert.AreEqual(altitude, A320TabletLoading.ReadDescentAltitude(message) ?? 0);

    [TestMethod]
    public void OpenDescentFollowsAnExplicitAltitudeOnVectorsBeforeGlideSlopeCapture()
    {
        Assert.IsTrue(A320AirborneFlows.UseOpenDescent(false, false, true, true));
        Assert.IsFalse(A320AirborneFlows.UseOpenDescent(true, false, true, true));
        Assert.IsFalse(A320AirborneFlows.UseOpenDescent(false, true, true, true));
        Assert.IsFalse(A320AirborneFlows.UseOpenDescent(false, false, false, true));
        Assert.IsFalse(A320AirborneFlows.UseOpenDescent(false, false, true, false));
    }

    [TestMethod]
    public void NewRadarVectorTakesPriorityOverArmedApproachBeforeAutoland()
    {
        var data = new A320FlightSensors { Ap1Light = 1, NativeApproachButton = 1 };
        Assert.IsFalse(A320AirborneFlows.CanTrackArrivalHeading(data, landingVerified: false, vectorHasPriority: false));
        Assert.IsTrue(A320AirborneFlows.CanTrackArrivalHeading(data, landingVerified: false, vectorHasPriority: true));
        Assert.IsFalse(A320AirborneFlows.CanTrackArrivalHeading(data, landingVerified: true, vectorHasPriority: true));
    }

    [TestMethod]
    [DataRow(50)]
    [DataRow(400)]
    public void CanLineUpFromAStopBeforeMultipleShortHoldingPointSegments(int intersection)
    {
        var runway = new TaxiRunway(new TaxiPosition(1500, 0), 90, 3000, 45, "09", "27");
        var aircraft = new TaxiPosition(intersection, -77);
        var hold = new TaxiPosition(intersection, -50);
        var nodes = new Dictionary<int, TaxiNode>
        {
            [0] = new(new TaxiPosition(intersection, -100), 1),
            [1] = new(new TaxiPosition(intersection, -58), 1),
            [2] = new(hold, 2),
            [3] = new(new TaxiPosition(intersection, 0), 1),
            [4] = new(new TaxiPosition(intersection + 450, 0), 1)
        };
        var edges = new[]
        {
            new TaxiEdge(0, 1, 23, "A", false, ""),
            new TaxiEdge(1, 2, 23, "A", false, ""),
            new TaxiEdge(2, 3, 23, "A", false, ""),
            new TaxiEdge(3, 4, 45, "", true, "09")
        };
        var entry = A320RunwayEntry.Plan(aircraft, 0, "09", nodes, edges, new[] { runway }, hold);
        Assert.IsNotNull(entry);
        var end = entry!.Route!.Legs.Last();
        Assert.AreEqual(0, entry.CrossTrack(end.End), 0.001);
        Assert.AreEqual(90, (end.End - end.Start).Bearing, 0.001);
        Assert.AreEqual(2900 - intersection - 48, entry.RemainingMeters(end.End, 2900), 0.01);
        Assert.IsNull(A320RunwayEntry.Plan(aircraft, 180, "09", nodes, edges, new[] { runway }, hold));
        Assert.IsNull(A320RunwayEntry.Plan(aircraft, 0, "27", nodes, edges, new[] { runway }, hold));
        Assert.IsNull(A320RunwayEntry.Plan(aircraft, 0, "09", nodes, edges.Take(2).ToArray(), new[] { runway }, hold));
    }

    [TestMethod]
    public void RollRequestsCorrectionTowardCenterlineAndTransfersOnlyOnce()
    {
        var low = A320TakeoffTracking.Update(1, -2, 1, 0.4, 20, 44, false, false);
        Assert.IsTrue(low.Demand < 0);
        Assert.IsFalse(low.UseRudder);
        var fast = A320TakeoffTracking.Update(-1, 2, -1, -0.4, 37, 44, false, false);
        Assert.IsTrue(fast.Demand > 0);
        Assert.IsTrue(fast.UseRudder);
        Assert.IsTrue(A320TakeoffTracking.Update(0, 0, 0, 0, 35, 44, false, true).UseRudder);
    }

    [TestMethod]
    public void RudderUsesTheVerifiedA320PolarityAndRequiresSurfaceTravel()
    {
        Assert.AreEqual(-0.2, A320TakeoffTracking.RudderAxisDemand(0.2));
        Assert.AreEqual(0.2, A320TakeoffTracking.RudderAxisDemand(-0.2));
        Assert.IsTrue(A320TakeoffTracking.RudderVerified(1, 0.20, 0.087));
        Assert.IsTrue(A320TakeoffTracking.RudderVerified(-1, -0.20, -0.087));
        Assert.IsFalse(A320TakeoffTracking.RudderVerified(1, -0.20, -0.087));
        Assert.IsFalse(A320TakeoffTracking.RudderVerified(1, 0.20, 0));
        Assert.IsTrue(A320TakeoffTracking.RudderVerified(0, 0, 0));
    }

    [TestMethod]
    public void ElevatorMapsNoseUpToNegativeAxisAndPreservesNeutral()
    {
        Assert.AreEqual(-0.48, A320TakeoffTracking.ElevatorAxisDemand(0.48));
        Assert.AreEqual(0.28, A320TakeoffTracking.ElevatorAxisDemand(-0.28));
        Assert.AreEqual(0d, A320TakeoffTracking.ElevatorAxisDemand(0));
        Assert.AreEqual(0d, A320TakeoffTracking.RotationDemand(false, -5));
        Assert.IsTrue(A320TakeoffTracking.RotationDemand(true, -5) > 0);
        Assert.AreEqual(0d, A320TakeoffTracking.RotationDemand(true, -13));
    }

    [TestMethod]
    public void AirborneResumeRequiresTheAircraftToAlreadyBeInManagedFlight()
    {
        var sensors = new A320FlightSensors { Ap1Light = 1, ManagedHeadingDot = 1, ManagedHeadingDashed = 1,
            GroundSpeed = 300, Ias = 250, SelectedAltitude = 15000 };
        Assert.IsTrue(sensors.CanResumeManagedFlight);
        sensors.OnGround = 1;
        Assert.IsFalse(sensors.CanResumeManagedFlight);
        sensors.OnGround = 0;
        sensors.Ap1Light = 0;
        Assert.IsFalse(sensors.CanResumeManagedFlight);
    }

    [TestMethod]
    public void UsesTheA320AutopilotAndManagedHeadingIndications()
    {
        var sensors = new A320FlightSensors { Ap1Light = 1, ManagedHeadingDot = 1, ManagedHeadingDashed = 1 };
        Assert.IsTrue(sensors.Ap1Engaged);
        Assert.IsTrue(sensors.ManagedHeading);
        sensors.Ap1Light = 0;
        Assert.IsFalse(sensors.Ap1Engaged);
        sensors.ManagedHeadingDashed = 0;
        Assert.IsFalse(sensors.ManagedHeading);
    }

    [TestMethod]
    [DataRow(14000, 15000, 15000)]
    [DataRow(14000, 7000, 14000)]
    [DataRow(14000, 14000, 14000)]
    public void CruiseTargetUsesTheHigherOfTheFlightPlanAndAtcClearance(int planned, int cleared, int expected)
    {
        Assert.AreEqual(expected, A320TabletLoading.EffectiveCruiseAltitude(planned, cleared));
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    public void CruiseRequiresTheSelectedAltitudeAndBothNativeBarometersInStandard(int standardMode)
    {
        var sensors = new A320FlightSensors
        {
            CaptainBaroMode = standardMode, FirstOfficerBaroMode = standardMode,
            SelectedAltitude = 15000, Altitude = 14990, VerticalSpeed = 75
        };
        Assert.IsTrue(sensors.CaptainStandard);
        Assert.IsTrue(sensors.FirstOfficerStandard);
        Assert.IsTrue(sensors.HoldsSelectedAltitude(15000, 300));
        Assert.IsFalse(sensors.HoldsSelectedAltitude(14000, 300));
        sensors.FirstOfficerBaroMode = 0;
        sensors.VerticalSpeed = 850;
        Assert.IsFalse(sensors.FirstOfficerStandard);
        Assert.IsFalse(sensors.HoldsSelectedAltitude(15000, 300));
    }

    [TestMethod]
    public void StableClimbCanHandOffToAutopilotBeforeSixHundredFeet()
    {
        var sensors = new A320FlightSensors { Agl = 440, Ias = 178, VerticalSpeed = 2400, Pitch = -11.7, Bank = 3 };
        Assert.IsTrue(A320TakeoffTracking.CanCaptureAutopilot(sensors, 130));
        sensors.Agl = 399;
        Assert.IsFalse(A320TakeoffTracking.CanCaptureAutopilot(sensors, 130));
        sensors.Agl = 440;
        sensors.Bank = -30;
        Assert.IsFalse(A320TakeoffTracking.CanCaptureAutopilot(sensors, 130));
    }

    [TestMethod]
    public void InitialClimbCorrectsTowardRunwayTrackWithEitherVerifiedAileronPolarity()
    {
        Assert.AreEqual(1, A320TakeoffTracking.PositiveAileronResponse(0.2));
        Assert.AreEqual(-1, A320TakeoffTracking.PositiveAileronResponse(-0.2));
        Assert.AreEqual(0, A320TakeoffTracking.PositiveAileronResponse(0.02));
        Assert.AreEqual(0d, A320TakeoffTracking.RunwayBankTarget(65, 65, 0), 0.001);
        var target = A320TakeoffTracking.RunwayBankTarget(58, 65, -20);
        Assert.IsTrue(target < 0);
        Assert.IsTrue(A320TakeoffTracking.AileronAxisDemand(5, target, 1, 1) > 0);
        Assert.IsTrue(A320TakeoffTracking.AileronAxisDemand(5, target, 1, -1) < 0);
        Assert.IsTrue(A320TakeoffTracking.RunwayBankTarget(65, 65, 25) > 0);
        Assert.IsTrue(A320TakeoffTracking.RunwayBankTarget(358, 1, 0) < 0);
    }

    [TestMethod]
    public void ConfigOneSpeedProtectionActsBeforeOverspeedAndPreservesTheRetractionWindow()
    {
        Assert.IsFalse(A320ClimbSpeed.NeedsProtection(199, 146, 230, false));
        Assert.IsTrue(A320ClimbSpeed.NeedsProtection(213, 146, 230, false));
        Assert.IsTrue(A320ClimbSpeed.NeedsProtection(207, 146, 230, true));
        Assert.IsFalse(A320ClimbSpeed.NeedsProtection(205, 146, 230, true));
        Assert.IsTrue(A320ClimbSpeed.CanRetract(211, 146, 230));
        Assert.IsFalse(A320ClimbSpeed.CanRetract(229, 146, 230));
        Assert.IsFalse(A320ClimbSpeed.CanRetract(211, 146, 210));
        Assert.IsTrue(A320ClimbSpeed.LimitedThrust(224, 146, 230) < A320ClimbSpeed.LimitedThrust(208, 146, 230));
    }

    [TestMethod]
    public void CleanConfigurationRequiresBothHandleAndSurfaceReadback()
    {
        var sensors = new A320FlightSensors { LeftSlat = 0.05 };
        Assert.IsFalse(sensors.FlapsClean);
        sensors.LeftSlat = 0;
        sensors.FlapHandle = 1;
        Assert.IsFalse(sensors.FlapsClean);
        sensors.FlapHandle = 0;
        Assert.IsTrue(sensors.FlapsClean);
    }

    [TestMethod]
    public void RejectsLateralDriftBeforeReachingTheRunwayEdge()
    {
        var early = A320TakeoffTracking.Update(0.6, -3, 0.8, 0.45, 16, 44, false, false);
        Assert.IsNull(early.Rejection);
        Assert.IsNotNull(A320TakeoffTracking.Update(7.2, -5.9, 1, 2.0, 48, 44, false, true).Rejection);
        Assert.IsNotNull(A320TakeoffTracking.Update(3, -2, 0.2, 2.2, 60, 44, false, true).Rejection);
        Assert.IsNotNull(A320TakeoffTracking.Update(15, 0, 0, -0.5, 80, 44, false, true).Rejection);
        Assert.IsNull(A320TakeoffTracking.Update(3, -2, 0.2, 2.2, 60, 44, true, true).Rejection);
    }

    [TestMethod]
    public void ContinuesCorrectingOnRunway19AfterARecoverableCenterlineDeviation()
    {
        var tracking = A320TakeoffTracking.Update(-5, 0.1, 0.1, -0.4, 113, 49.74, false, true);
        Assert.IsNull(tracking.Rejection);
        Assert.IsTrue(tracking.Demand > 0);
        Assert.IsNotNull(A320TakeoffTracking.Update(-5, 0.1, 0.1, -1.2, 113, 49.74, false, true).Rejection);
    }

    [TestMethod]
    public void TakeoffThrustVerifiesEngineResponseAndAcceleration()
    {
        var sensors = new A320FlightSensors { N1First = 86.2, N1Second = 86.2,
            GroundSpeed = 63.8, Throttle1 = 86, Throttle2 = 86 };
        Assert.IsTrue(sensors.TakeoffThrustVerified(12));
        sensors.GroundSpeed = 18;
        Assert.IsFalse(sensors.TakeoffThrustVerified(12));
        sensors.GroundSpeed = 63.8;
        sensors.N1Second = 72;
        Assert.IsFalse(sensors.TakeoffThrustVerified(12));
        sensors.N1Second = 99;
        Assert.IsFalse(sensors.TakeoffThrustVerified(12));
    }

    [TestMethod]
    public void FlexTakeoffRequiresTheConfirmedTemperatureAndNativeDetentWithReducedN1()
    {
        var flex = new A320TabletLoading.TakeoffPerformance(137, 137, 140, 58);
        var sensors = new A320FlightSensors
        {
            V1 = 137, Vr = 137, V2 = 140, RunwayLength = 9803, McduFlexTemperature = 58,
            ActiveFlexTemperature = 58, NativeFlexDetent = 1, FlexTargetN1 = 78.4,
            N1First = 78, N1Second = 77.5, GroundSpeed = 63.8
        };
        Assert.IsTrue(sensors.MatchesTakeoffPerformance(flex));
        Assert.IsTrue(sensors.TakeoffDetentVerified(flex: true));
        Assert.IsTrue(sensors.TakeoffThrustVerified(12, flex: true));
        Assert.IsFalse(sensors.TakeoffThrustVerified(12));
        sensors.NativeTogaDetent = 1;
        Assert.IsFalse(sensors.TakeoffDetentVerified(flex: true));
        sensors.PerfUplinkPending = 1;
        Assert.IsFalse(sensors.MatchesTakeoffPerformance(flex));
        sensors.PerfUplinkPending = 0;
        sensors.ActiveFlexTemperature = 0;
        Assert.IsFalse(sensors.MatchesTakeoffPerformance(flex));
        sensors.McduFlexTemperature = 0;
        Assert.IsTrue(sensors.MatchesTakeoffPerformance(flex with { FlexTemperature = 0 }));
    }

    [TestMethod]
    public void RunwayRetryRequiresRemainingRunwayAndCorrectAlignment()
    {
        var runway = new TaxiRunway(new TaxiPosition(1500, 0), 90, 3000, 45, "09", "27");
        Assert.IsNotNull(A320RunwayEntry.AtLineup(new TaxiPosition(140, 0.2), 90.5, "09", new[] { runway }));
        Assert.IsNull(A320RunwayEntry.AtLineup(new TaxiPosition(140, 5), 90, "09", new[] { runway }));
        Assert.IsNull(A320RunwayEntry.AtLineup(new TaxiPosition(140, 0), 270, "09", new[] { runway }));
        Assert.IsNotNull(A320RunwayEntry.AtLineup(new TaxiPosition(450, 0), 90, "09", new[] { runway }));
        Assert.IsNull(A320RunwayEntry.AtLineup(new TaxiPosition(1250, 0), 90, "09", new[] { runway }));
    }
}
