using System.Globalization;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.RegularExpressions;
using Msfs2024Ai.Copilot.Diagnostics;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed partial class A320TabletLoading
{
    internal static int EffectiveCruiseAltitude(int planned, int cleared) => Math.Max(planned, cleared);

    internal sealed record TakeoffAuthority(string Identity, string Runway, int InitialAltitude);
    internal sealed record AltitudeClearance(int Feet, bool Descent = false);
    internal sealed record ArrivalClearance(string? Runway = null, int? Heading = null, bool Land = false,
        bool AltitudeRestricted = false, bool LocalizerIntercept = false);

    internal static string? ReadTakeoffRunway(string message)
    {
        if (!Regex.IsMatch(message, @"\bcleared\s+(?:for\s+)?take\s?off\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(message, @"\b(?:cancel|hold short|line up and wait)\b", RegexOptions.IgnoreCase)) return null;
        return ReadRunway(message);
    }

    private static string? ReadRunway(string message)
    {
        var runway = Regex.Match(message, @"\brunway\s+([0-9]{1,2})\s*(left|right|center|centre|[LRC](?=\b))?\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!runway.Success || !int.TryParse(runway.Groups[1].Value, out var number) || number is < 1 or > 36) return null;
        return number.ToString("00", CultureInfo.InvariantCulture)
            + runway.Groups[2].Value.ToUpperInvariant().Substring(0, Math.Min(1, runway.Groups[2].Length));
    }

    // null means no speed instruction, zero explicitly releases the limit.
    internal static int? ReadSpeedLimit(string text)
    {
        if (Regex.IsMatch(text, @"\b(?:expect|unable|negative|do not)\b", RegexOptions.IgnoreCase)) return null;
        if (Regex.IsMatch(text, @"\b(?:resume (?:own |normal |published )?speed|(?:cancel |no )speed restrictions?|speed restrictions? (?:(?:are|were|have been) )?(?:cancelled|canceled|lifted))\b", RegexOptions.IgnoreCase)) return 0;
        var match = Regex.Match(text, @"\b(?:keep|maintain|reduce|limit)?\s*(?:your\s+)?speed\s+(?:at or below|not above|no more than|to|below|maximum)\s+(\d{2,3})\s*(?:knots?|kts?)\b", RegexOptions.IgnoreCase);
        if (!match.Success)
            match = Regex.Match(text, @"\b(?:speed\s+(\d{2,3})\s*(?:knots?|kts?)\s+or\s+(?:less|below)|(?:slow|reduce)\s+to\s+(\d{2,3})\s*(?:knots?|kts?))\b",
                RegexOptions.IgnoreCase);
        var target = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return match.Success && int.TryParse(target, out var speed) && speed is >= 120 and <= 350 ? speed : null;
    }

    internal static int? ReadClimbAltitude(string message) =>
        ReadAltitude(message, @"(?:climb(?:\s+and\s+maintain|\s+to)?|maintain)");

    internal static int? ReadDescentAltitude(string message) =>
        IsExpectedDescent(message) || Regex.IsMatch(message, @"\b(?:do not|unable to|not cleared to)\s+descend\b", RegexOptions.IgnoreCase)
            ? null : ReadAltitude(message, @"descend(?:\s+now)?(?:\s+(?:and\s+)?maintain|\s+to)?");

    internal static int? ReadArrivalAltitude(string message, int currentClearance)
    {
        var descent = ReadDescentAltitude(message);
        if (descent.HasValue) return descent;
        if (!IsApproachClearance(message)) return null;
        var maintain = ReadAltitude(message, "maintain");
        return maintain < currentClearance ? maintain : null;
    }

    private static bool IsExpectedDescent(string message) =>
        Regex.IsMatch(message, @"\bexpect\b[^.!?]*\bdescend\b", RegexOptions.IgnoreCase);

    internal static bool ClearsSchipholVor(string message) =>
        !Regex.IsMatch(message, @"\b(?:expect|unable|cancel(?:led)?|after|negative|do not)\b", RegexOptions.IgnoreCase)
        && Regex.IsMatch(message, @"\b(?:(?:proceed|fly|cleared)\s+(?:direct(?:\s+to)?|to)|cleared(?:\s+[^.!?]*?\bapproach)?\s+via|direct\s+to)\s+(?:the\s+)?(?:SPL|Schiphol\s+VOR)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsApproachClearance(string message) => Regex.IsMatch(message,
        @"\bcleared\b[^.!?]*\bapproach\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static ArrivalClearance? ReadArrivalClearance(string message, bool arrivalStarted)
    {
        if (Regex.IsMatch(message, @"\b(?:expect|cancel(?:led)?|unable|go around)\b", RegexOptions.IgnoreCase)) return null;
        var runway = ReadRunway(message);
        if (runway != null && Regex.IsMatch(message, @"\bcleared\s+to\s+land\b", RegexOptions.IgnoreCase))
            return new ArrivalClearance(runway, Land: true);
        var approach = runway != null && IsApproachClearance(message)
            && Regex.IsMatch(message, @"\bILS\b", RegexOptions.IgnoreCase);
        if (!arrivalStarted && !approach) return null;
        var heading = Regex.Match(message, @"\b(?:turn\s+(?:left|right)(?:\s+to)?(?:\s+heading)?|(?:fly|maintain)\s+heading)\s+(\d{1,3})\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        int? vector = heading.Success && int.TryParse(heading.Groups[1].Value, out var degrees) && degrees is >= 0 and <= 360
            ? degrees % 360 : null;
        if (!approach && !vector.HasValue) return null;
        return new ArrivalClearance(approach ? runway : null, vector,
            AltitudeRestricted: approach && Regex.IsMatch(message,
                @"\b(?:maintain|descend|above|below|until|altitude|at least)\b", RegexOptions.IgnoreCase),
            LocalizerIntercept: vector.HasValue && (approach || Regex.IsMatch(message,
                @"\bintercept\s+(?:the\s+)?(?:ILS\s+)?(?:locali[sz]er|LOC)\b", RegexOptions.IgnoreCase)));
    }

    internal static int? ReadArrivalQnh(string message)
    {
        var qnh = Regex.Match(message, @"\bQNH\s+(\d{3,4})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return qnh.Success && int.TryParse(qnh.Groups[1].Value, out var pressure) && pressure is >= 850 and <= 1100
            ? pressure : null;
    }

    private static int? ReadAltitude(string message, string instruction)
    {
        var match = Regex.Match(message, @"\b" + instruction + @"\s+(?:(?:flight level|FL)\s*([0-9]{2,3})\b|(?:altitude\s+)?([0-9,]+)\s*(?:ft\b|feet\b))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var level = match.Groups[1].Success;
        if (!int.TryParse(match.Groups[level ? 1 : 2].Value.Replace(",", ""), out var number)) return null;
        var altitude = level ? number * 100 : number;
        return altitude is >= 1000 and <= 43000 && altitude % 100 == 0 ? altitude : null;
    }

    internal async Task<TakeoffAuthority> RequestTakeoffAsync(string runway, CancellationToken sessionToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        var pilot = await ReadTaxiControllerIdentityAsync(token).ConfigureAwait(false);
        var own = AtcCallsignPattern(pilot);
        var page = await OpenCommunicationsAsync(serializer, token).ConfigureAwait(false);
        var sent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var first = await ReadRadioAsync(page, token, pilot).ConfigureAwait(false);
        var previous = new HashSet<string>(first.history.Where(item => !item.outgoing)
            .Select(item => item.text), StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var snapshot = await ReadRadioAsync(page, token, pilot).ConfigureAwait(false);
            var messages = snapshot.history.Where(item => !item.outgoing && own.IsMatch(item.text))
                .Select(item => item.text).ToArray();
            var readback = FindRadioChoice(snapshot, @"^Acknowledge Takeoff Clearance$");
            var request = FindRadioChoice(snapshot, @"^Request Takeoff Clearance(?: IFR)?(?: from .+)?$");
            var lastOrder = messages.LastOrDefault(line => !previous.Contains(line) && IsTakeoffDecision(line));
            if (lastOrder == null && (readback != null || request == null
                && CurrentAcknowledgedTakeoff(snapshot.history, own) != null))
                lastOrder = messages.LastOrDefault(IsTakeoffDecision);
            var clearedRunway = lastOrder == null ? null : ReadTakeoffRunway(lastOrder);
            if (clearedRunway != null && clearedRunway != runway)
                throw new InvalidOperationException($"Tower cleared runway {clearedRunway}, but the aircraft is prepared for {runway}.");
            if (clearedRunway != null && (readback == null || await SendRadioChoiceAsync(page, readback, token).ConfigureAwait(false)))
            {
                var altitude = ReadClimbAltitude(lastOrder!) ?? messages.Reverse().Select(ParseInitialIfrAltitude)
                    .FirstOrDefault(value => value.HasValue);
                if (!altitude.HasValue) throw new InvalidOperationException("The cleared initial climb altitude is unavailable.");
                return new TakeoffAuthority(pilot, runway, altitude.Value);
            }

            var option = request
                ?? FindRadioChoice(snapshot, @"^(?:Tune|Contact)\s+(?:.+?\s+)?Tower(?:\s+on\s+\d+\.\d+)?(?:\s+when ready)?$")
                ?? FindRadioChoice(snapshot, @"^Acknowledge (?:Tower|Frequency|Frequency Change|Handoff)$");
            if (option != null && !NormalizeAtcChoice(option).Contains("VFR") && !sent.Contains(option)
                && await SendRadioChoiceAsync(page, option, token).ConfigureAwait(false)) sent.Add(option);
            await Task.Delay(750, token).ConfigureAwait(false);
        }
    }

    internal async Task MonitorAirborneAtcAsync(TakeoffAuthority authority, Action<AltitudeClearance> altitudeCleared,
        Action<string> instructionUnsupported, CancellationToken token, Action? schipholVorCleared = null,
        Action<int>? arrivalQnhReported = null, Action<ArrivalClearance>? arrivalCleared = null, bool resume = false, bool resumingDescent = false, Action<int>? speedLimit = null)
    {
        var serializer = CreateSerializer();
        DebuggerPage? page = null;
        var own = AtcCallsignPattern(authority.Identity);
        var previous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var latestClearance = authority.InitialAltitude;
        var logged = new HashSet<string>(StringComparer.Ordinal);
        var acknowledgedArrivals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? lastAction = null;
        var reconnecting = false;
        var arrivalStarted = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                page ??= await OpenCommunicationsAsync(serializer, timeout.Token).ConfigureAwait(false);
                var snapshot = await ReadRadioAsync(page, timeout.Token, authority.Identity).ConfigureAwait(false);
                if (reconnecting)
                {
                    AppLog.Write("Full Flight restored departure ATC monitoring.");
                    reconnecting = false;
                }
                foreach (var item in snapshot.history.Where(item => own.IsMatch(item.text) && logged.Add(item.EventKey)))
                    AppLog.Write($"Full Flight radio #{item.sequence} {(item.outgoing ? "pilot" : "ATC")}: {item.text.Trim()}");
                var orders = snapshot.history.Where(item => !item.outgoing && own.IsMatch(item.text)).ToArray();
                var messages = orders.Select(item => item.text).ToArray();
                // MSFS virtualizes the transcript and may leave only its own
                // radio readback visible after an approach or landing exchange.
                foreach (var readback in snapshot.history.Where(item => item.outgoing && own.IsMatch(item.text)))
                    if (ReadArrivalClearance(readback.text, arrivalStarted: false) is { } acknowledged
                        && acknowledgedArrivals.Add(readback.EventKey))
                    {
                        arrivalStarted = true;
                        // Only the controller transcript supplies a heading assignment.
                        arrivalCleared?.Invoke(acknowledged with { Heading = null, LocalizerIntercept = false });
                        AppLog.Write($"Full Flight verified built-in ATC arrival readback: {readback.text}");
                    }
                var lastTakeoff = Array.FindLastIndex(messages, line => ReadTakeoffRunway(line) == authority.Runway);
                if (lastTakeoff >= 0) previous.UnionWith(orders.Take(lastTakeoff + 1).Select(item => item.EventKey));
                if (resume)
                {
                    foreach (var line in messages.Skip(lastTakeoff + 1))
                    {
                        arrivalStarted |= ReadDescentAltitude(line).HasValue || IsApproachClearance(line);
                        if (arrivalStarted && lastTakeoff >= 0 && ClearsSchipholVor(line)) schipholVorCleared?.Invoke();
                        if (arrivalStarted && ReadArrivalQnh(line) is int qnh) arrivalQnhReported?.Invoke(qnh);
                        if (ReadArrivalClearance(line, arrivalStarted) is { } arrival) arrivalCleared?.Invoke(arrival);
                    }
                    // The simulator retains only a rolling history. Takeoff can already be absent.
                    if (messages.Length != 0)
                    {
                        foreach (var line in messages.Skip(lastTakeoff + 1).Reverse())
                        {
                            if (ParseInitialIfrAltitude(line).HasValue || IsExpectedDescent(line)) continue;
                            var descent = ReadArrivalAltitude(line, latestClearance);
                            var altitude = descent ?? ReadClimbAltitude(line);
                            if (!altitude.HasValue) continue;
                            if (resumingDescent && altitude.Value > latestClearance) break;
                            latestClearance = altitude.Value;
                            AppLog.Write($"Full Flight restored ATC {latestClearance} ft from {line}");
                            altitudeCleared(new AltitudeClearance(latestClearance, Descent: descent.HasValue));
                            break;
                        }
                    }
                    foreach (var order in orders.Skip(lastTakeoff + 1).Reverse())
                        if (ReadSpeedLimit(order.text) is int cap)
                        {
                            speedLimit?.Invoke(cap);
                            AppLog.Write($"Full Flight restored ATC speed limit {cap} kt from {order.text}");
                            break;
                        }
                    previous.UnionWith(orders.Select(item => item.EventKey));
                    resume = false;
                }
                foreach (var line in orders.Skip(lastTakeoff + 1).Where(item => previous.Add(item.EventKey)).Select(item => item.text))
                {
                    if (ParseInitialIfrAltitude(line).HasValue) continue;
                    lastAction = null;
                    if (ReadSpeedLimit(line) is int limit)
                    {
                        speedLimit?.Invoke(limit);
                        AppLog.Write($"Full Flight ATC speed limit {limit} kt: {line}");
                    }
                    var descentAltitude = ReadArrivalAltitude(line, latestClearance);
                    arrivalStarted |= descentAltitude.HasValue || IsApproachClearance(line);
                    if (arrivalStarted && ClearsSchipholVor(line)) schipholVorCleared?.Invoke();
                    if (arrivalStarted && ReadArrivalQnh(line) is int qnh) arrivalQnhReported?.Invoke(qnh);
                    var arrival = ReadArrivalClearance(line, arrivalStarted);
                    if (arrival != null) arrivalCleared?.Invoke(arrival);
                    if (arrival?.Heading == null && Regex.IsMatch(line, @"\b(?:cancel takeoff|stop immediately|hold short|turn (?:left|right)|fly (?:runway )?heading|maintain heading|hold at|go around)\b", RegexOptions.IgnoreCase))
                    {
                        instructionUnsupported(line);
                        return;
                    }
                    if (descentAltitude is int descent)
                    {
                        AppLog.Write($"Full Flight ATC descent {latestClearance} -> {descent} ft: {line}");
                        latestClearance = descent;
                        altitudeCleared(new AltitudeClearance(descent, Descent: true));
                    }
                    else if (!IsExpectedDescent(line) && Regex.IsMatch(line, @"\bdescend\b", RegexOptions.IgnoreCase))
                    {
                        instructionUnsupported(line);
                        return;
                    }
                    else if (ReadClimbAltitude(line) is int cleared && cleared > latestClearance)
                    {
                        AppLog.Write($"Full Flight ATC climb {latestClearance} -> {cleared} ft: {line}");
                        latestClearance = cleared;
                        altitudeCleared(new AltitudeClearance(cleared));
                    }
                }
                var option = FindRadioChoice(snapshot, @"^Acknowledge (?:Climb|Descent|Altitude|Altitude Change|Instruction|IFR Instruction|Handoff|Frequency Change|Approach|Landing|Heading|Vector|Direct To)(?: Clearance)?$")
                    ?? FindRadioChoice(snapshot, @"^Contact\s+(?:.+?\s+)?(?:Departure|Center|Centre|Approach)(?:\s+on\s+\d+\.\d+)?$")
                    ?? FindRadioChoice(snapshot, @"^Tune\s+(?:.+?\s+)?(?:Departure|Center|Centre|Approach)\s+on\s+\d+\.\d+$");
                if (option == null && arrivalStarted)
                    option = FindRadioChoice(snapshot, @"^(?:(?:Tune|Contact)\s+(?:.+?\s+)?Tower(?:\s+on\s+\d+\.\d+)?|Request (?:Full Stop )?Landing(?: Clearance)?)$");
                if (option == null) lastAction = null;
                else if (option != lastAction && await SendRadioChoiceAsync(page, option, timeout.Token).ConfigureAwait(false)) lastAction = option;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is
                (HttpRequestException or WebSocketException or OperationCanceledException or IOException or InvalidOperationException))
            {
                if (!reconnecting) AppLog.Write($"Full Flight is reconnecting departure ATC while respecting the last clearance: {ex.Message}");
                reconnecting = true;
                page = null;
            }
            await Task.Delay(reconnecting ? 2500 : 850, token).ConfigureAwait(false);
        }
    }

    private static bool IsTakeoffDecision(string line) => ReadTakeoffRunway(line) != null
        || Regex.IsMatch(line, @"\b(?:cancel takeoff|hold short|hold position|line up and wait|stop immediately|takeoff clearance cancelled)\b",
            RegexOptions.IgnoreCase);

    internal static string? CurrentAcknowledgedTakeoff(IEnumerable<RadioMessage> history, Regex own)
    {
        string? assignedRunway = null;
        var acknowledged = false;
        foreach (var item in history.Where(item => own.IsMatch(item.text)))
        {
            if (!item.outgoing && IsTakeoffDecision(item.text))
            {
                assignedRunway = ReadTakeoffRunway(item.text);
                acknowledged = false;
            }
            else if (item.outgoing && assignedRunway != null && ReadTakeoffRunway(item.text) == assignedRunway)
                acknowledged = true;
        }
        return acknowledged ? assignedRunway : null;
    }

    internal async Task<string> ReadTaxiControllerIdentityAsync(CancellationToken token, bool airborne = false, bool arrivalGround = false)
    {
        var serializer = CreateSerializer();
        var expected = serializer.Serialize(new { airports = _airports });
        using var cockpit = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var result = await EvaluateTabletAsync(cockpit, serializer, 1,
            BuildTabletExpression(expected, airborne ? "airborne-identity" : arrivalGround ? "arrival-ground-identity" : "taxi-identity",
                AtcCockpitControls), token)
            .ConfigureAwait(false);
        if (result == "blocked")
            throw new InvalidOperationException(airborne ? "Airborne ATC identity requires the matching flight, AP1 and IFR clearance."
                : "ATC identity requires the matching flight, both engines running, IFR clearance and a stationary aircraft with the parking brake set.");
        return !string.IsNullOrWhiteSpace(result) ? result!
            : throw new InvalidOperationException("MSFS did not provide an ATC callsign.");
    }

    private static async Task<RadioSnapshot> ReadRadioAsync(DebuggerPage page, CancellationToken token, string? identity = null)
    {
        var serializer = CreateSerializer();
        using var socket = await ConnectToPageAsync(page, token).ConfigureAwait(false);
        var expression = identity == null ? ReadCommunications : BuildReadCommunications(serializer.Serialize(identity));
        var snapshot = await EvaluateTabletAsync(socket, serializer, 1, expression, token).ConfigureAwait(false);
        return serializer.Deserialize<RadioSnapshot>(snapshot ?? "{}");
    }

    private static string? FindRadioChoice(RadioSnapshot snapshot, string pattern) => snapshot.choices
        .FirstOrDefault(label => Regex.IsMatch(NormalizeAtcChoice(label), pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static async Task<bool> SendRadioChoiceAsync(DebuggerPage page, string label, CancellationToken token)
    {
        var serializer = CreateSerializer();
        using var socket = await ConnectToPageAsync(page, token).ConfigureAwait(false);
        return await EvaluateTabletAsync(socket, serializer, 1,
            $@"(() => {{ const label = {serializer.Serialize(label)}; {SelectCommunicationsChoice} }})()", token)
            .ConfigureAwait(false) == "sent";
    }
}
