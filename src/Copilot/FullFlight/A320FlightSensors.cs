using System.Runtime.InteropServices;
using Microsoft.FlightSimulator.SimConnect;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

namespace Msfs2024Ai.Copilot.FullFlight;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct A320FlightSensors
{
    private enum Data { Flight = 702 }
    public const uint RequestId = 799;

    public double Latitude, Longitude, Heading, GroundSpeed, Ias, Pitch, Bank, Agl, Altitude, VerticalSpeed,
        OnGround, ParkingBrake, LeftBrake, RightBrake, Throttle1, Throttle2, N1First, N1Second,
        MasterWarning, NativeWarning, Ap1Light, ManagedHeadingDot, ManagedHeadingDashed, SelectedAltitude,
        DirectorPitch, Elevator, Rudder, Oat, InCloud, Precipitation, Ice,
        Engine1AntiIce, Engine2AntiIce, V1, Vr, V2, RunwayLength, RudderDeflection,
        FlapLimit, FlapHandle, LeftSlat, RightSlat, LeftFlap, RightFlap, Aileron, CaptainBaroMode, FirstOfficerBaroMode;
    public double MagneticHeading, Ap2Light, ApproachHold, ApproachArm, LocalizerCaptured, GlideSlopeCaptured,
        SelectedHeading, SelectedSpeed, AltitudeThousands, CaptainLs, FirstOfficerLs,
        Nav3Mhz, Nav3Loc, Nav3Gs, Nav4Mhz, Nav4Loc, Nav4Gs, SpoilerHandle,
        SpeedDot, SpeedDashed, AutoThrottleActive, AutoThrottleArmed, NativeAtOn, NativeAthrLight,
        Nav3Cdi, Nav3Gsi, Nav4Cdi, Nav4Gsi, NativeApproachButton, GsxDeboarding;
    public double McduFlexTemperature, ActiveFlexTemperature, PerfUplinkPending, NativeFlexDetent, NativeTogaDetent, FlexTargetN1;
    public double NativeVapp, NativeManagedSpeed;
    public int? PerfApproachVapp => NativeVapp is >= 100 and <= 190 ? (int)Math.Round(NativeVapp) : null;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string NextWaypoint;

    public bool FlapsClean => Math.Abs(FlapHandle) < 0.1
        && LeftSlat is >= 0 and <= 0.02 && RightSlat is >= 0 and <= 0.02
        && LeftFlap is >= 0 and <= 0.02 && RightFlap is >= 0 and <= 0.02;
    public bool Idle => Throttle1 is >= -2 and <= 5 && Throttle2 is >= -2 and <= 5;
    public bool CanWaitForFrames(TimeSpan age) =>
        Ap1Engaged && OnGround == 0 && Agl > 2500 && GlideSlopeCaptured == 0
        && age < TimeSpan.FromSeconds(30);

    public bool Ap1Engaged => Ap1Light == 1;
    public bool ApproachArmed => NativeApproachButton == 1 || ApproachHold != 0 || ApproachArm != 0
        || (Ap1Engaged && Ap2Light == 1);
    public bool IlsCaptured => LocalizerCaptured != 0 && GlideSlopeCaptured != 0;
    public bool ManagedHeading => ManagedHeadingDot == 1 && ManagedHeadingDashed == 1;
    public bool CanResumeManagedFlight => OnGround == 0 && ValidFlightParameters && WarningsClear
        && Ap1Engaged && ManagedHeading && FlapsClean && SelectedAltitude is >= 1000 and <= 43000;
    public bool CaptainStandard => CaptainBaroMode is 2 or 3;
    public bool FirstOfficerStandard => FirstOfficerBaroMode is 2 or 3;
    public bool HoldsSelectedAltitude(int altitude, double maximumVerticalSpeed) =>
        Math.Abs(SelectedAltitude - altitude) <= 50 && Math.Abs(Altitude - altitude) <= 250
        && Math.Abs(VerticalSpeed) <= maximumVerticalSpeed;
    public bool WarningsClear => MasterWarning == 0 && NativeWarning == 0;
    public bool TaxiThrust => Throttle1 is >= -2 and <= 32 && Throttle2 is >= -2 and <= 32
        && N1First is >= 0 and <= 45 && N1Second is >= 0 and <= 45;
    public bool MatchesTakeoffPerformance(A320TabletLoading.TakeoffPerformance performance) =>
        ValidPerformance && PerfUplinkPending == 0 && V1 == performance.V1 && Vr == performance.Vr && V2 == performance.V2
        && McduFlexTemperature == performance.FlexTemperature && ActiveFlexTemperature == performance.FlexTemperature;

    public bool TakeoffDetentVerified(bool flex) =>
        flex ? NativeFlexDetent == 1 && NativeTogaDetent == 0 : NativeTogaDetent == 1;

    public bool TakeoffThrustVerified(double secondsSinceBrakeRelease, bool flex = false)
    {
        var minimumN1 = flex ? FlexTargetN1 - 8 : 80;
        return (!flex || FlexTargetN1 is >= 65 and <= 110)
            && N1First >= minimumN1 && N1First <= 110 && N1Second >= minimumN1 && N1Second <= 110
            && Math.Abs(N1First - N1Second) < 10
            && GroundSpeed * 0.514444 >= 1.25 * secondsSinceBrakeRelease;
    }
    public bool ClimbDetent => Throttle1 is >= 66 and <= 82 && Throttle2 is >= 66 and <= 82;
    public bool IceProtectionRequired => Ice > 0.1 || (Oat <= 10 && (InCloud != 0 || ((int)Precipitation & 12) != 0));
    public bool IceProtectionSet => (Engine1AntiIce != 0) == IceProtectionRequired && (Engine2AntiIce != 0) == IceProtectionRequired;
    public bool ValidPerformance => V1 is >= 100 and <= 180 && Vr >= V1 && Vr <= 185 && V2 >= Vr && V2 <= 190
        && RunwayLength >= 5900;
    public bool ValidFlightParameters => Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180
        && Heading is >= 0 and <= 360 && GroundSpeed is >= 0 and <= 600 && Ias is >= 0 and <= 400
        && Pitch is >= -90 and <= 90 && Bank is >= -180 and <= 180 && Math.Abs(VerticalSpeed) <= 15000;

    public static void Register(SimConnect connection)
    {
        foreach (var (name, unit) in new[]
        {
            ("PLANE LATITUDE", "Degrees"), ("PLANE LONGITUDE", "Degrees"), ("PLANE HEADING DEGREES TRUE", "Degrees"),
            ("GROUND VELOCITY", "Knots"), ("AIRSPEED INDICATED", "Knots"),
            ("PLANE PITCH DEGREES", "Degrees"), ("PLANE BANK DEGREES", "Degrees"),
            ("PLANE ALT ABOVE GROUND MINUS CG", "Feet"), ("INDICATED ALTITUDE", "Feet"),
            ("VERTICAL SPEED", "Feet per minute"), ("SIM ON GROUND", "Bool"), ("BRAKE PARKING POSITION", "Bool"),
            ("BRAKE LEFT POSITION", "Percent Over 100"), ("BRAKE RIGHT POSITION", "Percent Over 100"),
            ("GENERAL ENG THROTTLE LEVER POSITION:1", "Percent"), ("GENERAL ENG THROTTLE LEVER POSITION:2", "Percent"),
            ("TURB ENG N1:1", "Percent"), ("TURB ENG N1:2", "Percent"),
            ("MASTER WARNING ACTIVE", "Bool"), ("L:INI_MASTER_WARNING", "Number"),
            ("L:INI_AP1_ON", "Number"), ("L:INI_FCU_HDG_DOT", "Number"), ("L:INI_FCU_HDG_DASHED", "Number"),
            ("AUTOPILOT ALTITUDE LOCK VAR:1", "Feet"), ("AUTOPILOT FLIGHT DIRECTOR PITCH", "Degrees"),
            ("ELEVATOR POSITION", "Position"), ("RUDDER POSITION", "Position"),
            ("AMBIENT TEMPERATURE", "Celsius"), ("AMBIENT IN CLOUD", "Bool"), ("AMBIENT PRECIP STATE", "Mask"),
            ("STRUCTURAL ICE PCT", "Percent"), ("GENERAL ENG ANTI ICE POSITION:1", "Bool"), ("GENERAL ENG ANTI ICE POSITION:2", "Bool"),
            ("L:FMGS_V1_PERF", "Number"), ("L:FMGS_VR_PERF", "Number"), ("L:FMGS_V2_PERF", "Number"),
            ("L:INI_DEP_RUNWAY_LENGTH", "Number"), ("RUDDER DEFLECTION", "Radians"),
            ("FLAPS CURRENT SPEED LIMITATION", "Knots"), ("FLAPS HANDLE INDEX", "Number"),
            ("LEADING EDGE FLAPS LEFT PERCENT", "Percent Over 100"), ("LEADING EDGE FLAPS RIGHT PERCENT", "Percent Over 100"),
            ("TRAILING EDGE FLAPS LEFT PERCENT", "Percent Over 100"), ("TRAILING EDGE FLAPS RIGHT PERCENT", "Percent Over 100"),
            ("AILERON POSITION", "Position"), ("L:XMLVAR_Baro1_Mode", "Number"), ("L:XMLVAR_Baro2_Mode", "Number"),
            ("PLANE HEADING DEGREES MAGNETIC", "Degrees"), ("L:INI_AP2_ON", "Number"),
            ("AUTOPILOT APPROACH HOLD", "Bool"), ("AUTOPILOT APPROACH ARM", "Bool"),
            ("AUTOPILOT APPROACH CAPTURED", "Bool"), ("AUTOPILOT GLIDESLOPE ACTIVE", "Bool"),
            ("AUTOPILOT HEADING LOCK DIR", "Degrees"), ("AUTOPILOT AIRSPEED HOLD VAR", "Knots"),
            ("L:INI_ALTITUDE_STATE", "Number"),
            ("L:INI_LS_CAPTAIN", "Bool"), ("L:INI_LS_FO", "Bool"),
            ("NAV ACTIVE FREQUENCY:3", "MHz"), ("NAV HAS LOCALIZER:3", "Bool"), ("NAV HAS GLIDE SLOPE:3", "Bool"),
            ("NAV ACTIVE FREQUENCY:4", "MHz"), ("NAV HAS LOCALIZER:4", "Bool"), ("NAV HAS GLIDE SLOPE:4", "Bool"),
            ("SPOILERS HANDLE POSITION", "Percent Over 100"),
            ("L:INI_FCU_SPD_DOT", "Number"), ("L:INI_FCU_SPD_DASHED", "Number"),
            ("AUTOTHROTTLE ACTIVE", "Bool"), ("AUTOPILOT THROTTLE ARM", "Bool"),
            ("L:INI_AT_ON", "Number"), ("L:INI_ATHR_LIGHT", "Number"),
            ("NAV CDI:3", "Number"), ("NAV GSI:3", "Number"),
            ("NAV CDI:4", "Number"), ("NAV GSI:4", "Number"), ("L:INI_APPROACH_BUTTON", "Number"),
            ("L:FSDT_GSX_DEBOARDING_STATE", "Number"),
            ("L:FMGS_FLEX_PERF", "Number"), ("L:INI_FLEX_TEMPERATURE", "Number"), ("L:FMGS_SEND_TO_PERF", "Number"),
            ("L:INI_LEVER_IN_FLEX_MCT", "Number"), ("L:INI_LEVER_IN_TOGA", "Number"), ("L:INI_THRUST_FLEX_N1", "Number"),
            ("L:INI_VAPP_SPEED", "Knots"), ("L:INI_MANAGED_SPEED", "Knots")
        })
            connection.AddToDataDefinition(Data.Flight, name, unit, SIMCONNECT_DATATYPE.FLOAT64, 0, SimConnect.SIMCONNECT_UNUSED);
        connection.AddToDataDefinition(Data.Flight, "GPS WP NEXT ID", null, SIMCONNECT_DATATYPE.STRING32, 0,
            SimConnect.SIMCONNECT_UNUSED);
        connection.RegisterDataDefineStruct<A320FlightSensors>(Data.Flight);
    }

    public static void SetUpdates(SimConnect connection, bool enabled) =>
        connection.RequestDataOnSimObject((Request)RequestId, Data.Flight, SimConnect.SIMCONNECT_OBJECT_ID_USER,
            enabled ? SIMCONNECT_PERIOD.VISUAL_FRAME : SIMCONNECT_PERIOD.NEVER, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 0, 0);
}
