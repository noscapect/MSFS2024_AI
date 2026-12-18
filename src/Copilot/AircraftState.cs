using Msfs2024Ai.Copilot.AircraftAdapters;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA321;

namespace Msfs2024Ai.Copilot;

internal sealed class AircraftState
{
    private const bool EnableExperimentalFlyByWireA380X = false;

    public string Title { get; set; } = "";
    public bool OnGround { get; set; }
    public double GroundSpeedKnots { get; set; }
    public double? LatitudeDegrees { get; set; }
    public double? LongitudeDegrees { get; set; }
    public double? LongitudinalVelocityKnots { get; set; }
    public double TrueHeadingDegrees { get; set; }
    public double MagneticHeadingDegrees { get; set; }
    public bool ForwardTaxiDetected =>
        OnGround
        && !ParkingBrakeSet
        && GroundSpeedKnots > 0.5
        && (!LongitudinalVelocityKnots.HasValue
            || LongitudinalVelocityKnots.Value > 0.5);
    public bool BeforeTakeoffHoldEligible { get; set; }
    public bool FullFlightTaxi { get; set; }
    public bool FullFlightEcamClear { get; set; }
    public bool FullFlightTaxiClearance { get; set; }
    public bool FullFlightHoldingShort { get; set; }
    public bool FullFlightTakeoffBriefed { get; set; }
    public bool FullFlightAntiIceSet { get; set; }
    public bool FullFlightAp1Verified { get; set; }
    public bool FullFlightClimbThrust { get; set; }
    public bool FullFlightFlapsClean { get; set; }
    public bool FullFlightClimbLightsReady { get; set; }
    public bool FullFlightCruiseBelowLightingThreshold { get; set; }
    public bool FullFlightCruiseEstablished { get; set; }
    public bool FullFlightCruiseStable { get; set; }
    public bool FullFlightDestinationSubmitted { get; set; }
    public bool FullFlightArrivalIlsReady { get; set; }
    public bool FullFlightArrivalStarted { get; set; }
    public bool FullFlightLandingVerified { get; set; }
    public bool FullFlightRunwayVacated { get; set; }
    public bool FullFlightParkedAtStand { get; set; }
    public bool FullFlightTurnaroundPassengerServiceResolved { get; set; }
    public bool Engine1Running { get; set; }
    public bool Engine2Running { get; set; }
    public bool Engine1StarterActive { get; set; }
    public bool Engine2StarterActive { get; set; }
    public double? Engine1StartSwitchPosition { get; set; }
    public double? Engine2StartSwitchPosition { get; set; }
    public double Engine1N1Percent { get; set; }
    public double Engine2N1Percent { get; set; }
    public double Engine1N2Percent { get; set; }
    public double Engine2N2Percent { get; set; }
    public double Engine1EgtCelsius { get; set; }
    public double Engine2EgtCelsius { get; set; }
    public double Engine1FuelFlowPph { get; set; }
    public double Engine2FuelFlowPph { get; set; }
    public double? EngineModeSelectorPosition { get; set; }
    public double? FbwEngine1State { get; set; }
    public double? FbwEngine2State { get; set; }
    public bool Battery1On { get; set; }
    public bool Battery2On { get; set; }
    public bool Battery3On { get; set; }
    public bool Pmdg777SdkDataReady { get; set; }
    public bool Pmdg777BatteryOn { get; set; }
    public bool Pmdg777IfePassengerSeatsOn { get; set; }
    public bool Pmdg777CabinUtilityOn { get; set; }
    public bool Pmdg777BusTiesAuto { get; set; }
    public bool Pmdg777HydraulicPanelSafe { get; set; }
    public bool Pmdg777WipersOff { get; set; }
    public bool Pmdg777GearLeverDown { get; set; }
    public bool Pmdg777AlternateFlapsOff { get; set; }
    public bool Pmdg777ExternalPowerAvailable { get; set; }
    public bool Pmdg777ExternalPowerOn { get; set; }
    public bool Pmdg777PrimaryExternalPowerAvailable { get; set; }
    public bool Pmdg777SecondaryExternalPowerAvailable { get; set; }
    public bool Pmdg777PrimaryExternalPowerOn { get; set; }
    public bool Pmdg777SecondaryExternalPowerOn { get; set; }
    public bool Pmdg777NavigationLightOn { get; set; }
    public bool Pmdg777LogoLightOn { get; set; }
    public bool Pmdg777GroundAirConfigurationSet { get; set; }
    public bool Pmdg777AdiruOn { get; set; }
    public bool Pmdg777EmergencyLightsArmed { get; set; }
    public bool Pmdg777EmergencyLightsGuardClosed { get; set; }
    public bool Pmdg777PassengerOxygenGuardClosed { get; set; }
    public bool Pmdg777PrimaryFlightComputersGuardClosed { get; set; }
    public bool Pmdg777ThrustAsymmetryCompensationAuto { get; set; }
    public bool Pmdg777PrimaryFlightComputersAuto { get; set; }
    public bool Pmdg777ApuGeneratorSwitchOn { get; set; }
    public bool Pmdg777ApuRunning { get; set; }
    public bool Pmdg777ApuGeneratorPowerEstablished { get; set; }
    public bool Pmdg777ApuBleedAirAvailable { get; set; }
    public bool Pmdg777BeforeStartChecklistComplete { get; set; }
    public bool Pmdg777BeaconOn { get; set; }
    public bool Pmdg777HydraulicsBeforeStart { get; set; }
    public bool Pmdg777FuelPumpsBeforeStart { get; set; }
    public bool Pmdg777CenterFuelPumpsRequired { get; set; }
    public bool Pmdg777TransponderXpndr { get; set; }
    public bool Pmdg777SecondaryEngineDisplaySelected { get; set; }
    public bool Pmdg777EngineOneStartSelectorStart { get; set; }
    public bool Pmdg777EngineTwoStartSelectorStart { get; set; }
    public bool Pmdg777EngineOneStartValveOpen { get; set; }
    public bool Pmdg777EngineTwoStartValveOpen { get; set; }
    public bool Pmdg777EngineOneFuelControlRun { get; set; }
    public bool Pmdg777EngineTwoFuelControlRun { get; set; }
    public bool Pmdg777WheelChocksSet { get; set; }
    public bool Pmdg777ApuSelectorOff { get; set; }
    public bool Pmdg777EngineBleedsAuto { get; set; }
    public bool Pmdg777PacksAuto { get; set; }
    public bool Pmdg777ApuBleedOff { get; set; }
    public bool Pmdg777ApuBleedAuto { get; set; }
    public bool Pmdg777TakeoffFlapsSet { get; set; }
    public bool Pmdg777TransponderTaRa { get; set; }
    public bool Pmdg777TaxiLightsSet { get; set; }
    public bool Pmdg777TaxiLightsCommandedThisFlow { get; set; }
    public bool Pmdg777TakeoffLightsSet { get; set; }
    public bool Pmdg777ClimbLightsSet { get; set; }
    public bool Pmdg777GearLeverUp { get; set; }
    public bool Pmdg777BeforeTaxiChecklistComplete { get; set; }
    public bool Pmdg777BeforeTakeoffChecklistComplete { get; set; }
    public bool Pmdg777AfterTakeoffChecklistComplete { get; set; }
    public bool Pmdg777LnavArmed { get; set; }
    public bool Pmdg777VnavArmed { get; set; }
    public int Pmdg777FmcLandingFlaps { get; set; }
    public int Pmdg777FmcLandingVref { get; set; }
    public bool Pmdg777LandingFlapsSet { get; set; }
    public bool Pmdg777SpeedbrakeArmed { get; set; }
    public int Pmdg777AutobrakeSelector { get; set; }
    public bool Pmdg777LandingLightsOn { get; set; }
    public bool Pmdg777AfterLandingLightsSet { get; set; }
    public bool Pmdg777FuelPumpsOff { get; set; }
    public bool Pmdg777HydraulicsShutdown { get; set; }
    public int Pmdg777FlapsLever { get; set; }
    public bool TaxiClearanceReceived { get; set; }
    public bool TakeoffClearanceReceived { get; set; }
    public bool Pmdg777EngineGeneratorOneSwitchOn { get; set; }
    public bool Pmdg777EngineGeneratorTwoSwitchOn { get; set; }
    public bool Pmdg777BackupGeneratorOneSwitchOn { get; set; }
    public bool Pmdg777BackupGeneratorTwoSwitchOn { get; set; }
    public bool Pmdg777LeftSideWindowHeatOn { get; set; }
    public bool Pmdg777LeftForwardWindowHeatOn { get; set; }
    public bool Pmdg777RightForwardWindowHeatOn { get; set; }
    public bool Pmdg777RightSideWindowHeatOn { get; set; }
    public bool Pmdg777LeftEnginePrimaryHydraulicPumpOn { get; set; }
    public bool Pmdg777RightEnginePrimaryHydraulicPumpOn { get; set; }
    public bool Pmdg777FirePanelNormal { get; set; }
    public bool Pmdg777EngineControlPanelNormal { get; set; }
    public bool Pmdg777FuelPanelPreflight { get; set; }
    public bool Pmdg777AntiIceAuto { get; set; }
    public bool Pmdg777ExteriorLightsPreflight { get; set; }
    public bool Pmdg777AirPanelPreflight { get; set; }
    public bool Pmdg777AutobrakeRto { get; set; }
    public bool Pmdg777TransponderAltitudeSourceNormal { get; set; }
    public bool Pmdg777SeatBeltsOff { get; set; }
    public bool Pmdg777SeatBeltsAuto { get; set; }
    public bool Pmdg777NoSmokingAuto { get; set; }
    public bool Pmdg777FuelToRemainSelectorIn { get; set; }
    public bool Pmdg777TemperatureControlsPreflight { get; set; }
    public bool Pmdg777FirstOfficerNdMap { get; set; }
    public bool Pmdg777FireOverheatTestComplete { get; set; }
    public bool Pmdg777FirstOfficerOxygenTestComplete { get; set; }
    public bool Pmdg777ElectricalHydraulicPreflight =>
        Pmdg777IfePassengerSeatsOn
        && Pmdg777CabinUtilityOn
        && Pmdg777EmergencyLightsArmed
        && Pmdg777EmergencyLightsGuardClosed
        && Pmdg777NavigationLightOn
        && Pmdg777ThrustAsymmetryCompensationAuto
        && Pmdg777PrimaryFlightComputersAuto
        && Pmdg777PrimaryFlightComputersGuardClosed
        && Pmdg777ApuGeneratorSwitchOn
        && Pmdg777EngineGeneratorOneSwitchOn
        && Pmdg777EngineGeneratorTwoSwitchOn
        && Pmdg777BackupGeneratorOneSwitchOn
        && Pmdg777BackupGeneratorTwoSwitchOn
        && Pmdg777BusTiesAuto
        && Pmdg777WipersOff
        && Pmdg777PassengerOxygenNormal
        && Pmdg777PassengerOxygenGuardClosed
        && Pmdg777LeftSideWindowHeatOn
        && Pmdg777LeftForwardWindowHeatOn
        && Pmdg777RightForwardWindowHeatOn
        && Pmdg777RightSideWindowHeatOn
        && Pmdg777LeftEnginePrimaryHydraulicPumpOn
        && Pmdg777RightEnginePrimaryHydraulicPumpOn
        && Pmdg777HydraulicPanelSafe;
    public bool Pmdg777FirstOfficerFlightDirectorOn { get; set; }
    public bool Pmdg777ServiceInterphoneOff { get; set; }
    public bool Pmdg777PassengerOxygenNormal { get; set; }
    public bool Pmdg777FirstOfficerSourcesNormal { get; set; }
    public bool Pmdg777FirstOfficerDisplaysReady { get; set; }
    public bool Pmdg777SpeedbrakeDown { get; set; }
    public bool Pmdg777FlapsUp { get; set; }
    public bool Pmdg777FuelControlsCutoff { get; set; }
    public bool Pmdg777TransponderStandby { get; set; }
    public bool Pmdg777ConsoleStartingConfiguration =>
        Pmdg777SpeedbrakeDown
        && Pmdg777FlapsUp
        && Pmdg777FuelControlsCutoff
        && Pmdg777TransponderStandby;
    public int Pmdg777McpAltitude { get; set; }
    public bool Pmdg777FmcPerformanceInputComplete { get; set; }
    public int Pmdg777FmcTakeoffFlaps { get; set; }
    public int Pmdg777FmcV1 { get; set; }
    public int Pmdg777FmcVr { get; set; }
    public int Pmdg777FmcV2 { get; set; }
    public int Pmdg777FmcCruiseAltitude { get; set; }
    public float Pmdg777FmcDistanceToDestination { get; set; }
    public string Pmdg777FmcFlightNumber { get; set; } = string.Empty;
    public bool Pmdg777FmcRouteInitialized =>
        Pmdg777FmcCruiseAltitude > 0
        && Pmdg777FmcDistanceToDestination >= 0
        && !string.IsNullOrWhiteSpace(Pmdg777FmcFlightNumber);
    public bool Pmdg777PreflightChecklistComplete { get; set; }
    public bool Pmdg777IrsAligned { get; set; }
    public bool Pmdg777FlowTwoFirstOfficerVerified =>
        Pmdg777IfePassengerSeatsOn
        && Pmdg777CabinUtilityOn
        && Pmdg777EmergencyLightsArmed
        && Pmdg777EmergencyLightsGuardClosed
        && Pmdg777NavigationLightOn
        && Pmdg777ThrustAsymmetryCompensationAuto
        && Pmdg777PrimaryFlightComputersAuto
        && Pmdg777PrimaryFlightComputersGuardClosed
        && Pmdg777ApuGeneratorSwitchOn
        && Pmdg777EngineGeneratorOneSwitchOn
        && Pmdg777EngineGeneratorTwoSwitchOn
        && Pmdg777BackupGeneratorOneSwitchOn
        && Pmdg777BackupGeneratorTwoSwitchOn
        && Pmdg777BusTiesAuto
        && Pmdg777WipersOff
        && Pmdg777PassengerOxygenNormal
        && Pmdg777PassengerOxygenGuardClosed
        && Pmdg777LeftSideWindowHeatOn
        && Pmdg777LeftForwardWindowHeatOn
        && Pmdg777RightForwardWindowHeatOn
        && Pmdg777RightSideWindowHeatOn
        && Pmdg777LeftEnginePrimaryHydraulicPumpOn
        && Pmdg777RightEnginePrimaryHydraulicPumpOn
        && Pmdg777HydraulicPanelSafe
        && Pmdg777FirePanelNormal
        && Pmdg777EngineControlPanelNormal
        && Pmdg777FuelPanelPreflight
        && Pmdg777FuelToRemainSelectorIn
        && Pmdg777AntiIceAuto
        && Pmdg777ExteriorLightsPreflight
        && Pmdg777SeatBeltsOff
        && Pmdg777NoSmokingAuto
        && Pmdg777AirPanelPreflight
        && Pmdg777TemperatureControlsPreflight
        && Pmdg777FireOverheatTestComplete
        && Pmdg777FirstOfficerOxygenTestComplete
        && Pmdg777FirstOfficerFlightDirectorOn
        && Pmdg777FirstOfficerSourcesNormal
        && Pmdg777FirstOfficerDisplaysReady
        && Pmdg777AutobrakeRto
        && Pmdg777FirstOfficerNdMap
        && Pmdg777TransponderStandby
        && Pmdg777TransponderAltitudeSourceNormal
        && Pmdg777ConsoleStartingConfiguration
        && Pmdg777IrsAligned;
    public bool Pmdg777FlowThreeFirstOfficerVerified =>
        RequiredDoorsClosed
        && Pmdg777ApuRunning
        && Pmdg777ApuGeneratorPowerEstablished
        && Pmdg777ApuBleedAirAvailable
        && !Pmdg777PrimaryExternalPowerOn
        && !Pmdg777SecondaryExternalPowerOn
        && Pmdg777SeatBeltsAuto
        && Pmdg777HydraulicsBeforeStart
        && Pmdg777FuelPumpsBeforeStart
        && Pmdg777BeaconOn
        && Pmdg777TransponderXpndr;
    public bool A310HydraulicPanelSafe { get; set; }
    public bool A310WipersAndWeatherRadarOff { get; set; }
    public bool A310ApuFireTestCompleted { get; set; }
    public bool A310AnnunciatorTestCompleted { get; set; }
    public bool A310InitialExteriorLightsSet { get; set; }
    public bool A310PreflightSignsSet { get; set; }
    public bool A310AutoflightComputersSet { get; set; }
    public bool A310PreflightHeatSet { get; set; }
    public bool A310EmergencyExitArmed { get; set; }
    public bool A310CargoSmokeTestCompleted { get; set; }
    public bool A310EgpwsTestCompleted { get; set; }
    public bool A310PreflightPedestalSet { get; set; }
    public bool A310ApuPowerAndBleedSet { get; set; }
    public bool A310TransponderXpdrSet { get; set; }
    public bool A310IgnitionSelectedForStart { get; set; }
    public bool A310PacksClosedForStart { get; set; }
    public bool A310Engine1StarterSelected { get; set; }
    public bool A310Engine2StarterSelected { get; set; }
    public bool A310Engine1FuelLeverOn { get; set; }
    public bool A310Engine2FuelLeverOn { get; set; }
    public bool A310FuelPumpsOn { get; set; }
    public bool A310IgnitionOff { get; set; }
    public bool A310RudderTrimCentered { get; set; }
    public bool A310TaxiLightTaxi { get; set; }
    public bool A310AutobrakeMax { get; set; }
    public bool A310WeatherRadarOn { get; set; }
    public bool A310TakeoffExteriorLightsSet { get; set; }
    public bool A310IgnitionContinuousRelight { get; set; }
    public bool A310PacksOn { get; set; }
    public bool A310TcasTaRaSet { get; set; }
    public bool A310ClimbLightsSet { get; set; }
    public bool A310LandingLightsRetracted { get; set; }
    public bool A310ApproachLightsSet { get; set; }
    public bool A310NoseLightTakeoff { get; set; }
    public bool A310AfterLandingLightsSet { get; set; }
    public bool A310TransponderStandby { get; set; }
    public bool A310WeatherRadarOff { get; set; }
    public bool A310NoseLightOff { get; set; }
    public bool A310SeatbeltsOff { get; set; }
    public bool A310FuelPumpsParkingSet { get; set; }
    public bool A310ProbeHeatOff { get; set; }
    public bool A310IrsOff { get; set; }
    public bool A310OxygenOff { get; set; }
    public bool A310ExteriorLightsOff { get; set; }
    public bool A310EmergencyExitDisarmed { get; set; }
    public bool A310BatteriesOff { get; set; }
    public double Battery1Voltage { get; set; }
    public double Battery2Voltage { get; set; }
    public bool ApuBatteryOn { get; set; }
    public bool ExternalPowerAvailable { get; set; }
    public bool ExternalPowerOn { get; set; }
    public bool ExternalPower1Available { get; set; }
    public bool ExternalPower1On { get; set; }
    public bool ExternalPower2Available { get; set; }
    public bool ExternalPower2On { get; set; }
    public bool ExternalPowerAvailableUnindexed { get; set; }
    public bool ExternalPowerOnUnindexed { get; set; }
    public bool FbwA380ExternalPower1Available { get; set; }
    public bool FbwA380ExternalPower1On { get; set; }
    public bool FbwA380ExternalPower2Available { get; set; }
    public bool FbwA380ExternalPower2On { get; set; }
    public bool FbwA380ExternalPower3Available { get; set; }
    public bool FbwA380ExternalPower3On { get; set; }
    public bool FbwA380ExternalPower4Available { get; set; }
    public bool FbwA380ExternalPower4On { get; set; }
    public bool FbwA380AcBus1Powered { get; set; }
    public bool FbwA380AcBus2Powered { get; set; }
    public bool FbwA380AcBus3Powered { get; set; }
    public bool FbwA380AcBus4Powered { get; set; }
    public bool CockpitDisplaysReady { get; set; }
    public bool ParkingBrakeSet { get; set; }
    public bool BeaconOn { get; set; }
    public bool NavigationLightsOn { get; set; }
    public bool LogoLightsOn { get; set; }
    public double? NavLogoSelectorPosition { get; set; }
    public double ApuRpmPercent { get; set; }
    public double ApuStarterPercent { get; set; }
    public bool ApuMasterSwitchOn { get; set; }
    public bool ApuAvailable { get; set; }
    public bool ApuStartButtonOn { get; set; }
    public bool ApuSpoolingOrAvailable { get; set; }
    public bool ApuBleedOn { get; set; }
    public bool ApuBleedWarmupComplete { get; set; } = true;
    public double? LeftPackSwitchPosition { get; set; }
    public double? RightPackSwitchPosition { get; set; }
    public double? IsolationValvePosition { get; set; }
    public double LeftDuctPressurePsi { get; set; }
    public double RightDuctPressurePsi { get; set; }
    public double ApuFlapPercent { get; set; }
    public bool ApuGeneratorActive { get; set; }
    public bool ApuGeneratorSwitchOn { get; set; }
    public bool ApuGeneratorPowerEstablished { get; set; }
    public bool EngineGeneratorsOn { get; set; }
    public bool ApuGenOffBus { get; set; }
    public bool AcTransferBus1Powered { get; set; }
    public bool AcTransferBus2Powered { get; set; }
    public bool TransferBus1Off { get; set; }
    public bool TransferBus2Off { get; set; }
    public bool BoeingElectricHydraulicPumpsOn { get; set; }
    public bool BoeingElectricHydraulicPump1On { get; set; }
    public bool BoeingElectricHydraulicPump2On { get; set; }
    public bool BoeingElectricHydraulicPump1LowPressure { get; set; }
    public bool BoeingElectricHydraulicPump2LowPressure { get; set; }
    public double ApuVolts { get; set; }
    public bool FuelPumpsConfigured { get; set; }
    public double CenterFuelQuantityPounds { get; set; }
    public double FuelPump1State { get; set; }
    public double FuelPump2State { get; set; }
    public double FuelPump3State { get; set; }
    public double FuelPump4State { get; set; }
    public double FuelPump5State { get; set; }
    public double FuelPump6State { get; set; }
    public double AltitudeAboveGroundFeet { get; set; }
    public double IndicatedAltitudeFeet { get; set; }
    public int TransitionAltitudeFeet { get; set; }
    public bool CaptainAltimeterStandard { get; set; }
    public bool FirstOfficerAltimeterStandard { get; set; }
    public double SeaLevelPressureHpa { get; set; }
    public double CaptainAltimeterHpa { get; set; }
    public double FirstOfficerAltimeterHpa { get; set; }
    public bool A320CaptainFlightDirectorOn { get; set; }
    public bool A320FirstOfficerFlightDirectorOn { get; set; }
    public bool DepartureInstrumentGaugesOk { get; set; }
    public double A320McduSubsystem { get; set; }
    public double A320McduPage { get; set; }
    public double A320McduInitMode { get; set; }
    public double A320McduLoadingSubsystem { get; set; }
    public double A320TabletOriginFirst { get; set; }
    public double A320TabletOriginSecond { get; set; }
    public double A320TabletDestinationFirst { get; set; }
    public double A320TabletDestinationSecond { get; set; }
    public double A320PayloadKg { get; set; }
    public double GsxBoardingState { get; set; }
    public double GsxBoardedTotal { get; set; }
    public double GsxPassengerCount { get; set; }
    public bool GsxBoardingServiceCompleted { get; set; }
    public bool NativePushbackAvailable { get; set; }
    public bool NativePushbackAttached { get; set; }
    public bool NativePushbackWaiting { get; set; }
    public double GsxDepartureState { get; set; }
    public bool GsxPushbackFrozen { get; set; }
    public bool GsxBypassPin { get; set; }
    public bool A320Engine1MasterOn { get; set; }
    public bool A320Engine2MasterOn { get; set; }
    public double FuelOnBoardKg { get; set; }
    public double A320SimBriefError { get; set; }
    public bool A320NativeSimBriefInitVerified { get; set; }
    public double IndicatedAirspeedKnots { get; set; }
    public double AutopilotSelectedAirspeedKnots { get; set; }
    public int TakeoffV1SpeedKnots { get; set; }
    public int TakeoffRotateSpeedKnots { get; set; }
    public int? TakeoffV2SpeedKnots { get; set; }
    public bool FullFlightV1Reached { get; set; }
    public bool FullFlightRotationStarted { get; set; }
    public bool HundredKnotsCalloutReached =>
        IndicatedAirspeedKnots >= 100;
    public bool V1CalloutReached =>
        IndicatedAirspeedKnots >= TakeoffV1SpeedKnots;
    public bool RotateCalloutReached =>
        IndicatedAirspeedKnots >= TakeoffRotateSpeedKnots;
    public string SimBriefFlightNumber { get; set; } = "";
    public string SimBriefOriginIcao { get; set; } = "";
    public string SimBriefDestinationIcao { get; set; } = "";
    public string SimBriefAlternateIcao { get; set; } = "";
    public string SimBriefOriginRunway { get; set; } = "";
    public string SimBriefDestinationRunway { get; set; } = "";
    public string SimBriefRoute { get; set; } = "";
    public int? PlannedCruiseAltitudeFeet { get; set; }
    public bool CruiseEstablished =>
        !OnGround
        && AltitudeAboveGroundFeet >= 10000
        && Math.Abs(VerticalSpeedFeetPerMinute) < 300
        && (!PlannedCruiseAltitudeFeet.HasValue
            || Math.Abs(IndicatedAltitudeFeet - PlannedCruiseAltitudeFeet.Value) <= 1500);
    public int? PlannedCostIndex { get; set; }
    public int? PlannedTakeoffFlaps { get; set; }
    public double? PlannedBlockFuelKilograms { get; set; }
    public double ActualFuelKilograms { get; set; }
    public string SimBriefFuelStatus { get; set; } = "No active SimBrief flight";
    public string SimBriefTakeoffStatus { get; set; } = "No active SimBrief flight";
    public bool SayIntentionsAtcActive { get; set; }
    public string SayIntentionsApproachRunway { get; set; } = "";
    public bool SayIntentionsApproachIsIls { get; set; }
    public double? ApproachDistanceToTouchdownNm { get; set; }
    public string ApproachDistanceSource { get; set; } = "";
    public int ApproachFlaps1DistanceNm { get; set; } = 15;
    public int ApproachFlaps1AltitudeFeet { get; set; } = 10000;
    public int ApproachFlaps1SpeedKnots { get; set; } = 230;
    public int ApproachFlaps2DistanceNm { get; set; } = 10;
    public int ApproachFlaps2AltitudeAglFeet { get; set; } = 4000;
    public int ApproachFlaps2SpeedKnots { get; set; } = 200;
    public int ApproachGearDistanceNm { get; set; } = 7;
    public int ApproachGearAltitudeAglFeet { get; set; } = 2500;
    public int ApproachGearSpeedKnots { get; set; } = 210;
    public int ApproachLandingConfigDistanceNm { get; set; } = 5;
    public int ApproachLandingConfigAltitudeAglFeet { get; set; } = 1800;
    public int ApproachLandingConfigSpeedKnots { get; set; } = 185;
    public int ApproachFlapsFullSpeedKnots { get; set; } = 185;
    public int EffectiveApproachFlaps1SpeedKnots => ApproachFlaps1SpeedKnots;
    public int EffectiveApproachFlaps2SpeedKnots => ApproachFlaps2SpeedKnots;
    public int EffectiveApproachFlaps3SpeedKnots => ApproachLandingConfigSpeedKnots;
    public int EffectiveApproachFlapsFullSpeedKnots => ApproachFlapsFullSpeedKnots;
    public double VerticalSpeedFeetPerMinute { get; set; }
    public double GForce { get; set; }
    public double RadioHeightFeet { get; set; }
    public double DecisionHeightFeet { get; set; }
    public bool Engine1ReverseEngaged { get; set; }
    public bool Engine2ReverseEngaged { get; set; }
    public bool AutobrakesActive { get; set; }
    public double LeftSpoilerPositionPercent { get; set; }
    public double RightSpoilerPositionPercent { get; set; }
    public double FlapsHandleIndex { get; set; }
    public int? BoeingTakeoffFlaps { get; set; }
    public int? BoeingFmcV1Knots { get; set; }
    public int? BoeingFmcVrKnots { get; set; }
    public bool BoeingFmcTakeoffReferenceComplete { get; set; }
    public int? BoeingLandingFlaps { get; set; }
    public int? BoeingLandingVrefKnots { get; set; }
    public double LeftFlapPositionPercent { get; set; }
    public double RightFlapPositionPercent { get; set; }
    public bool FlapReadbackSane { get; set; } = true;
    public IReadOnlyList<string> TelemetryIssues { get; set; } =
        Array.Empty<string>();
    public bool GroundSpoilersArmed { get; set; }
    public double? AutobrakeLevel { get; set; }
    public double? WeatherRadarPwsSelectorPosition { get; set; }
    public double? NoseLightSelectorPosition { get; set; }
    public double? LeftLandingLightSelectorPosition { get; set; }
    public double? RightLandingLightSelectorPosition { get; set; }
    public bool RunwayTurnoffLightsOn { get; set; }
    public double? GearHandlePosition { get; set; }
    public bool GearHandleDown { get; set; }
    public double? LeftGearPosition { get; set; }
    public double? CenterGearPosition { get; set; }
    public double? RightGearPosition { get; set; }
    public double PitchDegrees { get; set; }
    public bool AutopilotMasterOn { get; set; }
    public bool BoeingAutothrottleArmed { get; set; }
    public double? BoeingTransponderOperatingMode { get; set; }
    public bool AutopilotApproachHoldOn { get; set; }
    public bool AutopilotGlideslopeHoldOn { get; set; }
    public bool Nav1HasLocalizer { get; set; }
    public bool Nav1HasGlideslope { get; set; }
    public bool Nav2HasLocalizer { get; set; }
    public bool Nav2HasGlideslope { get; set; }
    public double Nav1ActiveFrequencyMhz { get; set; }
    public double Nav2ActiveFrequencyMhz { get; set; }
    public double Nav1CourseDegrees { get; set; }
    public double Nav2CourseDegrees { get; set; }
    public double Adirs1SelectorState { get; set; }
    public double Adirs2SelectorState { get; set; }
    public double Adirs3SelectorState { get; set; }
    public bool AdirsOnBattery { get; set; }
    public bool IrsLeftAlignLightOn { get; set; }
    public bool IrsRightAlignLightOn { get; set; }
    public bool IrsLeftOnDcLightOn { get; set; }
    public bool IrsRightOnDcLightOn { get; set; }
    public bool IrsLeftFault { get; set; }
    public bool IrsRightFault { get; set; }
    public bool IrsAligned { get; set; } = true;
    public bool CrewOxygenOn { get; set; }
    public double? StrobeSelectorPosition { get; set; }
    public bool ApuFireTestActive { get; set; }
    public bool ApuFireWarningLit { get; set; }
    public bool ApuFireSoundActive { get; set; }
    public bool Engine1FireTestActive { get; set; }
    public bool Engine1FireWarningLit { get; set; }
    public bool Engine1FireSoundActive { get; set; }
    public bool Engine2FireTestActive { get; set; }
    public bool Engine2FireWarningLit { get; set; }
    public bool Engine2FireSoundActive { get; set; }
    public bool ApuFireTestCompleted { get; set; }
    public bool Engine1FireTestCompleted { get; set; }
    public bool Engine2FireTestCompleted { get; set; }
    public bool PmdgFireFaultInopTestCompleted { get; set; }
    public bool PmdgFireOverheatTestCompleted { get; set; }
    public bool PmdgExtinguisherTest1Completed { get; set; }
    public bool PmdgExtinguisherTest2Completed { get; set; }
    public bool PmdgFireTestsCompleted =>
        PmdgFireFaultInopTestCompleted
        && PmdgFireOverheatTestCompleted
        && PmdgExtinguisherTest1Completed
        && PmdgExtinguisherTest2Completed;
    public double? SeatbeltSelectorPosition { get; set; }
    public bool SeatbeltSignsOn { get; set; }
    public double? NoSmokingSelectorPosition { get; set; }
    public bool NoSmokingSignsOn { get; set; }
    public double? EmergencyExitSelectorPosition { get; set; }
    public double? TransponderAtcState { get; set; }
    public bool? TcasAltitudeReportingOn { get; set; }
    public double? TcasMode { get; set; }
    public double? TransponderModeSelectorPosition { get; set; }
    public bool TransponderStandby { get; set; }
    public bool AtcClearedIfr { get; set; }
    public IReadOnlyList<AircraftExitState> Exits { get; set; } =
        Array.Empty<AircraftExitState>();

    public bool RequiredDoorsClosed =>
        Exits.Any(exit => exit.IsRequiredDoor)
        && Exits.Where(exit => exit.IsRequiredDoor).All(exit => exit.OpenPercent <= 0.5);
    public bool AnyRequiredDoorOpen =>
        Exits.Any(exit => exit.IsRequiredDoor && exit.OpenPercent > 0.5);

    public AircraftVariant Variant =>
        AircraftVariantResolver.Resolve(Title, EnableExperimentalFlyByWireA380X);

    public bool IsA320NeoV2 => Variant == AircraftVariant.IniBuildsA320NeoV2;

    public bool IsIniBuildsA321Lr => Variant == AircraftVariant.IniBuildsA321Lr;

    public bool IsIniBuildsA330 => Variant == AircraftVariant.IniBuildsA330;

    public bool IsIniBuildsA310 => Variant == AircraftVariant.IniBuildsA310;

    public bool IsIniBuildsA320Family =>
        IsA320NeoV2 || IsIniBuildsA321Lr;

    public bool IsIniBuildsAirbusFamily =>
        IsIniBuildsA320Family || IsIniBuildsA330;

    public bool HasFlyByWireA380XSignature =>
        AircraftVariantResolver.HasFlyByWireA380XSignature(Title);

    public bool IsFlyByWireA380X => Variant == AircraftVariant.FlyByWireA380XExperimental;

    public bool IsFlyByWireA320Neo => Variant == AircraftVariant.FlyByWireA320Neo;

    public bool IsFlyByWireAirbus =>
        IsFlyByWireA320Neo || IsFlyByWireA380X;

    public bool IsSupportedA320 =>
        IsIniBuildsAirbusFamily || IsFlyByWireAirbus;

    public bool IsPmdg737 => IsPmdg737800;

    public bool IsPmdg737800 => Variant == AircraftVariant.Pmdg737800;

    public bool IsPmdg777300Er => Variant == AircraftVariant.Pmdg777300Er;

    public bool IsAsobo737Max8 => Variant == AircraftVariant.Asobo737Max8;

    public bool IsSupportedBoeing737 => IsPmdg737800 || IsAsobo737Max8;

    public bool IsSupportedAircraft =>
        IsSupportedA320 || IsIniBuildsA310 || IsSupportedBoeing737;

    public string AircraftFamilyLabel =>
        IsPmdg777300Er
            ? "PMDG 777-300ER"
        : IsSupportedBoeing737
            ? IsAsobo737Max8
                ? "Asobo 737 MAX 8"
                : "PMDG 737-800"
            : IsIniBuildsA310
                ? "iniBuilds A310-300"
            : IsIniBuildsA330
                ? "iniBuilds A330"
            : IsFlyByWireA380X
                ? "FlyByWire A380X"
            : IsFlyByWireA320Neo
                ? "FlyByWire A32NX"
            : IsSupportedA320
                ? "Airbus"
                : "Unsupported aircraft";

    public bool EnginesOff => !Engine1Running && !Engine2Running;

    public bool EngineModeIgnStart =>
        EngineModeSelectorPosition.HasValue
        && Math.Abs(EngineModeSelectorPosition.Value - 2) < 0.1;
    public bool EngineModeNormal =>
        EngineModeSelectorPosition.HasValue
        && Math.Abs(EngineModeSelectorPosition.Value - 1) < 0.1;
    public bool Engine1StartSwitchGround =>
        Engine1StartSwitchPosition.HasValue
        && Math.Abs(Engine1StartSwitchPosition.Value) < 0.1;
    public bool Engine2StartSwitchGround =>
        Engine2StartSwitchPosition.HasValue
        && Math.Abs(Engine2StartSwitchPosition.Value) < 0.1;
    public bool EngineStartSwitchesContinuous =>
        Engine1StartSwitchPosition.HasValue
        && Engine2StartSwitchPosition.HasValue
        && Math.Abs(Engine1StartSwitchPosition.Value - 2) < 0.1
        && Math.Abs(Engine2StartSwitchPosition.Value - 2) < 0.1;
    public bool EngineGeneratorPowerEstablished =>
        !IsPmdg737
        || Engine1Running
        && Engine2Running
        && EngineGeneratorsOn
        && !TransferBus1Off
        && !TransferBus2Off
        && AcTransferBus1Powered
        && AcTransferBus2Powered;
    public bool PacksOffForEngineStart =>
        LeftPackSwitchPosition.HasValue
        && RightPackSwitchPosition.HasValue
        && Math.Abs(LeftPackSwitchPosition.Value) < 0.1
        && Math.Abs(RightPackSwitchPosition.Value) < 0.1;
    public bool PacksAuto =>
        LeftPackSwitchPosition.HasValue
        && RightPackSwitchPosition.HasValue
        && Math.Abs(LeftPackSwitchPosition.Value - 1) < 0.1
        && Math.Abs(RightPackSwitchPosition.Value - 1) < 0.1;
    public bool BoeingEngineBleed1On { get; set; }
    public bool BoeingEngineBleed2On { get; set; }
    public bool BoeingEngineBleedsOn =>
        BoeingEngineBleed1On
        && BoeingEngineBleed2On;
    public bool IsolationValveOpen =>
        IsolationValvePosition.HasValue
        && Math.Abs(IsolationValvePosition.Value - 2) < 0.1;
    public bool IsolationValveAuto =>
        IsolationValvePosition.HasValue
        && Math.Abs(IsolationValvePosition.Value - 1) < 0.1;
    public bool EngineStartAirAvailable =>
        !IsSupportedBoeing737
        || ApuBleedOn
        && IsolationValveOpen
        && LeftDuctPressurePsi >= 10
        && RightDuctPressurePsi >= 10;
    public bool BoeingTakeoffFlapsSet =>
        !IsSupportedBoeing737
        || FlapsAtBoeingSetting(BoeingTakeoffFlaps.GetValueOrDefault(5));
    public bool BoeingLandingFlapsSet =>
        !IsSupportedBoeing737
        || FlapsAtBoeingSetting(BoeingLandingFlaps.GetValueOrDefault(30));
    public bool BoeingLandingDataSet =>
        !IsSupportedBoeing737
        || BoeingLandingFlaps.GetValueOrDefault() > 0
        && BoeingLandingVrefKnots.GetValueOrDefault() > 0;
    public int EffectiveBoeingApproachTargetSpeedKnots =>
        IsPmdg737 && BoeingLandingVrefKnots.GetValueOrDefault() > 0
            ? BoeingLandingVrefKnots.GetValueOrDefault() + 5
            : ApproachLandingConfigSpeedKnots;
    public bool BoeingLandingSpeedStable =>
        !IsSupportedBoeing737
        || IndicatedAirspeedKnots > 0
        && IndicatedAirspeedKnots <= EffectiveBoeingApproachTargetSpeedKnots + 10;
    public bool BoeingApproachStable =>
        !IsSupportedBoeing737
        || BoeingLandingDataSet
        && GearHandleDown
        && BoeingLandingFlapsSet
        && GroundSpoilersArmed
        && BoeingLandingSpeedStable;
    public bool GearHandleUp =>
        GearHandlePosition.HasValue
            ? GearHandlePosition.Value <= 0.1
            : !GearHandleDown;
    public bool GearUpVerified =>
        GearPositionsAvailable
            ? LeftGearPosition!.Value <= 0.01
              && CenterGearPosition!.Value <= 0.01
              && RightGearPosition!.Value <= 0.01
            : GearHandleUp;
    public bool GearDownVerified =>
        GearPositionsAvailable
            ? LeftGearPosition!.Value >= 0.99
              && CenterGearPosition!.Value >= 0.99
              && RightGearPosition!.Value >= 0.99
            : GearHandleDown;
    private bool GearPositionsAvailable =>
        LeftGearPosition.HasValue
        && CenterGearPosition.HasValue
        && RightGearPosition.HasValue;
    public bool Engine1FuelFlowDetected =>
        Engine1FuelFlowPph > 0
        || IsPmdg737
        && Engine1Running
        || IsFlyByWireAirbus
        && (Engine1StarterActive || Engine1Running)
        && Engine1N1Percent >= 3;
    public bool Engine2FuelFlowDetected =>
        Engine2FuelFlowPph > 0
        || IsPmdg737
        && Engine2Running
        || IsFlyByWireAirbus
        && (Engine2StarterActive || Engine2Running)
        && Engine2N1Percent >= 3;
    public bool Engine1StartStabilized =>
        IsFlyByWireAirbus && FbwEngine1State == 1
        || Engine1Running
        && !Engine1StarterActive
        && Engine1N1Percent >= 15
        && Engine1FuelFlowDetected;
    public bool Engine2StartStabilized =>
        IsFlyByWireAirbus && FbwEngine2State == 1
        || Engine2Running
        && !Engine2StarterActive
        && Engine2N1Percent >= 15
        && Engine2FuelFlowDetected;
    public bool ReverseThrustEngaged =>
        Engine1ReverseEngaged || Engine2ReverseEngaged;
    public bool GroundSpoilersDeployed =>
        LeftSpoilerPositionPercent > 5
        && RightSpoilerPositionPercent > 5;

    public bool AllFuelPumpsOff =>
        FuelPump1State < 0.5
        && FuelPump2State < 0.5
        && FuelPump3State < 0.5
        && FuelPump4State < 0.5
        && FuelPump5State < 0.5
        && FuelPump6State < 0.5;

    public bool AllAdirsNav =>
        Math.Abs(Adirs1SelectorState - 1) < 0.1
        && Math.Abs(Adirs2SelectorState - 1) < 0.1
        && Math.Abs(Adirs3SelectorState - 1) < 0.1;

    public bool PmdgIrsSelectorsNav =>
        !IsSupportedBoeing737
        || Math.Abs(Adirs1SelectorState - 2) < 0.1
        && Math.Abs(Adirs2SelectorState - 2) < 0.1;

    public bool PmdgIrsOnDcExtinguished =>
        !IsSupportedBoeing737
        || !IrsLeftOnDcLightOn
        && !IrsRightOnDcLightOn;

    public bool PmdgIrsReady =>
        !IsSupportedBoeing737
        || PmdgIrsSelectorsNav
        && IrsAligned
        && PmdgIrsOnDcExtinguished
        && !IrsLeftAlignLightOn
        && !IrsRightAlignLightOn
        && !IrsLeftFault
        && !IrsRightFault;

    public bool FlapsAtDetent(int detent)
    {
        if (IsSupportedBoeing737)
        {
            return Boeing737FlapsAtDetent(detent);
        }

        if (IsIniBuildsA321Lr)
        {
            return A321FlapsAtDetent(detent);
        }

        if (IsFlyByWireAirbus)
        {
            return FlyByWireFlapsAtDetent(detent);
        }

        return LegacyA320FlapsAtDetent(detent);
    }

    public bool BoeingFlapsAtSetting(int flaps) =>
        IsSupportedBoeing737
            ? FlapsAtBoeingSetting(flaps)
            : FlapsAtDetent(flaps);

    private bool LegacyA320FlapsAtDetent(int detent)
    {
        if (Math.Abs(FlapsHandleIndex - detent) < 0.1)
        {
            return true;
        }

        // The FlyByWire A32NX can briefly report inconsistent handle values
        // while the physical flap surfaces have already reached the requested
        // position. In the landing test it reported handle detent 1 with the
        // surfaces clean, and also used 5 for FULL while our flow model uses 4.
        // When the handle readback is flagged as suspicious, use the surface
        // position as the truth source instead of blocking the procedure.
        if (!FlapReadbackSane || detent == 4 && FlapsHandleIndex > 4.1)
        {
            return FlapSurfacesMatchDetent(detent);
        }

        return false;
    }

    private bool A321FlapsAtDetent(int detent)
    {
        // The iniBuilds A321 can report both generic flap-surface SimVars as
        // clean while its physical cockpit handle is still at detent 1. The
        // handle index is therefore the authority for this aircraft; accepting
        // the surface fallback here makes Flow 7 skip the retract command.
        return A321ControlProfile.FlapsAtDetent(FlapsHandleIndex, detent);
    }

    private bool FlyByWireFlapsAtDetent(int detent)
    {
        // The A32NX native handle LVar tracks the cockpit lever. Its flap
        // surfaces can already be clean while the lever remains at CONFIG 1,
        // so surface fallback would skip the required lever retraction.
        // Some FBW versions expose FULL as handle index 5 instead of 4.
        return detent == 4
            ? FlapsHandleIndex >= 3.9
            : Math.Abs(FlapsHandleIndex - detent) < 0.1;
    }

    private bool Boeing737FlapsAtDetent(int detent)
    {
        if (detent == 0)
        {
            return FlapsHandleIndex <= 0.1 || FlapSurfacesMatchDetent(0);
        }

        var handleIndex = (int)Math.Round(FlapsHandleIndex);
        return detent switch
        {
            1 => handleIndex >= 1,
            2 => handleIndex >= 3,
            4 => handleIndex >= 7,
            _ => Math.Abs(FlapsHandleIndex - detent) < 0.1
        };
    }

    private bool FlapSurfacesMatchBoeingFlaps(int flaps)
    {
        var maximumSurface =
            Math.Max(LeftFlapPositionPercent, RightFlapPositionPercent);
        return flaps switch
        {
            1 => maximumSurface is >= 1 and <= 10,
            2 => maximumSurface is >= 5 and <= 18,
            5 => maximumSurface is >= 10 and <= 30,
            10 => maximumSurface is >= 20 and <= 45,
            15 => maximumSurface is >= 30 and <= 55,
            25 => maximumSurface is >= 50 and <= 75,
            30 => maximumSurface >= 65,
            40 => maximumSurface >= 80,
            _ => false
        };
    }

    private bool FlapsAtBoeingSetting(int flaps)
    {
        return flaps switch
        {
            <= 0 => FlapsAtDetent(0),
            1 => Boeing737FlapsAtDetent(1),
            2 => Math.Round(FlapsHandleIndex) >= 2,
            5 => Boeing737FlapsAtDetent(2),
            10 => Math.Round(FlapsHandleIndex) >= 4,
            15 => Math.Round(FlapsHandleIndex) >= 5,
            25 => Math.Round(FlapsHandleIndex) >= 6,
            30 => Boeing737FlapsAtDetent(4),
            40 => Math.Round(FlapsHandleIndex) >= 8,
            _ => FlapsHandleIndex > 0
        };
    }

    private bool FlapSurfacesMatchDetent(int detent)
    {
        var maximumSurface =
            Math.Max(LeftFlapPositionPercent, RightFlapPositionPercent);
        return detent switch
        {
            0 => maximumSurface <= 1,
            1 => maximumSurface is >= 5 and <= 18,
            2 => maximumSurface is >= 18 and <= 35,
            3 => maximumSurface is >= 35 and <= 75,
            4 => maximumSurface >= 90,
            _ => false
        };
    }
}

internal sealed class AircraftExitState
{
    public AircraftExitState(
        int index,
        double type,
        double openPercent,
        double positionX,
        double positionY,
        double positionZ)
    {
        Index = index;
        Type = type;
        OpenPercent = openPercent;
        PositionX = positionX;
        PositionY = positionY;
        PositionZ = positionZ;
    }

    public int Index { get; }
    public double Type { get; }
    public double OpenPercent { get; }
    public double PositionX { get; }
    public double PositionY { get; }
    public double PositionZ { get; }
    public bool IsConfigured =>
        Math.Abs(PositionX) >= 0.01
        || Math.Abs(PositionY) >= 0.01
        || Math.Abs(PositionZ) >= 0.01;
    public bool IsRequiredDoor => IsConfigured && Type is >= 0 and <= 1;
}
