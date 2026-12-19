using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot.FullFlight;

// Full Flight simulator guidance. Distances are nautical miles, altitudes feet MSL.
internal sealed class A320ArrivalProfile
{
    internal readonly record struct Final(double Along, double Cross, double Course)
    {
        public double Distance => Math.Sqrt(Along * Along + Cross * Cross);
        public bool Inbound => Along > 0 && Math.Abs(Cross) <= Math.Max(0.7, Along * 0.6);
        public bool CanGuide(double courseError, bool tracking) =>
            Inbound && Along <= 25 && courseError <= (tracking ? 95 : 75);

        public bool AcceptVector(double heading, double magneticCourse, double levelBy, double maximumAngle = 30)
        {
            var angle = TaxiPosition.Turn(magneticCourse, heading);
            if (Math.Abs(angle) > maximumAngle) return false;
            var projected = Cross + Math.Tan(angle * Math.PI / 180) * Math.Max(0, Along - levelBy);
            return Math.Abs(projected) <= 0.6 || (Cross * angle < 0 && projected * Cross <= 0);
        }

        public int InterceptHeading(double magneticCourse, double levelBy, double headingError = 0, double speed = 0)
        {
            // Lead the turn onto final when already closing the centerline.
            var radians = Math.Min(90, Math.Abs(headingError)) * Math.PI / 180;
            var radius = Math.Pow(TaxiPosition.Clamp(speed, 0, 300) * 0.514444, 2) / (9.81 * Math.Tan(22 * Math.PI / 180) * 1852);
            var lead = headingError * Cross < 0 ? radius * (1 - Math.Cos(radians)) : 0;
            var remaining = Math.Sign(Cross) * Math.Max(0, Math.Abs(Cross) - lead);
            var correction = Math.Atan2(remaining, Math.Max(2, Along - levelBy)) * 180 / Math.PI;
            return (int)Math.Round(magneticCourse - TaxiPosition.Clamp(correction, -30, 30) + 360) % 360;
        }

        public bool Missed(double altitude, int target, double captureNm, bool loc, bool gs) =>
            !gs && Inbound && Along <= captureNm + 0.5 &&
            (altitude > target + 500 || !loc && Math.Abs(Cross) > 1.5
             || Along < captureNm - 0.6 && altitude > target + (Along - captureNm) * 318 + 200);
    }

    private readonly double? _lat, _lon;
    private readonly int? _elevation;
    private readonly List<(double Distance, int Altitude)> _steps = new();
    public double? TopOfDescent { get; }
    public int Target { get; private set; }
    public double HeightError { get; private set; }
    public double? Distance { get; private set; }

    internal A320ArrivalProfile(ImportedFlightPlan plan)
    {
        var fixes = A320NativeSimBrief.ArrivalFixes(plan);
        var end = fixes.LastOrDefault(f => f.Identifier == plan.DestinationIcao);
        _lat = plan.DestinationLatitudeDegrees ?? end?.Latitude;
        _lon = plan.DestinationLongitudeDegrees ?? end?.Longitude;
        _elevation = plan.DestinationElevationFeet;
        foreach (var fix in fixes)
        {
            if (fix.Latitude is not double lat || fix.Longitude is not double lon
                || DestinationDistance(lat, lon) is not double nm || nm < 1) continue;
            if (fix.Identifier == "TOD") TopOfDescent = nm;
            if (fix.Stage == "DSC" && fix.AltitudeFeet is int altitude && altitude is >= 1000 and <= 43000
                && (_steps.Count == 0 || nm < _steps.Last().Distance && altitude < _steps.Last().Altitude))
                _steps.Add((nm, altitude));
        }
    }

    private static TaxiPosition Offset(double lat, double lon, double originLat, double originLon) =>
        new(((lon - originLon + 540) % 360 - 180) * 60 * Math.Cos((lat + originLat) * Math.PI / 360),
            (lat - originLat) * 60);

    private double? DestinationDistance(double lat, double lon) =>
        _lat is >= -90 and <= 90 && _lon is >= -180 and <= 180
            ? Offset(lat, lon, _lat.Value, _lon.Value).Length : null;

    internal static Final? Geometry(A320TabletLoading.ArrivalIls? ils, A320FlightSensors data)
    {
        if (ils?.Latitude is not double lat || ils.Longitude is not double lon || ils.TrueCourse is not double course)
            return null;
        var delta = Offset(data.Latitude, data.Longitude, lat, lon);
        return new Final(-delta.Dot(TaxiPosition.Direction(course)) - ils.ThresholdOffsetNm,
            delta.Dot(TaxiPosition.Direction(course + 90)), course);
    }

    // Until the aircraft is inbound, distance to the threshold alone omits
    // the downwind and base legs. Estimate via the final intercept instead.
    internal static double ArrivalDistance(Final final, double levelBy, double courseError)
    {
        if (final.Inbound && courseError <= 75) return final.Distance;
        var along = final.Along - levelBy;
        return levelBy + Math.Sqrt(along * along + final.Cross * final.Cross);
    }

    public static double CaptureDistance(int elevation, int target) => (target - elevation - 50) / 318.0;

    public bool Update(A320FlightSensors data, A320TabletLoading.ArrivalIls? ils, double? runwayDistance,
        bool established, bool descending)
    {
        var geometry = Geometry(ils, data);
        var destination = DestinationDistance(data.Latitude, data.Longitude);
        Distance = geometry?.Distance ?? destination ?? runwayDistance;
        if (Distance is not (>= 0 and <= 220) || !data.Ap1Engaged || data.OnGround != 0
            || data.GlideSlopeCaptured != 0 || (!established && !descending)) return false;
        int? elevation = ils?.ThresholdFeet ?? _elevation;
        if (elevation == null && TopOfDescent == null) return false;
        var nm = Distance.Value;
        var speed = TaxiPosition.Clamp(data.GroundSpeed, 150, 550);
        var lead = speed / 120; // 30 seconds for FCU selection and thrust reduction.
        var fix = ils?.InterceptFeet;
        var floor = elevation.HasValue ? Math.Max(3000, elevation.Value + 3000) : 10000;
        if (fix.HasValue) floor = Math.Max(floor, fix.Value);
        floor = (int)Math.Ceiling(floor / 100.0) * 100;
        var levelBy = elevation.HasValue && fix.HasValue ? CaptureDistance(elevation.Value, fix.Value) + 4 : 11;
        var inbound = geometry is { } line && ils != null && line.Inbound
            && Math.Abs(TaxiPosition.Turn(data.MagneticHeading, ils.Course)) <= 75;
        if (geometry is { } runway && ils != null)
            nm = ArrivalDistance(runway, levelBy, Math.Abs(TaxiPosition.Turn(data.MagneticHeading, ils.Course)));
        var path = floor + Math.Max(0, nm - levelBy - 3) * 280;
        var tod = TopOfDescent ?? 0;
        var start = Math.Max(tod, levelBy + 3 + Math.Max(0, data.Altitude - floor) / 280);
        if (Target == 0 && nm > start + lead) return false;

        // Follow the release's descending fixes when they demand an earlier
        // descent. Skip fixes already passed and never climb back to a step.
        int? next = null;
        foreach (var step in _steps)
        {
            var remaining = (destination ?? nm) - step.Distance;
            if (remaining <= lead || step.Altitude >= data.Altitude - 400) continue;
            next = Math.Max(floor, step.Altitude);
            path = Math.Min(path, next.Value + remaining * 300);
            break;
        }
        HeightError = inbound ? data.Altitude - path : 0;
        // Without another descent fix, use intermediate FCU steps instead
        // of selecting the terminal altitude at the top of descent.
        var envelope = Math.Ceiling((path - 1500) / 1000) * 1000;
        var aim = Math.Max(floor, Math.Min(next ?? 43000, envelope));
        if (!inbound)
        {
            // A managed DES selection is a lower limit. The FMGS determines
            // when to leave each STAR constraint, including level segments.
            // Never use the radial envelope to force an off-axis terminal descent.
            if (next.HasValue && (data.ManagedHeading || next.Value >= 10000)) aim = next.Value;
            else if (data.ManagedHeading && elevation is int field && fix is int faf
                && faf - field is >= 1200 and <= 6000 && geometry.HasValue)
                // Leave room to descend along the base leg. Reserve the FAF
                // itself for the inbound intercept logic.
                aim = Math.Max(floor, Math.Ceiling((faf + 250 * Math.Max(0, nm - levelBy)) / 500) * 500);
            else aim = Math.Max(10000, Math.Max(floor, envelope));
        }
        else if (next == null && nm <= levelBy + 12) aim = floor;
        if (aim >= data.Altitude - 300 && Target == 0) return false;
        if (aim < data.Altitude - 300 && (Target == 0 || aim < Target - 50))
            Target = (int)Math.Ceiling(aim / 100.0) * 100;
        return Target > 0;
    }

    public int Resolve(int atc, bool restricted, int intercept = 0) =>
        restricted ? atc : intercept > 0 ? intercept : Target > 0 ? Math.Min(atc, Target) : atc;

    public static bool UseDrag(double error, bool active, A320FlightSensors data, bool armed) =>
        data.OnGround == 0 && data.Ap1Engaged && data.FlapsClean && !armed && !data.ApproachArmed
        && data.LocalizerCaptured == 0 && data.GlideSlopeCaptured == 0 && data.Agl > 4500
        && data.Ias > 230 && data.Altitude > data.SelectedAltitude + 900
        && data.VerticalSpeed > -3500 && error > (active ? 450 : 1200);
}
