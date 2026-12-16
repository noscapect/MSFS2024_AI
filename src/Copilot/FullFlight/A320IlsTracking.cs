using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

namespace Msfs2024Ai.Copilot.FullFlight;

// The iniBuilds AP lights are native, not flight-mode annunciators. Supplement
// missing generic capture bits only while the aircraft actually tracks the beam.
internal sealed class A320IlsTracking
{
    private DateTime _last;
    private DateTime? _locSince, _gsSince;
    private int _frequency;
    private (bool Dual, bool Loc, bool Gs) _reported;

    internal bool Update(ref A320FlightSensors data, A320TabletLoading.ArrivalIls ils, DateTime now)
    {
        if (_frequency != ils.FrequencyHz || now < _last || now - _last > TimeSpan.FromSeconds(1))
            _locSince = _gsSince = null;
        _frequency = ils.FrequencyHz;
        _last = now;
        var dual = data.Ap1Engaged && data.Ap2Light == 1;
        var final = A320ArrivalProfile.Geometry(ils, data);
        var inbound = data.Ap1Engaged && data.OnGround == 0 && data.GroundSpeed is >= 60 and <= 260
            && Math.Abs(TaxiPosition.Turn(data.MagneticHeading, ils.Course)) <= 15
            && final is { Inbound: true, Along: <= 20 };
        bool Localizer(double mhz, double loc, double cdi) =>
            CopilotService.TunedToIls(mhz, ils.FrequencyHz) && loc != 0 && Math.Abs(cdi) <= 16;
        var loc3 = Localizer(data.Nav3Mhz, data.Nav3Loc, data.Nav3Cdi);
        var loc4 = Localizer(data.Nav4Mhz, data.Nav4Loc, data.Nav4Cdi);
        var centered = loc3 && data.Nav3Gs != 0 && Math.Abs(data.Nav3Gsi) <= 18
            || loc4 && data.Nav4Gs != 0 && Math.Abs(data.Nav4Gsi) <= 18;
        // Allow intercept transients, but reject crossing the beam level or
        // climbing. Each receiver must supply both deviations on the same ILS.
        var slope = -data.VerticalSpeed / Math.Max(1, data.GroundSpeed);
        var following = inbound && centered && slope is >= 2.5 and <= 8.5;
        if (inbound && (loc3 || loc4) && (dual || data.ApproachArmed || following))
            _locSince ??= now;
        else _locSince = null;
        if (following) _gsSince ??= now;
        else _gsSince = null;
        if (_locSince is DateTime loc && now - loc >= TimeSpan.FromSeconds(2))
        {
            data.LocalizerCaptured = 1;
            if (_gsSince is DateTime gs && now - gs >= TimeSpan.FromSeconds(2))
                data.GlideSlopeCaptured = 1;
        }
        var status = (dual, data.LocalizerCaptured != 0, data.GlideSlopeCaptured != 0);
        if (_reported == status) return false;
        _reported = status;
        return true;
    }
}
