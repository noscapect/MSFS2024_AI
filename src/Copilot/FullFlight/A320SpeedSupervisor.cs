namespace Msfs2024Ai.Copilot.FullFlight;

// Per-flight controller. The managed-speed push is directional. A/THR is
// a toggle. Require stable CLB and agreement across native and generic signals.
internal sealed class A320SpeedSupervisor
{
    internal enum Action { None, ManagedSpeed, EngageThrust }
    private DateTime _last, _nextSpeed, _nextThrust, _sample;
    private DateTime? _selectedSince, _offSince;
    private bool _seenThrust, _managed, _active, _armed;
    private double _sampleSpeed;
    public bool Limiting { get; private set; }
    public bool Report { get; private set; }
    public int ThrustEngagementAttempts { get; private set; }
    public bool ThrustEngagementVerified { get; private set; }

    internal Action Update(A320FlightSensors data, DateTime now, bool speedRestricted = false,
        bool climbThrustLimited = false)
    {
        var managed = data.SpeedDot == 1 && data.SpeedDashed == 1;
        var active = data.NativeAtOn == 1 || data.AutoThrottleActive == 1;
        var armed = data.NativeAthrLight == 1 || data.AutoThrottleArmed == 1;
        var gap = now - _last > TimeSpan.FromSeconds(2);
        Report = gap || managed != _managed || active != _active || armed != _armed;
        _managed = managed;
        _active = active;
        _armed = armed;
        _last = now;
        ThrustEngagementVerified = false;
        if (gap)
        {
            _selectedSince = _offSince = null;
            _sample = default;
        }
        if (data.OnGround != 0 || data.ApproachArmed || data.LocalizerCaptured != 0 || data.GlideSlopeCaptured != 0)
        {
            _selectedSince = _offSince = null;
            ThrustEngagementAttempts = 0;
            _nextThrust = default;
            Limiting = false;
            return Action.None;
        }
        _seenThrust |= active || armed;
        if (active && ThrustEngagementAttempts > 0 && data.ClimbDetent && !climbThrustLimited)
        {
            ThrustEngagementVerified = true;
            ThrustEngagementAttempts = 0;
            _nextThrust = default;
        }
        var stable = data.Agl >= 1500 && data.FlapsClean && Math.Abs(data.VerticalSpeed) < 600;
        var limit = (managed || speedRestricted) && data.SelectedSpeed is >= 220 and <= 340
            ? Math.Min(335, data.SelectedSpeed + 15) : 335;
        var previous = Limiting;
        if (!stable || data.Ias < limit - 10) Limiting = false;
        if (_sample == default || now - _sample >= TimeSpan.FromSeconds(2))
        {
            if (_sample != default && stable && data.Ias >= limit && data.Ias > _sampleSpeed + 0.5
                && data.N1First > 75 && data.N1Second > 75)
                Limiting = true;
            _sample = now;
            _sampleSpeed = data.Ias;
        }
        Report |= previous != Limiting;
        if (speedRestricted || data.SpeedDot != 0 || data.Agl < 400) _selectedSince = null;
        else _selectedSince ??= now;

        if (data.NativeAtOn != 0 || data.NativeAthrLight != 0 || data.AutoThrottleActive != 0 || data.AutoThrottleArmed != 0
            || (!_seenThrust && (!data.Ap1Engaged || (!managed && !speedRestricted)))
            || !data.ClimbDetent || data.Agl < 1000 || Limiting || climbThrustLimited)
            _offSince = null;
        else _offSince ??= now;

        if (_offSince is DateTime off && now - off >= TimeSpan.FromSeconds(_seenThrust ? 1 : 4) && now >= _nextThrust)
        {
            ThrustEngagementAttempts++;
            _nextThrust = now.AddSeconds(4);
            _nextSpeed = now.AddSeconds(1);
            return Action.EngageThrust;
        }
        if (_selectedSince is DateTime selected && now - selected >= TimeSpan.FromSeconds(2) && now >= _nextSpeed)
        {
            _nextSpeed = now.AddSeconds(8);
            return Action.ManagedSpeed;
        }
        return Action.None;
    }
}
