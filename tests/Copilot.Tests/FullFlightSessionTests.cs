using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Procedures;
using Msfs2024Ai.Copilot.SimBrief;

namespace Copilot.Tests;

[TestClass]
public sealed class FullFlightSessionTests
{
    private static readonly DateTime Now = new(2026, 11, 24, 10, 0, 0, DateTimeKind.Utc);

    [TestMethod]
    public void GsxEngineStartHoldRequiresPushbackAndVerifiedParkingBrake()
    {
        var state = new AircraftState
        {
            GsxBypassPin = true,
            GsxDepartureState = 5,
            GroundSpeedKnots = 2,
            LatitudeDegrees = 50.904,
            LongitudeDegrees = 4.486
        };
        var session = new A320PushbackSession(useGsx: true, state, Now)
        {
            MovementStartedUtc = Now,
            EngineStartDeferred = true
        };
        session.ObserveGsxBrakeInstruction(set: true);
        Assert.IsFalse(session.CanStartEngines(state, session.IsStopped(state, Now)));
        session.GsxEndOfPushbackObserved = true;
        state.GroundSpeedKnots = 0.53;
        Assert.IsFalse(session.IsStopped(state, Now.AddSeconds(1)));
        state.LatitudeDegrees = 50.90401;
        Assert.IsFalse(session.IsStopped(state, Now.AddSeconds(4)));
        Assert.IsTrue(session.IsStopped(state, Now.AddSeconds(7)));
        Assert.IsFalse(session.CanStartEngines(state, stopped: true));
        state.ParkingBrakeSet = true;
        Assert.IsTrue(session.CanStartEngines(state, stopped: true));
        state.GroundSpeedKnots = 2;
        Assert.IsFalse(session.CanStartEngines(state, session.IsStopped(state, Now.AddSeconds(8))));
        state.OnGround = state.GsxPushbackFrozen = true;
        state.GroundSpeedKnots = 1.42;
        Assert.IsFalse(session.IsStopped(state, Now.AddSeconds(9)));
        state.LatitudeDegrees = 50.90402;
        Assert.IsFalse(session.IsStopped(state, Now.AddSeconds(12)));
        Assert.IsTrue(session.CanStartEngines(state, session.IsStopped(state, Now.AddSeconds(15))));
        state.GsxPushbackFrozen = false;
        Assert.IsFalse(session.IsStopped(state, Now.AddSeconds(16)));
    }

    [TestMethod]
    public void GsxFinalCallCanOutlastPushbackDeadlineAndRequiresTugToBeDetached()
    {
        var state = new AircraftState { GsxDepartureState = 5, GsxBypassPin = true, GsxPushbackFrozen = true };
        var session = new A320PushbackSession(useGsx: true, state, Now)
        {
            MovementStartedUtc = Now.AddMinutes(1),
            GsxEndOfPushbackObserved = true,
            EngineStartCompletedUtc = Now.AddMinutes(5)
        };
        Assert.IsFalse(session.TimedOut(Now.AddMinutes(6)));
        Assert.IsTrue(session.TimedOut(Now.AddMinutes(6).AddSeconds(30)));
        session.GsxGroundCrewClear = true;
        Assert.IsFalse(session.TugClear(state));
        state.GsxBypassPin = state.GsxPushbackFrozen = false;
        Assert.IsTrue(session.TugClear(state));
        session.GsxGroundCrewClear = false;
        Assert.IsFalse(session.TugClear(state));
        state.GsxDepartureState = 6;
        Assert.IsTrue(session.TugClear(state));
    }

    [TestMethod]
    public void EngineStartHoldDoesNotPreventTheProviderFromReleasingTheBrake()
    {
        var state = new AircraftState { ParkingBrakeSet = true, GsxBypassPin = true };
        var gsx = new A320PushbackSession(useGsx: true, state, Now) { EngineStartDeferred = true };
        Assert.IsFalse(gsx.ShouldReleaseBrake(state));
        gsx.ObserveGsxBrakeInstruction(set: false);
        Assert.IsFalse(gsx.ShouldReleaseBrake(state, gsxMenuPending: true));
        Assert.IsTrue(gsx.ShouldReleaseBrake(state));
        Assert.IsFalse(gsx.CanStartEngines(state, stopped: true));
        gsx.ObserveGsxBrakeInstruction(set: true);
        Assert.IsFalse(gsx.ShouldReleaseBrake(state));

        var native = new A320PushbackSession(useGsx: false, state, Now) { EngineStartDeferred = true };
        Assert.IsFalse(native.ShouldReleaseBrake(state));
        state.NativePushbackAttached = true;
        Assert.IsTrue(native.ShouldReleaseBrake(state));
        Assert.IsFalse(native.CanStartEngines(state, stopped: true));
    }

    [TestMethod]
    public void MissingGsxBrakePromptRequiresContinuousLockAndRespectsHold()
    {
        var state = new AircraftState
        {
            OnGround = true, ParkingBrakeSet = true, GsxDepartureState = 5, GsxBypassPin = true,
            GsxPushbackFrozen = true, LatitudeDegrees = 50.904, LongitudeDegrees = 4.486
        };
        var push = new A320PushbackSession(true, state, Now);
        bool Recover(int seconds, bool pending = false) =>
            push.ShouldRecoverMissingBrakePrompt(state, Now.AddSeconds(seconds), pending);
        Assert.IsFalse(Recover(0));
        push.RouteSelectedUtc = Now.AddSeconds(25);
        Assert.IsFalse(Recover(25));
        Assert.IsFalse(Recover(44));
        Assert.IsFalse(Recover(45, true));
        Assert.IsFalse(Recover(46));
        Assert.IsTrue(Recover(66));
        state.GsxBypassPin = false;
        Assert.IsFalse(Recover(67));
        state.GsxBypassPin = true;
        Assert.IsFalse(Recover(68));
        push.ObserveGsxBrakeInstruction(true);
        Assert.IsFalse(Recover(99));
        Assert.IsFalse(Recover(130));
    }

    [TestMethod]
    public void GsxSetInstructionOverridesReleaseBeforeAnyMovement()
    {
        var state = new AircraftState
        {
            OnGround = true, ParkingBrakeSet = true, GsxDepartureState = 5, GsxBypassPin = true,
            GsxPushbackFrozen = true, GroundSpeedKnots = 1.18, LatitudeDegrees = 50.904, LongitudeDegrees = 4.486
        };
        var push = new A320PushbackSession(useGsx: true, state, Now) { RouteSelectedUtc = Now };
        Assert.IsFalse(push.ShouldReleaseBrake(state));
        push.ObserveGsxBrakeInstruction(set: false);
        Assert.IsTrue(push.ShouldReleaseBrake(state));
        push.ObserveGsxBrakeInstruction(set: true);
        Assert.IsFalse(push.ShouldReleaseBrake(state));
        Assert.IsTrue(push.ShouldSetGsxBrake(state, stationary: false));
        Assert.IsFalse(push.IsMovementConfirmed(state));
        push.ObserveGsxBrakeInstruction(set: false);
        Assert.IsFalse(push.ShouldSetGsxBrake(state, stationary: false));
        Assert.IsTrue(push.ShouldReleaseBrake(state));
    }

    [TestMethod]
    public void GsxHasTimeToStartMovingWhenDirectionMenuOpensLate()
    {
        var push = new A320PushbackSession(useGsx: true, new AircraftState(), Now)
        {
            RouteSelectedUtc = Now.AddSeconds(175)
        };
        Assert.IsFalse(push.TimedOut(Now.AddSeconds(180)));
        Assert.IsTrue(push.TimedOut(Now.AddSeconds(235)));
    }

    [TestMethod]
    public void BrakeReleaseRetriesStopAfterReadbackAndBrakeSetUsesItsOwnAttempts()
    {
        var session = new A320PushbackSession(useGsx: true, new AircraftState(), Now);
        Assert.IsTrue(session.TryScheduleBrakeCommand(false, true, Now, out _));
        Assert.IsFalse(session.TryScheduleBrakeCommand(false, true, Now.AddSeconds(1), out var expired));
        Assert.IsFalse(expired);
        Assert.IsTrue(session.TryScheduleBrakeCommand(false, true, Now.AddSeconds(2), out _));
        Assert.IsFalse(session.TryScheduleBrakeCommand(false, false, Now.AddSeconds(3), out expired));
        Assert.IsFalse(expired);
        Assert.IsTrue(session.TryScheduleBrakeCommand(true, false, Now.AddSeconds(3), out _));
        Assert.IsTrue(session.TryScheduleBrakeCommand(true, false, Now.AddSeconds(5), out _));
        Assert.IsTrue(session.TryScheduleBrakeCommand(true, false, Now.AddSeconds(7), out _));
        Assert.IsFalse(session.TryScheduleBrakeCommand(true, false, Now.AddSeconds(9), out expired));
        Assert.IsTrue(expired);
    }

    [TestMethod]
    public void NativePushbackRequiresAttachedReverseMovementAndReleasesAtTheBoundedStop()
    {
        var state = new AircraftState { ParkingBrakeSet = true, NativePushbackAttached = true };
        var session = new A320PushbackSession(useGsx: false, state, Now);
        Assert.IsFalse(session.IsMovementConfirmed(state));
        state.ParkingBrakeSet = false;
        state.LongitudinalVelocityKnots = 2;
        Assert.IsFalse(session.IsMovementConfirmed(state));
        state.LongitudinalVelocityKnots = -2;
        Assert.IsTrue(session.IsMovementConfirmed(state));
        session.MovementStartedUtc = Now;
        Assert.IsFalse(session.RequiresStop(state, Now.AddSeconds(19)));
        Assert.IsTrue(session.RequiresStop(state, Now.AddSeconds(20)));
        Assert.IsFalse(session.TugClear(state));
        state.NativePushbackAttached = false;
        Assert.IsTrue(session.TugClear(state));
    }

    [TestMethod]
    public void GsxRequiresMovementAndWaitsForTheBypassPinAndDepartureService()
    {
        var state = new AircraftState { LatitudeDegrees = 50, LongitudeDegrees = 4, GsxBypassPin = true };
        var session = new A320PushbackSession(useGsx: true, state, Now);
        Assert.IsFalse(session.IsMovementConfirmed(state));
        state.LatitudeDegrees = 50.0003;
        Assert.IsTrue(session.IsMovementConfirmed(state));
        session.MovementStartedUtc = Now;
        Assert.IsFalse(session.RequiresStop(state, Now.AddSeconds(25)));
        session.StraightGsxRoute = true;
        Assert.IsTrue(session.RequiresStop(state, Now.AddSeconds(1)));
        Assert.IsFalse(session.TugClear(state));
        state.GsxBypassPin = false;
        state.GsxDepartureState = 5;
        Assert.IsFalse(session.TugClear(state));
        state.GsxDepartureState = 6;
        Assert.IsTrue(session.TugClear(state));
    }

    [TestMethod]
    public void FastSetupRequiresQuickDepartAndResetsBetweenFlights()
    {
        var session = new FullFlightSession();
        session.Begin(false, true);
        Assert.IsFalse(session.FastSetup);
        session.Begin(true, false);
        Assert.IsFalse(session.FastSetup);
        session.Begin(true, true);
        Assert.IsTrue(session.FastSetup);
        session.Begin();
        Assert.IsFalse(session.FastSetup);
    }

    [TestMethod]
    public void FastSetupContinuesDuringApuStartWithoutFakingFireOrPowerReadbacks()
    {
        var state = ParkedAircraft();
        state.Battery1On = state.Battery2On = state.ExternalPowerOn = true;
        state.Adirs1SelectorState = state.Adirs2SelectorState = state.Adirs3SelectorState = 1;
        var session = new FullFlightSession();
        session.Begin(true, true);
        session.AcceptPlan(Plan());
        Assert.IsNull(session.Update(state, Now));
        Assert.IsNull(session.Update(state, Now.AddSeconds(2)));
        Assert.AreEqual("apu-master on", session.Update(state, Now.AddSeconds(4))?.Command);
        state.ApuMasterSwitchOn = true;
        Assert.IsNull(session.Update(state, Now.AddSeconds(5)));
        Assert.IsNull(session.Update(state, Now.AddSeconds(7)));
        Assert.AreEqual("apu-start on", session.Update(state, Now.AddSeconds(8))?.Command);
        state.ApuStartButtonOn = true;
        Assert.AreEqual("crew-oxygen on", session.Update(state, Now.AddSeconds(9))?.Command);
        state.CrewOxygenOn = state.CockpitDisplaysReady = true;
        state.NavLogoSelectorPosition = 0;
        state.StrobeSelectorPosition = 1;
        Assert.IsTrue(A320ParkedDeparture.PowerUpVerified(state, fast: true));
        Assert.IsFalse(A320ParkedDeparture.PowerUpVerified(state));
        Assert.AreEqual("seatbelts auto", session.Update(state, Now.AddSeconds(10))?.Command);
        state.SeatbeltSelectorPosition = state.NoSmokingSelectorPosition = state.EmergencyExitSelectorPosition = 1;
        state.FuelPump1State = state.FuelPump2State = state.FuelPump3State = 1;
        state.FuelPump4State = state.FuelPump5State = state.FuelPump6State = 1;
        Assert.IsNull(session.Update(state, Now.AddSeconds(11)));
        Assert.IsTrue(session.Completed);
        Assert.IsFalse(state.ApuAvailable);
        Assert.IsFalse(A320ParkedDeparture.HasPushbackPower(state));
    }

    [TestMethod]
    public void ParkedDepartureWaitsForReadbacksAndReleasesControlAfterApuAndCockpitSetup()
    {
        var state = ParkedAircraft();
        var session = new FullFlightSession();
        session.Begin();
        Assert.IsNull(session.Update(state, Now));
        session.AcceptPlan(Plan());

        Assert.AreEqual("battery-1 on", session.Update(state, Now)?.Command);
        Assert.IsNull(session.Update(state, Now.AddSeconds(1)));
        state.Battery1On = true;
        Assert.AreEqual("battery-2 on", session.Update(state, Now.AddSeconds(2))?.Command);
        state.Battery2On = true;
        Assert.AreEqual("external-power on", session.Update(state, Now.AddSeconds(3))?.Command);
        state.ExternalPowerOn = true;
        state.ExternalPowerAvailable = false;

        Assert.AreEqual("adirs-1 nav", session.Update(state, Now.AddSeconds(4))?.Command);
        state.Adirs1SelectorState = 1;
        state.AdirsOnBattery = true;
        Assert.IsNull(session.Update(state, Now.AddSeconds(5)));
        Assert.IsNull(session.Update(state, Now.AddSeconds(7)));
        state.AdirsOnBattery = false;
        Assert.AreEqual("adirs-2 nav", session.Update(state, Now.AddSeconds(8))?.Command);
        state.Adirs2SelectorState = 1;
        Assert.IsNull(session.Update(state, Now.AddSeconds(9)));
        Assert.AreEqual("adirs-3 nav", session.Update(state, Now.AddSeconds(11))?.Command);
        state.Adirs3SelectorState = 1;
        Assert.AreEqual("crew-oxygen on", session.Update(state, Now.AddSeconds(12))?.Command);
        state.CrewOxygenOn = true;
        Assert.AreEqual("nav-logo 2", session.Update(state, Now.AddSeconds(13))?.Command);
        state.NavLogoSelectorPosition = 0;
        Assert.AreEqual("strobe auto", session.Update(state, Now.AddSeconds(14))?.Command);
        state.StrobeSelectorPosition = 1;
        Assert.IsNull(session.Update(state, Now.AddSeconds(15)));
        state.CockpitDisplaysReady = true;
        Assert.AreEqual("fire-test apu", session.Update(state, Now.AddSeconds(50))?.Command);
        state.ApuFireTestCompleted = true;
        Assert.AreEqual("fire-test engine-1", session.Update(state, Now.AddSeconds(57))?.Command);
        state.Engine1FireTestCompleted = true;
        Assert.AreEqual("fire-test engine-2", session.Update(state, Now.AddSeconds(64))?.Command);
        Assert.IsFalse(A320ParkedDeparture.PowerUpVerified(state));
        state.Engine2FireTestCompleted = true;
        Assert.IsTrue(A320ParkedDeparture.PowerUpVerified(state));

        Assert.AreEqual("seatbelts auto", session.Update(state, Now.AddSeconds(71))?.Command);
        state.SeatbeltSelectorPosition = 1;
        Assert.AreEqual("no-smoking auto", session.Update(state, Now.AddSeconds(72))?.Command);
        state.NoSmokingSelectorPosition = 1;
        Assert.AreEqual("emergency-exit arm", session.Update(state, Now.AddSeconds(73))?.Command);
        state.EmergencyExitSelectorPosition = 1;

        Assert.AreEqual(0, session.Update(state, Now.AddSeconds(74))?.FuelPumpIndex);
        state.FuelPump1State = 1;
        Assert.AreEqual(1, session.Update(state, Now.AddSeconds(75))?.FuelPumpIndex);
        state.FuelPump2State = 1;
        Assert.AreEqual(2, session.Update(state, Now.AddSeconds(76))?.FuelPumpIndex);
        state.FuelPump3State = 1;
        Assert.AreEqual(3, session.Update(state, Now.AddSeconds(77))?.FuelPumpIndex);
        state.FuelPump4State = 1;
        Assert.AreEqual(4, session.Update(state, Now.AddSeconds(78))?.FuelPumpIndex);
        state.FuelPump5State = 1;
        Assert.AreEqual(5, session.Update(state, Now.AddSeconds(79))?.FuelPumpIndex);
        state.FuelPump6State = 1;

        Assert.AreEqual("apu-master on", session.Update(state, Now.AddSeconds(80))?.Command);
        state.ApuMasterSwitchOn = true;
        Assert.IsNull(session.Update(state, Now.AddSeconds(81)));
        Assert.IsNull(session.Update(state, Now.AddSeconds(83)));
        Assert.AreEqual("apu-start on", session.Update(state, Now.AddSeconds(84))?.Command);
        state.ApuStartButtonOn = true;
        Assert.IsNull(session.Update(state, Now.AddSeconds(85)));
        Assert.IsNull(session.Update(state, Now.AddSeconds(151)));
        Assert.IsTrue(session.IsActive);
        state.ApuStartButtonOn = false;
        state.ApuAvailable = true;
        Assert.AreEqual("apu-bleed on", session.Update(state, Now.AddSeconds(152))?.Command);
        state.ApuBleedOn = true;
        Assert.IsNull(session.Update(state, Now.AddSeconds(153)));
        Assert.IsFalse(session.IsActive);
        Assert.IsTrue(session.Completed);
        StringAssert.Contains(session.Activity, "Parked preparation complete");
    }

    [TestMethod]
    public void ParkedReadbacksDoNotCompleteMcdUOrClearanceSteps()
    {
        var state = ParkedAircraft();
        state.FuelPumpsConfigured = true;
        state.SeatbeltSelectorPosition = 1;
        state.NoSmokingSelectorPosition = 1;
        state.EmergencyExitSelectorPosition = 1;
        state.ApuMasterSwitchOn = true;
        state.ApuAvailable = true;
        state.ApuBleedOn = true;
        state.ExternalPowerOn = true;
        Assert.AreEqual(5, A320ParkedDeparture.VerifiedStepCount(A320ProcedureLibrary.FlightComputerAndPreFlight, state));
        Assert.AreEqual(5, A320ParkedDeparture.VerifiedStepCount(A320ProcedureLibrary.ApuStartAndPushback, state));
        Assert.IsFalse(A320ParkedDeparture.ReadyForPushback(state));
    }

    [TestMethod]
    public void DepartureInstrumentsNeedBothDirectorsAndLiveQnhOnBothSides()
    {
        var state = ParkedAircraft();
        state.SeaLevelPressureHpa = 1013.25;
        state.CaptainAltimeterHpa = state.FirstOfficerAltimeterHpa = 1013;
        state.A320CaptainFlightDirectorOn = true;
        Assert.IsFalse(A320ParkedDeparture.DepartureInstrumentsVerified(state));
        state.A320FirstOfficerFlightDirectorOn = true;
        state.FirstOfficerAltimeterStandard = true;
        Assert.IsFalse(A320ParkedDeparture.DepartureInstrumentsVerified(state));
        state.FirstOfficerAltimeterStandard = false;
        Assert.IsTrue(A320ParkedDeparture.DepartureInstrumentsVerified(state));
        state.SeaLevelPressureHpa = double.NaN;
        Assert.IsFalse(A320ParkedDeparture.DepartureInstrumentsVerified(state));
    }

    [TestMethod]
    public void PushbackReadinessRequiresApuPowerClosedDoorsAndParkingBrake()
    {
        var state = ParkedAircraft();
        state.Battery1On = state.Battery2On = true;
        state.Adirs1SelectorState = state.Adirs2SelectorState = state.Adirs3SelectorState = 1;
        state.FuelPumpsConfigured = state.BeaconOn = true;
        state.ApuMasterSwitchOn = state.ApuAvailable = state.ApuBleedOn = state.ApuGeneratorSwitchOn = true;
        state.TransponderModeSelectorPosition = 1;
        state.Exits = new[] { new AircraftExitState(1, 0, 0, 1, 0, 0) };

        Assert.IsFalse(A320ParkedDeparture.ReadyForPushback(state));
        state.ApuGeneratorPowerEstablished = true;
        Assert.IsTrue(A320ParkedDeparture.ReadyForPushback(state));
        state.GroundSpeedKnots = 0.53;
        state.GsxDepartureState = 5;
        state.GsxBypassPin = state.GsxPushbackFrozen = true;
        state.EngineModeSelectorPosition = 1;
        Assert.IsFalse(A320ParkedDeparture.ReadyForPushback(state));
        Assert.IsTrue(A320PushbackSession.IsFrozenGsxTugAtStand(state));
        state.GroundSpeedKnots = 1.18;
        Assert.IsTrue(A320PushbackSession.IsFrozenGsxTugAtStand(state));
        state.GroundSpeedKnots = 3.1;
        Assert.IsFalse(A320PushbackSession.IsFrozenGsxTugAtStand(state));
        state.GroundSpeedKnots = 1.18;
        state.GsxPushbackFrozen = false;
        Assert.IsFalse(A320PushbackSession.IsFrozenGsxTugAtStand(state));
        state.GsxPushbackFrozen = true;
        state.ParkingBrakeSet = false;
        Assert.IsFalse(A320PushbackSession.IsFrozenGsxTugAtStand(state));
        state.GroundSpeedKnots = 0;
        Assert.IsFalse(A320ParkedDeparture.ReadyForPushback(state));
        state.ParkingBrakeSet = true;
        state.Exits = new[] { new AircraftExitState(1, 0, 100, 1, 0, 0) };
        Assert.IsFalse(A320ParkedDeparture.ReadyForPushback(state));
    }

    [TestMethod]
    public void PauseAndCancelSuppressFurtherCommands()
    {
        var state = ParkedAircraft();
        var session = new FullFlightSession();
        session.Begin();
        session.AcceptPlan(Plan());
        Assert.AreEqual("battery-1 on", session.Update(state, Now)?.Command);

        session.TogglePause(Now.AddSeconds(1));
        state.Battery1On = true;
        Assert.IsNull(session.Update(state, Now.AddSeconds(20)));
        session.TogglePause(Now.AddSeconds(21));
        Assert.AreEqual("battery-2 on", session.Update(state, Now.AddSeconds(22))?.Command);
        session.Stop("Cancelled");
        state.Battery2On = true;
        Assert.IsNull(session.Update(state, Now.AddSeconds(23)));
    }

    [TestMethod]
    public void TimeoutOrLossOfParkingBrakeStopsWithoutRepeatingACommand()
    {
        var state = ParkedAircraft();
        var session = new FullFlightSession();
        session.Begin();
        session.AcceptPlan(Plan());
        Assert.AreEqual("battery-1 on", session.Update(state, Now)?.Command);
        Assert.IsNull(session.Update(state, Now.AddSeconds(15)));
        Assert.IsFalse(session.IsActive);

        session.Begin();
        session.AcceptPlan(Plan());
        Assert.AreEqual("battery-1 on", session.Update(state, Now)?.Command);
        state.Battery1On = true;
        state.ParkingBrakeSet = false;
        Assert.IsNull(session.Update(state, Now.AddSeconds(1)));
        Assert.IsFalse(session.IsActive);
    }

    [TestMethod]
    public void PlanRequiresARecentA20nOFPAndMatchingDepartureArea()
    {
        var state = ParkedAircraft();
        var plan = Plan();
        Assert.IsNull(FullFlightSession.PlanBlocker(plan, state, Now));
        state.LatitudeDegrees = 51.5;
        StringAssert.Contains(FullFlightSession.PlanBlocker(plan, state, Now)!, "EHAM");
        plan.GeneratedUtc = Now.AddDays(-2);
        StringAssert.Contains(FullFlightSession.PlanBlocker(plan, state, Now)!, "current");
        plan.AircraftIcao = "B738";
        StringAssert.Contains(FullFlightSession.PlanBlocker(plan, state, Now)!, "A20N");
        state.Title = "A321LR";
        StringAssert.Contains(FullFlightSession.DepartureBlocker(state)!, "A320neo V2");
    }

    private static AircraftState ParkedAircraft() => new()
    {
        Title = "A320neo V2",
        LatitudeDegrees = 52.31,
        LongitudeDegrees = 4.77,
        OnGround = true,
        ParkingBrakeSet = true,
        ExternalPowerAvailable = true
    };

    private static ImportedFlightPlan Plan() => new()
    {
        AircraftIcao = "A20N",
        GeneratedUtc = Now,
        OriginIcao = "EHAM",
        OriginLatitudeDegrees = 52.3086,
        OriginLongitudeDegrees = 4.7639,
        DestinationIcao = "EBBR",
        OriginRunway = "24",
        DestinationRunway = "25L",
        Route = "WOODY",
        CruiseAltitudeFeet = 17000
    };
}
