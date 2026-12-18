using System.Runtime.InteropServices;
using Microsoft.FlightSimulator.SimConnect;

namespace Msfs2024Ai.Copilot.FullFlight;

internal sealed class A320TaxiFacilities
{
    private enum Definition { DepartureAirport = 700, TaxiSensors }

    public const uint SensorRequest = 700;
    private static uint _nextRequest = 701;
    private readonly uint _request = _nextRequest++;
    private Airport _airport;
    private readonly Dictionary<int, Point> _points = new();
    private readonly List<Edge> _edges = new();
    private readonly Dictionary<int, string> _names = new();
    private readonly List<Runway> _runways = new();
    private readonly Dictionary<int, Parking> _stands = new();
    public bool Received { get; private set; }

    public static void Register(SimConnect connection)
    {
        foreach (var field in new[]
        {
            "OPEN AIRPORT", "LATITUDE", "LONGITUDE",
            "OPEN TAXI_POINT", "TYPE", "BIAS_X", "BIAS_Z", "CLOSE TAXI_POINT",
            "OPEN TAXI_PATH", "TYPE", "WIDTH", "START", "END", "NAME_INDEX", "RUNWAY_NUMBER", "RUNWAY_DESIGNATOR", "CLOSE TAXI_PATH",
            "OPEN TAXI_NAME", "NAME", "CLOSE TAXI_NAME",
            "OPEN TAXI_PARKING", "NAME", "SUFFIX", "NUMBER", "HEADING", "RADIUS", "BIAS_X", "BIAS_Z", "CLOSE TAXI_PARKING",
            "OPEN RUNWAY", "LATITUDE", "LONGITUDE", "HEADING", "LENGTH", "WIDTH",
            "PRIMARY_NUMBER", "PRIMARY_DESIGNATOR", "SECONDARY_NUMBER", "SECONDARY_DESIGNATOR", "CLOSE RUNWAY",
            "CLOSE AIRPORT"
        })
            connection.AddToFacilityDefinition(Definition.DepartureAirport, field);

        connection.RegisterFacilityDataDefineStruct<Airport>(SIMCONNECT_FACILITY_DATA_TYPE.AIRPORT);
        connection.RegisterFacilityDataDefineStruct<Point>(SIMCONNECT_FACILITY_DATA_TYPE.TAXI_POINT);
        connection.RegisterFacilityDataDefineStruct<Edge>(SIMCONNECT_FACILITY_DATA_TYPE.TAXI_PATH);
        connection.RegisterFacilityDataDefineStruct<Label>(SIMCONNECT_FACILITY_DATA_TYPE.TAXI_NAME);
        connection.RegisterFacilityDataDefineStruct<Runway>(SIMCONNECT_FACILITY_DATA_TYPE.RUNWAY);
        connection.RegisterFacilityDataDefineStruct<Parking>(SIMCONNECT_FACILITY_DATA_TYPE.TAXI_PARKING);

        foreach (var (name, unit) in new[]
        {
            ("PLANE LATITUDE", "Degrees"), ("PLANE LONGITUDE", "Degrees"), ("PLANE HEADING DEGREES TRUE", "Degrees"),
            ("GROUND VELOCITY", "Knots"), ("VELOCITY BODY Z", "Knots"), ("SIM ON GROUND", "Bool"),
            ("BRAKE PARKING POSITION", "Bool"), ("GEAR CENTER STEER ANGLE", "Degrees"),
            ("BRAKE LEFT POSITION", "Percent Over 100"), ("BRAKE RIGHT POSITION", "Percent Over 100"),
            ("GENERAL ENG THROTTLE LEVER POSITION:1", "Percent"), ("GENERAL ENG THROTTLE LEVER POSITION:2", "Percent"),
            ("TURB ENG N1:1", "Percent"), ("TURB ENG N1:2", "Percent"),
            ("MASTER WARNING ACTIVE", "Bool"), ("MASTER CAUTION ACTIVE", "Bool"),
            ("L:INI_MASTER_WARNING", "Number"), ("L:INI_MASTER_CAUTION", "Number"), ("SURFACE TYPE", "Enum")
        })
            connection.AddToDataDefinition(Definition.TaxiSensors, name, unit, SIMCONNECT_DATATYPE.FLOAT64, 0, SimConnect.SIMCONNECT_UNUSED);
        connection.RegisterDataDefineStruct<Sensors>(Definition.TaxiSensors);
    }

    public void Request(SimConnect connection, string airport) =>
        connection.RequestFacilityData(Definition.DepartureAirport, (Request)_request, airport, "");

    public static void SetSensorUpdates(SimConnect connection, bool enabled) =>
        connection.RequestDataOnSimObject((Request)SensorRequest, Definition.TaxiSensors, SimConnect.SIMCONNECT_OBJECT_ID_USER,
            enabled ? SIMCONNECT_PERIOD.VISUAL_FRAME : SIMCONNECT_PERIOD.NEVER, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 0, 0);

    public void Receive(SIMCONNECT_RECV_FACILITY_DATA packet)
    {
        if (packet.UserRequestId != _request || Received || packet.Data.Length == 0) return;
        switch (packet.Data[0])
        {
            case Airport airport: _airport = airport; break;
            case Point point: _points[(int)packet.ItemIndex] = point; break;
            case Edge edge: _edges.Add(edge); break;
            case Label label: _names[(int)packet.ItemIndex] = label.Name.Trim(); break;
            case Runway runway: _runways.Add(runway); break;
            case Parking stand: _stands[(int)packet.ItemIndex] = stand; break;
        }
    }

    public void Complete(SIMCONNECT_RECV_FACILITY_DATA_END packet)
    {
        if (packet.RequestId == _request) Received = true;
    }

    public PushbackLane? FindPushbackLane(TaxiPosition stand, double heading, string runway) =>
        PushbackLane.Find(stand, heading, runway, TaxiNodes(), TaxiEdges(), RunwayGeometry());

    public A320TaxiRoute? Plan(Sensors sensors, A320TaxiClearance clearance, out string error)
        => A320TaxiRoute.Plan(Project(sensors.Latitude, sensors.Longitude), sensors.TrueHeading, TaxiNodes(),
            TaxiEdges(), RunwayGeometry(), clearance, out error, requireRunwayEntry: true,
            pavedStart: sensors.OnGround != 0 && sensors.PavedSurface, allowHoldOnly: true);

    public A320RunwayEntry? PlanRunwayEntry(A320FlightSensors sensors, string runway, TaxiPosition? verifiedHold)
        => A320RunwayEntry.Plan(Project(sensors.Latitude, sensors.Longitude), sensors.Heading, runway,
            TaxiNodes(), TaxiEdges(), RunwayGeometry(), verifiedHold);

    public A320RunwayEntry? VerifyRunwayLineup(A320FlightSensors sensors, string runway) =>
        A320RunwayEntry.AtLineup(Project(sensors.Latitude, sensors.Longitude), sensors.Heading, runway, RunwayGeometry());

    public A320ArrivalGroundRoute.Exit? PlanArrivalExit(A320FlightSensors sensors, string runway) =>
        A320ArrivalGroundRoute.FindExit(Project(sensors.Latitude, sensors.Longitude), sensors.Heading,
            sensors.GroundSpeed, runway, TaxiNodes(), TaxiEdges(), RunwayGeometry());

    public A320ArrivalGroundRoute.StandRoute? PlanArrivalStand(A320FlightSensors sensors, A320ArrivalTaxiClearance clearance)
    {
        var stands = _stands.Select(pair => (Node: -1 - pair.Key, Stand: pair.Value)).ToArray();
        var matching = stands.Where(pair => StandName(pair.Stand) == clearance.Stand && pair.Stand.Radius >= 17).ToArray();
        if (matching.Length != 1) return null;
        var target = matching[0];
        var nodes = TaxiNodes();
        foreach (var stand in stands)
            nodes[stand.Node] = new TaxiNode(new TaxiPosition(stand.Stand.X, stand.Stand.Z), 1);
        var edges = TaxiEdges().Concat(_edges.Where(edge => edge.Type == 3 && _stands.ContainsKey(edge.End))
            .Select(edge => new TaxiEdge(edge.Start, -1 - edge.End, Math.Max(12, edge.Width), "", false, ""))).ToArray();
        return A320ArrivalGroundRoute.FindStand(Project(sensors.Latitude, sensors.Longitude), sensors.Heading,
            clearance, target.Node, target.Stand.Heading, nodes, edges, RunwayGeometry());
    }

    private static string StandName(Parking stand)
    {
        static string Letter(int code) => code is >= 12 and <= 37 ? ((char)('A' + code - 12)).ToString() : "";
        var prefix = Letter(stand.Name);
        return prefix + stand.Number.ToString(System.Globalization.CultureInfo.InvariantCulture) + Letter(stand.Suffix);
    }

    private Dictionary<int, TaxiNode> TaxiNodes() => _points.ToDictionary(pair => pair.Key,
        pair => new TaxiNode(new TaxiPosition(pair.Value.X, pair.Value.Z), pair.Value.Type));

    private TaxiEdge[] TaxiEdges() => _edges.Where(edge => edge.Type is 1 or 2 or 4)
        .Select(edge => new TaxiEdge(edge.Start, edge.End, edge.Width,
            _names.TryGetValue(edge.NameIndex, out var label)
                ? string.Concat(label.Where(character => !char.IsWhiteSpace(character))).ToUpperInvariant() : "",
            edge.Type == 2, RunwayName(edge.RunwayNumber, edge.Designator))).ToArray();

    private TaxiRunway[] RunwayGeometry() => _runways.Select(runway =>
        new TaxiRunway(Project(runway.Latitude, runway.Longitude), runway.Heading,
            runway.Length, runway.Width, RunwayName(runway.PrimaryNumber, runway.PrimaryDesignator),
            RunwayName(runway.SecondaryNumber, runway.SecondaryDesignator))).ToArray();

    public TaxiPosition Project(double latitude, double longitude)
    {
        const double metersPerDegree = Math.PI * 6378137 / 180;
        return new TaxiPosition(((longitude - _airport.Longitude + 540) % 360 - 180)
            * metersPerDegree * Math.Cos(_airport.Latitude * Math.PI / 180),
            (latitude - _airport.Latitude) * metersPerDegree);
    }

    private static string RunwayName(int number, int designator) => number is >= 1 and <= 36
        ? number.ToString("00") + (designator switch { 1 => "L", 2 => "R", 3 => "C", _ => "" }) : "";

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Airport { public double Latitude, Longitude; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Point { public int Type; public float X, Z; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Edge { public int Type; public float Width; public int Start, End, NameIndex, RunwayNumber, Designator; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Parking { public int Name, Suffix; public uint Number; public float Heading, Radius, X, Z; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi, Pack = 1)]
    private struct Label { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Runway
    {
        public double Latitude, Longitude;
        public float Heading, Length, Width;
        public int PrimaryNumber, PrimaryDesignator, SecondaryNumber, SecondaryDesignator;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct Sensors
    {
        public double Latitude, Longitude, TrueHeading, GroundSpeed, ForwardSpeed, OnGround, ParkingBrake,
            SteeringAngle, LeftBrake, RightBrake, Throttle1, Throttle2, N1First, N1Second, MasterWarning, MasterCaution,
            NativeWarning, NativeCaution, SurfaceType;

        public bool PavedSurface => SurfaceType is 0 or 4 or 17 or 23;
        public bool WarningsClear => MasterWarning == 0 && MasterCaution == 0 && NativeWarning == 0 && NativeCaution == 0;
        public bool ThrottlesIdle => Math.Abs(Throttle1) <= 5 && Math.Abs(Throttle2) <= 5;
        public bool TaxiPowerInRange => Throttle1 is >= -2 and <= 32 && Throttle2 is >= -2 and <= 32
            && N1First is >= 0 and <= 45 && N1Second is >= 0 and <= 45;
    }
}
