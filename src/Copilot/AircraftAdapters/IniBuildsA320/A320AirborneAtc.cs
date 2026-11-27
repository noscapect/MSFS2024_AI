using System.Globalization;
using System.Text.RegularExpressions;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed partial class A320TabletLoading
{
    internal sealed record TakeoffAuthority(string Identity, string Runway, int InitialAltitude);

    internal static string? ReadTakeoffRunway(string message)
    {
        if (!Regex.IsMatch(message, @"\bcleared\s+(?:for\s+)?take\s?off\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(message, @"\b(?:cancel|hold short|line up and wait)\b", RegexOptions.IgnoreCase)) return null;
        var runway = Regex.Match(message, @"\brunway\s+([0-9]{1,2})\s*(left|right|center|centre|[LRC](?=\b))?\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!runway.Success || !int.TryParse(runway.Groups[1].Value, out var number) || number is < 1 or > 36) return null;
        return number.ToString("00", CultureInfo.InvariantCulture)
            + runway.Groups[2].Value.ToUpperInvariant().Substring(0, Math.Min(1, runway.Groups[2].Length));
    }

    internal static int? ReadClimbAltitude(string message)
    {
        var match = Regex.Match(message, @"\b(?:climb(?:\s+and\s+maintain|\s+to)?|maintain)\s+(?:(?:flight level|FL)\s*([0-9]{2,3})\b|([0-9,]+)\s*(?:ft\b|feet\b))",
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

    internal async Task MonitorClimbAtcAsync(TakeoffAuthority authority, Action<int> altitudeCleared,
        Action<string> instructionUnsupported, CancellationToken token)
    {
        var serializer = CreateSerializer();
        var page = await OpenCommunicationsAsync(serializer, token).ConfigureAwait(false);
        var own = AtcCallsignPattern(authority.Identity);
        var previous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var latestClearance = authority.InitialAltitude;
        string? lastAction = null;
        while (true)
        {
            var snapshot = await ReadRadioAsync(page, token).ConfigureAwait(false);
            var messages = snapshot.controllerLines.Where(line => own.IsMatch(line)).ToArray();
            var lastTakeoff = Array.FindLastIndex(messages, line => ReadTakeoffRunway(line) == authority.Runway);
            var acknowledge = FindRadioChoice(snapshot, @"^Acknowledge (?:Climb|Altitude|Altitude Change|Instruction|IFR Instruction|Handoff|Frequency Change)(?: Clearance)?$");
            foreach (var line in messages.Skip(lastTakeoff + 1).Where(line => previous.Add(line)))
            {
                if (ParseInitialIfrAltitude(line).HasValue) continue;
                if (Regex.IsMatch(line, @"\b(?:cancel takeoff|stop immediately|hold short|turn (?:left|right)|fly (?:runway )?heading|maintain heading|hold at|descend)\b", RegexOptions.IgnoreCase))
                {
                    instructionUnsupported(line);
                    return;
                }
                if (ReadClimbAltitude(line) is int cleared && cleared > latestClearance)
                {
                    latestClearance = cleared;
                    altitudeCleared(cleared);
                }
            }
            var option = acknowledge
                ?? FindRadioChoice(snapshot, @"^Contact\s+(?:.+?\s+)?(?:Departure|Center|Centre|Approach)(?:\s+on\s+\d+\.\d+)?$")
                ?? FindRadioChoice(snapshot, @"^Tune\s+(?:.+?\s+)?(?:Departure|Center|Centre|Approach)\s+on\s+\d+\.\d+$");
            if (option == null) lastAction = null;
            else if (option != lastAction && await SendRadioChoiceAsync(page, option, token).ConfigureAwait(false)) lastAction = option;
            await Task.Delay(850, token).ConfigureAwait(false);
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

    private async Task<string> ReadTaxiControllerIdentityAsync(CancellationToken token)
    {
        var serializer = CreateSerializer();
        var expected = serializer.Serialize(new { airports = _airports });
        using var cockpit = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var result = await EvaluateTabletAsync(cockpit, serializer, 1,
            BuildTabletExpression(expected, "taxi-identity", AtcCockpitControls), token).ConfigureAwait(false);
        if (result == "blocked")
            throw new InvalidOperationException("ATC identity requires the matching flight, both engines running, IFR clearance and a stationary aircraft with the parking brake set.");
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
