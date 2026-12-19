using System.Globalization;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Msfs2024Ai.Copilot.Diagnostics;
using Msfs2024Ai.Copilot.FullFlight;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed partial class A320TabletLoading
{
    private const string PushbackApproval = @"\b(?:push\s?back\s+(?:(?:is\s+)?(?:approved|cleared)|request\s+accepted)|cleared (?:for|to) push\s?back)\b";

    internal static string NormalizeAtcChoice(string label)
    {
        var choice = Regex.Replace(label.Trim(), @"^[0-9]\s*-\s*", "").Trim();
        return choice.StartsWith("[", StringComparison.Ordinal) && choice.EndsWith("]", StringComparison.Ordinal)
            ? choice.Substring(1, choice.Length - 2).Trim()
            : choice;
    }

    internal static Regex AtcCallsignPattern(string identity) =>
        new(@"(?<![A-Z0-9])(?:" + string.Join("|", identity.Split('|')
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => Regex.Escape(value.Trim()).Replace(@"\ ", @"\s*"))) + @")(?![A-Z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static int AtcFrequencyHz(string? frequency) =>
        decimal.TryParse(frequency, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mhz)
        && mhz is >= 118m and <= 136.990m ? (int)(mhz * 1_000_000) : 0;

    internal static bool HasCurrentPushbackApproval(IEnumerable<string> choices, IEnumerable<string> ownMessages)
    {
        var options = choices.Select(NormalizeAtcChoice).ToArray();
        if (!options.Contains("Request Taxi IFR", StringComparer.OrdinalIgnoreCase)
            || options.Contains("Request Pushback Clearance", StringComparer.OrdinalIgnoreCase)
            || options.Contains("Acknowledge Pushback Clearance", StringComparer.OrdinalIgnoreCase))
            return false;
        var lastPushbackMessage = ownMessages.LastOrDefault(line => Regex.IsMatch(line, @"\bpush\s?back\b", RegexOptions.IgnoreCase));
        return lastPushbackMessage != null && Regex.IsMatch(lastPushbackMessage, PushbackApproval, RegexOptions.IgnoreCase);
    }

    public async Task<bool> VerifyAttachedTugClearanceAsync(CancellationToken sessionToken, bool atEndOfPushback)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        var expected = serializer.Serialize(new { airports = _airports,
            maximumFrozenTowSpeed = FullFlight.A320PushbackSession.MaximumFrozenGsxTowSpeed });
        string? identity;
        using (var cockpit = await ConnectAsync(serializer, token).ConfigureAwait(false))
            identity = await EvaluateTabletAsync(cockpit, serializer, 1,
                BuildTabletExpression(expected, atEndOfPushback ? "attached-tug-end-identity" : "attached-tug-identity",
                    AtcCockpitControls), token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(identity) || identity == "blocked") return false;
        var page = await OpenCommunicationsAsync(serializer, token).ConfigureAwait(false);
        using var communications = await ConnectToPageAsync(page, token).ConfigureAwait(false);
        var json = await EvaluateTabletAsync(communications, serializer, 1, ReadCommunications, token).ConfigureAwait(false);
        var snapshot = serializer.Deserialize<RadioSnapshot>(json ?? "{}");
        var own = AtcCallsignPattern(identity!);
        return HasCurrentPushbackApproval(snapshot.choices,
            snapshot.controllerLines.Concat(snapshot.lines).Where(line => own.IsMatch(line)));
    }

    internal static A320TaxiClearance? ParseSayIntentionsTaxiClearance(string message)
    {
        if (Regex.IsMatch(message, @"\b(?:cross|hold position|give way|behind)\b", RegexOptions.IgnoreCase)) return null;
        const string runwayPattern = @"runway\s+\d{1,2}(?:\s*(?:left|right|center|centre|[LRC])\b)?";
        var assignment = Regex.Match(message,
            @"\btaxi\s+(?:to(?: and hold short of)?\s+)(?:the\s+)?(?:holding point\s+(?:for\s+)?)?"
            + "(?<runway>" + runwayPattern + @")\s+via\s+(?:taxiways?\s+)?(?<route>[^.;!?]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!assignment.Success || ReadRunway(assignment.Groups["runway"].Value) is not { } runway) return null;
        var hold = Regex.Match(message, @"\bhold short of\s+(?<runway>" + runwayPattern
            + @")(?:\s+at\s+(?:taxiway\s+)?(?<taxiway>[^.;!?]+))?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (hold.Success && ReadRunway(hold.Groups["runway"].Value) != runway) return null;

        var routeText = assignment.Groups["route"].Value;
        routeText = Regex.Split(routeText, @"\bhold short\b", RegexOptions.IgnoreCase)[0].TrimEnd(' ', ',');
        var route = Regex.Split(routeText, @"\s*,\s*|\s+and\s+", RegexOptions.IgnoreCase)
            .SelectMany(part => Regex.IsMatch(part.Trim(), @"^(?:[A-Z]\d*\s+)+[A-Z]\d*$", RegexOptions.IgnoreCase)
                ? Regex.Split(part.Trim(), @"\s+") : new[] { part })
            .Select(DecodeSayIntentionsTaxiway).ToList();
        if (route.Count == 0 || route.Any(name => name == null)) return null;
        string? holdTaxiway = null;
        if (hold.Groups["taxiway"].Success)
        {
            holdTaxiway = DecodeSayIntentionsTaxiway(hold.Groups["taxiway"].Value);
            if (holdTaxiway == null) return null;
            var index = route.IndexOf(holdTaxiway);
            if (index >= 0) route.RemoveRange(index + 1, route.Count - index - 1);
            else route.Add(holdTaxiway);
        }
        return new A320TaxiClearance(runway, route.Select(name => name!).ToArray(), holdTaxiway);
    }

    private static readonly string[] TaxiPhonetics = ("ALFA BRAVO CHARLIE DELTA ECHO FOXTROT GOLF HOTEL INDIA JULIETT KILO LIMA "
        + "MIKE NOVEMBER OSCAR PAPA QUEBEC ROMEO SIERRA TANGO UNIFORM VICTOR WHISKEY XRAY YANKEE ZULU").Split(' ');
    private static readonly string[] TaxiDigits = "ZERO ONE TWO THREE FOUR FIVE SIX SEVEN EIGHT NINE".Split(' ');

    private static string? DecodeSayIntentionsTaxiway(string text)
    {
        var spoken = Regex.Replace(text.Trim().ToUpperInvariant(), @"\bX[\p{Pd}\s]+RAY\b", "XRAY");
        var words = Regex.Split(spoken, @"[\s\p{Pd}]+");
        var prefix = words[0] switch
        {
            "INNER" => "INN",
            "OUTER" => "OUT",
            "ALPHA" => "A",
            "JULIET" => "J",
            _ => Array.IndexOf(TaxiPhonetics, words[0]) is var index && index >= 0
                ? ((char)('A' + index)).ToString() : words[0]
        };
        if (!Regex.IsMatch(prefix, @"\A[A-Z][A-Z0-9]{0,5}\z")) return null;
        foreach (var word in words.Skip(1))
        {
            var digit = Array.IndexOf(TaxiDigits, word);
            if (digit >= 0) prefix += digit;
            else if (Regex.IsMatch(word, @"\A[0-9]{1,3}\z")) prefix += word;
            else return null;
        }
        return prefix.Length <= 6 && prefix is not ("HOLD" or "THEN" or "CONTACT" or "AND") ? prefix : null;
    }

    internal static A320ArrivalTaxiClearance? ParseArrivalTaxiClearance(string message)
    {
        if (Regex.IsMatch(message, @"\b(?:cross|hold short|hold position|give way|behind|unable|expect|negative|cancel(?:led|ed)?)\b",
            RegexOptions.IgnoreCase)) return null;
        var assignment = Regex.Match(message,
            @"\btaxi\s+to\s+(?:the\s+)?(?:gate|stand|parking)(?:\s+stand)?\s+([^.;!?]+?)\s+via\s+(?:taxiways?\s+)?([^.;!?]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!assignment.Success) return null;
        var rawStand = assignment.Groups[1].Value.Trim().ToUpperInvariant();
        var stand = Regex.IsMatch(rawStand, @"^[A-Z]?\d{1,4}[A-Z]?$")
            ? rawStand : DecodeSayIntentionsTaxiway(rawStand);
        if (stand == null || !Regex.IsMatch(stand, @"^[A-Z]?\d{1,4}[A-Z]?$")) return null;
        var routeText = assignment.Groups[2].Value.Trim().TrimEnd(',');
        var route = Regex.Split(routeText, @"\s*,\s*|\s+and\s+", RegexOptions.IgnoreCase)
            .SelectMany(part => Regex.IsMatch(part.Trim(), @"^(?:[A-Z]{1,3}\d*\s+)+[A-Z]{1,3}\d*$", RegexOptions.IgnoreCase)
                ? Regex.Split(part.Trim(), @"\s+") : new[] { part })
            .Select(DecodeSayIntentionsTaxiway).ToArray();
        return route.Length == 0 || route.Any(name => name == null) ? null
            : new A320ArrivalTaxiClearance(stand, route.Select(name => name!).ToArray());
    }

    public async Task<A320ArrivalTaxiClearance> RequestArrivalTaxiAsync(CancellationToken sessionToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        var pilot = await ReadTaxiControllerIdentityAsync(token, arrivalGround: true).ConfigureAwait(false);
        var own = AtcCallsignPattern(pilot);
        var page = await OpenCommunicationsAsync(serializer, token).ConfigureAwait(false);
        var requested = false;
        while (true)
        {
            using (var socket = await ConnectToPageAsync(page, token).ConfigureAwait(false))
            {
                var json = await EvaluateTabletAsync(socket, serializer, 1, ReadCommunications, token).ConfigureAwait(false);
                var snapshot = serializer.Deserialize<RadioSnapshot>(json ?? "{}");
                var clearance = snapshot.controllerLines.Where(line => own.IsMatch(line)).Reverse()
                    .Select(ParseArrivalTaxiClearance).FirstOrDefault(candidate => candidate != null);
                var choices = snapshot.choices.Select(label => (Label: label, Text: NormalizeAtcChoice(label))).ToArray();
                var acknowledge = choices.FirstOrDefault(choice => choice.Text.Equals("Acknowledge Taxi Clearance", StringComparison.OrdinalIgnoreCase));
                if (requested && clearance != null && acknowledge.Label == null) return clearance;
                var action = acknowledge.Label ?? (!requested ? choices.FirstOrDefault(choice =>
                    Regex.IsMatch(choice.Text, @"^(?:Request Taxi to (?:Gate|Parking)|Contact .*Ground)", RegexOptions.IgnoreCase)).Label : null);
                if (action != null && await ReadTaxiControllerIdentityAsync(token, arrivalGround: true).ConfigureAwait(false) == pilot)
                {
                    var sent = await EvaluateTabletAsync(socket, serializer, 2,
                        $@"(() => {{ const label = {serializer.Serialize(action)}; {SelectCommunicationsChoice} }})()", token)
                        .ConfigureAwait(false) == "sent";
                    requested |= sent && !Regex.IsMatch(NormalizeAtcChoice(action), @"^Contact\b", RegexOptions.IgnoreCase);
                    if (sent && acknowledge.Label != null && clearance != null) return clearance;
                }
            }
            await Task.Delay(750, token).ConfigureAwait(false);
        }
    }

    internal static A320TaxiClearance? ParseDepartureTaxiClearance(string message)
    {
        var match = Regex.Match(message,
            @"\btaxi to and hold short of runway\s+([0-9]{1,2})\s*(left|right|center|centre|[LRC])?\s+(?:via|using) taxiways?\s+([^.!?]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var number) || number is < 1 or > 36)
            return null;
        var runway = ReadRunway(match.Value);
        if (runway == null) return null;
        var route = match.Groups[3].Value.Trim();
        var crossings = Regex.Matches(message, @"\bcross\b", RegexOptions.IgnoreCase);
        if (crossings.Count != 0)
        {
            // MSFS can append a crossing of the departure runway to the
            // hold-short instruction. Only consume the route BEFORE it.
            var crossing = Regex.Match(route,
                @"\s+cross\s+runway\s+\d{1,2}\s*(?:left|right|center|centre|[LRC])?\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (crossings.Count != 1 || !crossing.Success || ReadRunway(crossing.Value) != runway) return null;
            route = route.Substring(0, crossing.Index).TrimEnd(' ', ',');
        }
        var waypoints = Regex.Split(route, @"[\s,]+")
            .Select(name => name.ToUpperInvariant()).ToArray();
        if (waypoints.Length == 0 || waypoints.Any(name => !Regex.IsMatch(name, @"\A[A-Z][A-Z0-9]{0,5}\z")
            || name is "AND" or "THEN" or "HOLD" or "CONTACT")) return null;
        return new A320TaxiClearance(runway, waypoints);
    }

    public async Task<A320TaxiClearance> RequestDepartureTaxiAsync(CancellationToken sessionToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(75));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        var expected = serializer.Serialize(new { airports = _airports });
        var pilot = await ReadTaxiControllerIdentityAsync(token).ConfigureAwait(false);
        var own = AtcCallsignPattern(pilot);
        var page = await OpenCommunicationsAsync(serializer, token).ConfigureAwait(false);
        var requested = false;
        var acknowledged = false;
        while (true)
        {
            RadioSnapshot snapshot;
            using (var socket = await ConnectToPageAsync(page, token).ConfigureAwait(false))
            {
                var json = await EvaluateTabletAsync(socket, serializer, 1, ReadCommunications, token).ConfigureAwait(false);
                snapshot = serializer.Deserialize<RadioSnapshot>(json ?? "{}");
            }
            var message = snapshot.controllerLines.LastOrDefault(line => own.IsMatch(line)
                && Regex.IsMatch(line, @"\btaxi to and hold short of runway\b", RegexOptions.IgnoreCase));
            var choices = snapshot.choices.Select(label => (Label: label, Text: NormalizeAtcChoice(label))).ToArray();
            var readback = choices.FirstOrDefault(choice => choice.Text.Equals("Acknowledge Taxi Clearance", StringComparison.OrdinalIgnoreCase));
            var request = choices.FirstOrDefault(choice => choice.Text.Equals("Request Taxi IFR", StringComparison.OrdinalIgnoreCase));
            if (message != null && request.Label == null && (acknowledged || readback.Label == null))
            {
                await SetInitialAltitudeAsync(snapshot.controllerLines, own, expected, token).ConfigureAwait(false);
                return ParseDepartureTaxiClearance(message)
                    ?? throw new InvalidOperationException("MSFS ATC gave a taxi clearance without a supported, named hold-short route.");
            }

            var action = readback.Label ?? (!requested ? request.Label : null);
            if (action != null && await ReadTaxiControllerIdentityAsync(token).ConfigureAwait(false) == pilot)
            {
                using var socket = await ConnectToPageAsync(page, token).ConfigureAwait(false);
                var sent = await EvaluateTabletAsync(socket, serializer, 1,
                    $@"(() => {{ const label = {serializer.Serialize(action)}; {SelectCommunicationsChoice} }})()", token)
                    .ConfigureAwait(false) == "sent";
                if (readback.Label != null) acknowledged |= sent;
                else requested |= sent;
            }
            await Task.Delay(750, token).ConfigureAwait(false);
        }
    }

    internal static int? ParseInitialIfrAltitude(string message)
    {
        if (!Regex.IsMatch(message, @"\b(?:is )?cleared to\b", RegexOptions.IgnoreCase)) return null;
        var match = Regex.Match(message,
            @"\bclimb(?:\s+via\s+SID|\s+and)?\s+maintain\s+([0-9,]+)\s*(?:ft\b|feet\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups[1].Value.Replace(",", ""), out var altitude)
            && altitude is >= 1000 and <= 25000 && altitude % 100 == 0 ? altitude : null;
    }

    private async Task SetInitialAltitudeAsync(IEnumerable<string> messages, Regex own, string expected, CancellationToken token)
    {
        var altitude = messages.Reverse().Where(line => own.IsMatch(line))
            .Select(ParseInitialIfrAltitude).FirstOrDefault(value => value.HasValue);
        if (!altitude.HasValue)
            throw new InvalidOperationException("MSFS ATC's initial IFR altitude is unavailable.");
        await SetClearedAltitudeAsync(altitude.Value, token).ConfigureAwait(false);
        AppLog.Write($"Full Flight verified FCU initial altitude {altitude.Value} ft from MSFS IFR clearance.");
    }

    internal async Task SetClearedAltitudeAsync(int altitude, CancellationToken token, Func<bool>? stillCleared = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        token = timeout.Token;
        var serializer = CreateSerializer();
        var expected = serializer.Serialize(new { airports = _airports });
        using var cockpit = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var action = (stillCleared != null ? "climb-fcu-altitude-" : "fcu-altitude-") + altitude.ToString(CultureInfo.InvariantCulture);
        var expression = BuildTabletExpression(expected, action, AtcCockpitControls);
        var consecutiveReadbacks = 0;
        for (var attempt = 1; attempt <= 95; attempt++)
        {
            if (stillCleared?.Invoke() == false) return;
            var result = await EvaluateTabletAsync(cockpit, serializer, attempt, expression, token).ConfigureAwait(false);
            if (result == "ready")
            {
                if (++consecutiveReadbacks >= 2) return;
            }
            else if (result is "dialing" or "scaling") consecutiveReadbacks = 0;
            else break;
            await Task.Delay(result == "scaling" ? 800 : 180, token).ConfigureAwait(false);
        }
        throw new InvalidOperationException($"Could not verify the FCU at the cleared altitude of {altitude} ft.");
    }

    public async Task RequestBuiltInAtcAsync(bool pushback, CancellationToken sessionToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(75));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        var expected = serializer.Serialize(new { airports = _airports });
        async Task<string?> CockpitAsync(string action)
        {
            using var cockpit = await ConnectAsync(serializer, token).ConfigureAwait(false);
            return await EvaluateTabletAsync(cockpit, serializer, 1,
                BuildTabletExpression(expected, action, AtcCockpitControls), token).ConfigureAwait(false);
        }
        var pilot = await CockpitAsync("identity").ConfigureAwait(false);
        if (pilot == null || string.IsNullOrWhiteSpace(pilot) || pilot == "blocked")
            throw new InvalidOperationException("The simulator ATC callsign is unavailable.");

        var page = await OpenCommunicationsAsync(serializer, token).ConfigureAwait(false);

        if (!pushback)
        {
            await RequestClearanceAsync("Request IFR Clearance", null,
                @"^Tune\s+.+?\s+(?:Clearance(?: Delivery)?|Delivery)\s+on\s+(\d+\.\d+)$",
                "Acknowledge IFR Clearance").ConfigureAwait(false);
            return;
        }

        await RequestClearanceAsync("Request Pushback Clearance", PushbackApproval,
            @"^Tune\s+.+?\s+Ground\s+on\s+(\d+\.\d+)$", "Acknowledge Pushback Clearance").ConfigureAwait(false);

        async Task RequestClearanceAsync(string request, string? approval, string? tune, string acknowledge)
        {
            var sent = false;
            var acknowledged = false;
            var stationFrequency = 0;
            DateTime? tuneDeadline = null;
            var tuneAttempts = 0;
            HashSet<string>? previousMessages = null;
            var own = AtcCallsignPattern(pilot);
            while (true)
            {
                string? json;
                // Coherent may serialize inspectors across different simulator views.
                using (var communications = await ConnectToPageAsync(page, token).ConfigureAwait(false))
                    json = await EvaluateTabletAsync(communications, serializer, 1, ReadCommunications, token)
                        .ConfigureAwait(false);
                var snapshot = serializer.Deserialize<RadioSnapshot>(json ?? "{}");
                var messages = snapshot.controllerLines.Concat(snapshot.lines).Distinct().Where(line => own.IsMatch(line)).ToArray();
                var cleared = approval == null
                    ? await CockpitAsync("ifr").ConfigureAwait(false) == "cleared"
                    : sent && previousMessages != null && messages.Any(line =>
                        !previousMessages.Contains(line) && Regex.IsMatch(line, approval, RegexOptions.IgnoreCase));
                var options = snapshot.choices.Select(label => (Label: label, Text: NormalizeAtcChoice(label))).ToArray();
                var reply = options.FirstOrDefault(option =>
                    string.Equals(option.Text, acknowledge, StringComparison.OrdinalIgnoreCase));
                if (!acknowledged && reply.Label != null)
                {
                    if (approval != null && !sent)
                    {
                        // A readback offered by the simulator is already addressed to the player.
                        // Keep its clearance message eligible while we verify that exchange.
                        sent = true;
                        previousMessages = new HashSet<string>();
                    }
                    acknowledged = await SelectAsync(reply.Label).ConfigureAwait(false);
                }
                else if (cleared)
                {
                    if (pushback) await SetInitialAltitudeAsync(snapshot.controllerLines, own, expected, token).ConfigureAwait(false);
                    return;
                }
                else if (pushback && !sent && HasCurrentPushbackApproval(snapshot.choices, messages)
                    && await CockpitAsync("ifr").ConfigureAwait(false) == "cleared")
                {
                    AppLog.Write("Full Flight verified the existing pushback approval in the current ATC taxi menu.");
                    await SetInitialAltitudeAsync(snapshot.controllerLines, own, expected, token).ConfigureAwait(false);
                    return;
                }
                else if (!sent)
                {
                    var exact = options.FirstOrDefault(option =>
                        string.Equals(option.Text, request, StringComparison.OrdinalIgnoreCase));
                    if (exact.Label != null)
                    {
                        sent = await SelectAsync(exact.Label).ConfigureAwait(false);
                        if (sent) previousMessages = new HashSet<string>(messages);
                    }
                    else if (tuneDeadline.HasValue && DateTime.UtcNow >= tuneDeadline.Value)
                    {
                        var active = await CockpitAsync("frequency").ConfigureAwait(false);
                        var tuned = Math.Abs(AtcFrequencyHz(active) - stationFrequency) <= 1000;
                        var frequencyMhz = (stationFrequency / 1_000_000m).ToString("0.000", CultureInfo.InvariantCulture);
                        if (tuned)
                            throw new InvalidOperationException($"Built-in ATC did not offer '{request}' on {frequencyMhz} MHz.");
                        if (tuneAttempts >= 3)
                            throw new InvalidOperationException($"The simulator radio did not stay tuned to {frequencyMhz} MHz for {request}.");
                        tuneDeadline = null;
                    }
                    else if (!tuneDeadline.HasValue && tune != null)
                    {
                        var stations = options.Select(option =>
                                (option.Label, Frequency: AtcFrequencyHz(Regex.Match(option.Text, tune, RegexOptions.IgnoreCase).Groups[1].Value)))
                            .Where(option => option.Frequency > 0).ToArray();
                        // Clearance delivery can hand the flight to one of several local ground frequencies.
                        var handoff = pushback ? messages.Select(line => AtcFrequencyHz(Regex.Match(line,
                                @"contact ground on (\d+\.\d+)", RegexOptions.IgnoreCase).Groups[1].Value))
                            .LastOrDefault(frequency => frequency > 0) : 0;
                        var station = handoff > 0 ? stations.FirstOrDefault(option => option.Frequency == handoff)
                            : stations.Length == 1 ? stations[0] : default;
                        var tuned = station.Label != null
                            ? await SelectAsync(station.Label).ConfigureAwait(false)
                            : handoff > 0 && await CockpitAsync("ground-" + handoff.ToString(CultureInfo.InvariantCulture))
                                .ConfigureAwait(false) == "sent";
                        if (tuned)
                        {
                            stationFrequency = station.Label != null ? station.Frequency : handoff;
                            if (station.Label == null)
                                AppLog.Write($"Full Flight tuned the assigned ground frequency {stationFrequency} Hz.");
                            tuneAttempts++;
                            tuneDeadline = DateTime.UtcNow.AddSeconds(10);
                        }
                    }
                }
                await Task.Delay(550, token).ConfigureAwait(false);
            }
        }

        async Task<bool> SelectAsync(string label)
        {
            if (await CockpitAsync("parked").ConfigureAwait(false) != "ready")
                throw new InvalidOperationException("The aircraft left the parked ATC conditions.");
            using var communications = await ConnectToPageAsync(page, token).ConfigureAwait(false);
            var sent = await EvaluateTabletAsync(communications, serializer, 1,
                $"(() => {{ const label = {serializer.Serialize(label)}; {SelectCommunicationsChoice} }})()",
                token).ConfigureAwait(false) == "sent";
            if (sent)
                AppLog.Write($"Full Flight selected built-in ATC option: {label}");
            return sent;
        }
    }

    private static async Task<DebuggerPage> OpenCommunicationsAsync(JavaScriptSerializer serializer, CancellationToken token)
    {
        async Task<DebuggerPage?> FindAsync(string name)
        {
            var pages = await ReadPagesAsync(serializer, token).ConfigureAwait(false);
            return pages.SingleOrDefault(page => page.id >= 0 && page.title == name
                && string.Equals(page.url, "coui://html_UI/Global/Panel.html", StringComparison.OrdinalIgnoreCase));
        }
        var toolbar = await FindAsync("Toolbar").ConfigureAwait(false)
            ?? throw new InvalidOperationException("The MSFS toolbar view is unavailable.");

        using (var socket = await ConnectToPageAsync(toolbar, token).ConfigureAwait(false))
            if (await EvaluateTabletAsync(socket, serializer, 1, OpenComms, token).ConfigureAwait(false) != "opened")
                throw new InvalidOperationException("The MSFS Communications panel is unavailable.");
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var communications = await FindAsync("Communication").ConfigureAwait(false);
            if (communications != null) return communications;
            await Task.Delay(250, token).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The MSFS Communications panel did not open.");
    }

    private const string OpenComms = """
        (() => {
            const icon = document.getElementById("ICON_TOOLBAR_ATC");
            const button = icon && icon.closest("ui-resource-element").manipulator;
            const data = button && button.m_toolBarButtonData;
            if (!data || data.panelData.id !== "PANEL_ATC" || data.buttonData.buttonDisabled) return "blocked";
            if (data.panelData.state === "Invisible") button.toggleVisible();
            return "opened";
        })()
        """;

    private static readonly string ReadCommunications = BuildReadCommunications("null");

    private static string BuildReadCommunications(string identityJson) =>
        RadioReadExpression.Replace("__RADIO_IDENTITY__", identityJson);

    private const string RadioReadExpression = """
        (() => {
        const identity = __RADIO_IDENTITY__;
        const element = document.querySelector('[name="Communications_ATC"]');
        const atc = element && element.manipulator;
        const history = atc && atc.m_mapChatMessage;
        const messages = history && typeof history.values === "function"
            ? Array.from(history.entries()).map(pair => ({sequence: String(pair[0]), translated: pair[1].translated,
                messageContent: pair[1].messageContent, outgoing: pair[1].outgoing})).filter(item => !item.translated
                && typeof item.messageContent === "string" && item.messageContent.length < 400) : [];
        const choices = atc && Array.isArray(atc.m_arrCurrentOptions)
            ? atc.m_arrCurrentOptions.filter(option => option.enabled && typeof option.content === "string")
                .map(option => option.content.trim()) : [];
        if (identity) {
            const aliases = identity.toUpperCase().split("|").filter(Boolean);
            return JSON.stringify({ choices, history: messages
                .filter(item => aliases.some(alias => item.messageContent.toUpperCase().includes(alias)))
                .slice(-30).map(item => ({sequence: item.sequence, text: item.messageContent, outgoing: item.outgoing === true})) });
        }
        return JSON.stringify({
            choices,
            lines: Array.from(document.querySelectorAll("ui-resource-element[name^=Chat_ListItem]"))
                .map(item => item.innerText.replace(/\s+/g, " ").trim())
                .filter(line => line && line.length < 400).slice(-35),
            controllerLines: messages.filter(item => !item.outgoing).slice(-45).map(item => item.messageContent)
        }); })()
        """;

    private const string SelectCommunicationsChoice = """
        const element = document.querySelector('[name="Communications_ATC"]');
        const atc = element && element.manipulator;
        const tooltip = element && element.querySelector('[name="Tooltip_Buttons_QuickReplies"]');
        const replies = tooltip && tooltip.manipulator;
        if (!atc || !atc.m_bTabOpened || !atc.m_bQuickRepliesOpened || !replies
            || !Array.isArray(atc.m_arrCurrentOptions) || !Array.isArray(replies.buttons)) return "waiting";
        const options = atc.m_arrCurrentOptions.filter(option => option.enabled && option.content.trim() === label);
        const buttons = replies.buttons.filter(button => button.visualFlags && !button.visualFlags.disabled
            && button.title.trim() === label && typeof button.callback === "function");
        if (options.length !== 1 || buttons.length !== 1) return "waiting";
        buttons[0].callback();
        return "sent";
        """;

    private const string AtcCockpitControls = """
        if (action === "identity" || action.startsWith("attached-tug-") || action === "taxi-identity"
            || action === "arrival-ground-identity" || action === "airborne-identity") {
            if (action.startsWith("attached-tug-") && !sim("ATC CLEARED IFR", "bool")) return "blocked";
            const number = String(sim("ATC FLIGHT NUMBER", "string") || "").trim();
            const airline = String(sim("ATC AIRLINE", "string") || "").trim();
            const tail = String(sim("ATC ID", "string") || "").trim();
            return [number && airline && airline + " " + number, number, tail].filter(Boolean).join("|");
        }
        if (action === "ifr") return sim("ATC CLEARED IFR", "bool") ? "cleared" : "waiting";
        if (action.startsWith("fcu-altitude-") || action.startsWith("climb-fcu-altitude-")) {
            const target = Number(action.slice(action.lastIndexOf("-") + 1));
            const current = sim("AUTOPILOT ALTITUDE LOCK VAR:1", "feet");
            if (!Number.isFinite(current) || !ifrCleared || target < 1000 || target > 43000)
                return "blocked";
            if (Math.abs(current - target) < 10) return "ready";
            const scale = sim("L:INI_ALTITUDE_STATE", "number");
            const thousands = Math.abs(current - target) >= 1000 && target % 1000 === 0;
            if ((scale === 1) !== thousands) {
                // Wait for scale readback before turning the dial. Allow the previous pulse to settle.
                if (!sim("L:INI_FCU_ALTITUDE_MODE_COMMAND", "number"))
                    SimVar.SetSimVarValue("L:INI_FCU_ALTITUDE_MODE_COMMAND", "number", 1);
                return "scaling";
            } else {
                const knob = current < target ? "L:INI_ALTITUDE_DIAL_UP_COMMAND" : "L:INI_ALTITUDE_DIAL_DN_COMMAND";
                if (!sim(knob, "number")) SimVar.SetSimVarValue(knob, "number", 1);
            }
            return "dialing";
        }
        if (action === "parked") return "ready";
        if (action === "frequency" || /^ground-[0-9]{9}$/.test(action)) {
            const radio = [1, 2, 3].find(index => sim("COM TRANSMIT:" + index, "bool"));
            if (!radio) return "unavailable";
            if (action === "frequency") return String(sim("COM ACTIVE FREQUENCY:" + radio, "MHz"));
            const hz = Number(action.slice(7));
            if (!sim("ATC CLEARED IFR", "bool") || hz < 118000000 || hz > 136990000) return "blocked";
            const event = radio === 1 ? "COM_RADIO_SET_HZ" : "COM" + radio + "_RADIO_SET_HZ";
            SimVar.SetSimVarValue("K:" + event, "Hz", hz);
            return "sent";
        }
        return "blocked";
        """;

    private sealed class RadioSnapshot
    {
        public string[] choices { get; set; } = Array.Empty<string>();
        public string[] lines { get; set; } = Array.Empty<string>();
        public string[] controllerLines { get; set; } = Array.Empty<string>();
        public RadioMessage[] history { get; set; } = Array.Empty<RadioMessage>();
    }

    internal sealed class RadioMessage
    {
        public string text { get; set; } = "";
        public bool outgoing { get; set; }
        public string sequence { get; set; } = "";
        internal string EventKey => $"{sequence}|{outgoing}|{text}";
    }
}
