using System.Text.RegularExpressions;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.SayIntentions;
using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot;

internal sealed partial class CopilotService
{
    private string? _sayIntentionsIfrSession;
    private int? _sayIntentionsInitialAltitude;
    private bool _fullFlightSayIntentionsRequestInProgress;

    private bool HasFullFlightIfr(AircraftState state) => state.SayIntentionsAtcActive
        ? _sayIntentionsRuntime.Flight is { } flight && flight.SessionKey == _sayIntentionsIfrSession
        : state.AtcClearedIfr;

    private bool HasVerifiedSayIntentionsIfr(FullFlightAirborne flight) =>
        flight.SayIntentionsSession is { } session && _sayIntentionsRuntime.Flight?.SessionKey == session
        && _sayIntentionsIfrSession == session;

    private void CaptureFullFlightSayIntentionsIfr(SayIntentionsFlightContext flight,
        IEnumerable<SayIntentionsCommunication> communications)
    {
        var radio = communications.Where(item => item.Channel.StartsWith("COM", StringComparison.OrdinalIgnoreCase));
        var clearance = SayIntentionsAtcResponseClassifier.FindRecentClearance("captain-ifr-clearance",
            radio, 0, DateTimeOffset.UtcNow, TimeSpan.FromHours(2));
        if (clearance == null) return;
        var altitude = A320TabletLoading.ReadClimbAltitude(clearance.OutgoingMessage)
            ?? A320TabletLoading.ReadClimbAltitude(clearance.IncomingMessage);
        altitude ??= radio.Where(item => item.Id <= clearance.Id
                && item.OutgoingMessage.IndexOf("cleared to", StringComparison.OrdinalIgnoreCase) >= 0
                && SayIntentionsAtcResponseClassifier.IsRecent(item.TimestampUtc, DateTimeOffset.UtcNow, TimeSpan.FromHours(2)))
            .OrderByDescending(item => item.Id)
            .Select(item => A320TabletLoading.ReadClimbAltitude(item.OutgoingMessage))
            .FirstOrDefault(feet => feet.HasValue);
        if (_sayIntentionsIfrSession != flight.SessionKey) _sayIntentionsInitialAltitude = null;
        _sayIntentionsIfrSession = flight.SessionKey;
        _sayIntentionsInitialAltitude = altitude ?? _sayIntentionsInitialAltitude;
    }

    private async Task<T> RequestFullFlightSayIntentionsClearanceAsync<T>(ImportedFlightPlan plan,
        string request, Func<string, T?> parse, CancellationToken token,
        Func<string, T>? fromLiveTakeoffRunway = null) where T : class
    {
        _fullFlightSayIntentionsRequestInProgress = true;
        try { return await ReadFullFlightSayIntentionsClearanceAsync(plan, request, parse, token, fromLiveTakeoffRunway); }
        finally { _fullFlightSayIntentionsRequestInProgress = false; }
    }

    private async Task<T> ReadFullFlightSayIntentionsClearanceAsync<T>(ImportedFlightPlan plan,
        string request, Func<string, T?> parse, CancellationToken token, Func<string, T>? fromLiveTakeoffRunway) where T : class
    {
        var flight = _sayIntentionsRuntime.Flight
            ?? throw new InvalidOperationException("SayIntentions has no active flight.");
        if (!string.Equals(flight.OriginIcao, plan.OriginIcao, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(flight.DestinationIcao, plan.DestinationIcao, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The SayIntentions flight airports differ from the active SimBrief plan.");
        var hasLiveTakeoffState = flight.TakeoffClearanceRunway != null;
        async Task<T?> CheckLiveTakeoffAsync()
        {
            if (fromLiveTakeoffRunway == null) return null;
            var live = (await _sayIntentionsClient.DiscoverAsync(token)).Context;
            token.ThrowIfCancellationRequested();
            if (live == null) return null;
            if (live.SessionKey != flight.SessionKey)
                throw new InvalidOperationException("The active SayIntentions flight changed during takeoff clearance verification.");
            hasLiveTakeoffState |= live.TakeoffClearanceRunway != null;
            if (string.IsNullOrEmpty(live.FlightId) || !string.Equals(live.CurrentAirport, plan.OriginIcao, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(live.OriginIcao, plan.OriginIcao, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(live.DestinationIcao, plan.DestinationIcao, StringComparison.OrdinalIgnoreCase)
                || live.TakeoffClearanceRunway is not { Length: > 0 } runway) return null;
            var verified = fromLiveTakeoffRunway(runway);
            AppendDashboardLog($"Full Flight confirmed current SayIntentions Tower clearance for runway {runway} from live flight data.");
            return verified;
        }

        if (await CheckLiveTakeoffAsync() is { } liveClearance) return liveClearance;
        if (fromLiveTakeoffRunway != null && !hasLiveTakeoffState)
        {
            var history = await _sayIntentionsClient.GetCommunicationsAsync(flight, token);
            token.ThrowIfCancellationRequested();
            if (CurrentSayIntentionsTakeoffClearance(history, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2)) is { } recent
                && parse(recent.OutgoingMessage) is { } existing)
            {
                AppendDashboardLog("Full Flight reused the current SayIntentions Tower takeoff clearance.");
                return existing;
            }
        }
        if (typeof(T) == typeof(A320TaxiClearance))
        {
            var history = await _sayIntentionsClient.GetCommunicationsAsync(flight, token);
            var now = DateTimeOffset.UtcNow;
            var pushback = SayIntentionsAtcResponseClassifier.FindRecentClearance("captain-pushback-clearance",
                history, 0, now, TimeSpan.FromMinutes(30));
            if (pushback != null)
            {
                var latest = SayIntentionsAtcResponseClassifier.FindRecentClearance("fo-taxi-clearance",
                    history, pushback.Id, now, TimeSpan.FromMinutes(10));
                if (latest != null && !RejectedSayIntentionsInstruction(latest.OutgoingMessage)
                    && parse(latest.OutgoingMessage) is { } existing)
                {
                    AppendDashboardLog("Full Flight reused the SayIntentions taxi clearance issued after pushback.");
                    return existing;
                }
            }
        }
        if (!await EnsureSayIntentionsCopilotModeAsync(flight, token, desiredOverride: true))
            throw new InvalidOperationException("SayIntentions did not accept the First Officer handoff.");

        var started = DateTimeOffset.UtcNow;
        if (!await _sayIntentionsClient.AskCopilotAsync(flight, request, token))
            throw new InvalidOperationException("SayIntentions rejected the First Officer clearance request.");

        while (DateTimeOffset.UtcNow - started < TimeSpan.FromMinutes(2))
        {
            token.ThrowIfCancellationRequested();
            if (_sayIntentionsRuntime.Flight?.SessionKey != flight.SessionKey)
                throw new InvalidOperationException("The active SayIntentions flight changed during the clearance request.");
            if (await CheckLiveTakeoffAsync() is { } current) return current;
            if (fromLiveTakeoffRunway != null && hasLiveTakeoffState)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                continue;
            }
            var history = await _sayIntentionsClient.GetCommunicationsAsync(flight, token);
            if (fromLiveTakeoffRunway != null)
            {
                var now = DateTimeOffset.UtcNow;
                if (CurrentSayIntentionsTakeoffClearance(history, now, now - started + TimeSpan.FromSeconds(1)) is { } latest
                    && parse(latest.OutgoingMessage) is { } authority)
                    return authority;
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                continue;
            }
            foreach (var reply in history.OrderByDescending(item => item.Id))
            {
                if (!reply.Channel.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                    || !SayIntentionsAtcResponseClassifier.IsRecent(reply.TimestampUtc, DateTimeOffset.UtcNow,
                        DateTimeOffset.UtcNow - started + TimeSpan.FromSeconds(1))
                    || RejectedSayIntentionsInstruction(reply.OutgoingMessage)) continue;
                if (parse(reply.OutgoingMessage) is { } clearance) return clearance;
            }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
        throw new InvalidOperationException("SayIntentions did not provide a usable clearance within two minutes.");
    }

    private static bool RejectedSayIntentionsInstruction(string text) => Regex.IsMatch(text,
        @"\b(?:expect|unable|negative|cancel(?:led|ed)?|not cleared|do not)\b", RegexOptions.IgnoreCase);

    internal static SayIntentionsCommunication? CurrentSayIntentionsTakeoffClearance(
        IEnumerable<SayIntentionsCommunication> history, DateTimeOffset now, TimeSpan maximumAge)
    {
        foreach (var reply in history.Where(item => item.Channel.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
            && SayIntentionsAtcResponseClassifier.IsRecent(item.TimestampUtc, now, maximumAge)).OrderByDescending(item => item.Id))
        {
            var text = reply.OutgoingMessage;
            if (Regex.IsMatch(text,
                @"\b(?:cancel(?:led|ed)? (?:the )?take[- ]?off|take[- ]?off clearance (?:is )?cancel(?:led|ed)|hold (?:short|position)|line up and wait|stop immediately|(?:not cleared|unable) for take[- ]?off)\b",
                RegexOptions.IgnoreCase)) return null;
            if (!RejectedSayIntentionsInstruction(text) && A320TabletLoading.ReadTakeoffRunway(text) != null) return reply;
        }
        return null;
    }

    private async Task RequestSayIntentionsLandingAsync(FullFlightAirborne flight)
    {
        try
        {
            var clearance = await RequestFullFlightSayIntentionsClearanceAsync(flight.Plan,
                "Report established on final to Tower and request landing clearance.",
                text => A320TabletLoading.ReadArrivalClearance(text, arrivalStarted: true) is { Land: true } landing
                    ? landing : null, flight.Cancellation.Token);
            if (_fullFlightAirborne == flight) ApplyArrivalClearance(flight, clearance);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or
            InvalidOperationException or OperationCanceledException or IOException)
        {
            if (_fullFlightAirborne == flight)
                AppendDashboardLog($"SayIntentions landing clearance could not be verified: {ex.Message}");
        }
    }

    private void ObserveFullFlightSayIntentionsInstruction(SayIntentionsFlightContext source, string text)
    {
        if (_fullFlightAirborne is not { SayIntentionsSession: { } session } flight || source.SessionKey != session
            || !flight.TakeoffCommitted) return;
        if (Regex.IsMatch(text, @"\bgo around\b", RegexOptions.IgnoreCase)
            && !RejectedSayIntentionsInstruction(text))
        {
            flight.AtcError = "SayIntentions instructed a go around.";
            return;
        }
        if (RejectedSayIntentionsInstruction(text)) return;
        if (A320TabletLoading.ReadSpeedLimit(text) is int speed
            && Interlocked.Exchange(ref flight.AtcSpeedLimit, speed) != speed)
            AppendDashboardLog(speed == 0 ? "Full Flight cleared the SayIntentions speed restriction."
                : $"Full Flight applied a SayIntentions speed ceiling of {speed} kt.");
        var descent = A320TabletLoading.ReadArrivalAltitude(text, flight.ClearedAltitude?.Feet ?? int.MaxValue);
        var altitude = descent ?? A320TabletLoading.ReadClimbAltitude(text);
        if (altitude.HasValue)
        {
            var clearance = new A320TabletLoading.AltitudeClearance(altitude.Value, Descent: descent.HasValue);
            if (flight.ClearedAltitude != clearance)
            {
                flight.ClearedAltitude = clearance;
                AppendDashboardLog($"Full Flight recorded SayIntentions {(clearance.Descent ? "descent" : "altitude")} clearance to {clearance.Feet:N0} ft.");
            }
        }
        if (A320TabletLoading.ClearsSchipholVor(text)) flight.SchipholVorCleared = true;
        var arrival = A320TabletLoading.ReadArrivalClearance(text, flight.DescentStarted || descent.HasValue);
        if (arrival != null) ApplyArrivalClearance(flight, arrival);
        if ((flight.DescentStarted || descent.HasValue || arrival != null)
            && A320TabletLoading.ReadArrivalQnh(text) is int qnh)
            flight.ArrivalAtcQnh = qnh;
    }
}
