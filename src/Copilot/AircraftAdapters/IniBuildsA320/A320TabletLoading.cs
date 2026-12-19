using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed partial class A320TabletLoading
{
    private const int MessageLimit = 32768;
    private const double PayloadToleranceKg = 20;
    private const double FuelToleranceKg = 30;
    private static readonly Uri Debugger = new("http://127.0.0.1:19999/pagelist.json");
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false
    }) { MaxResponseContentBufferSize = MessageLimit };

    private readonly double _payloadKg;
    private readonly double _fuelKg;
    private readonly int _passengers;
    private readonly double[] _airports;
    private readonly bool _verifiedSayIntentionsIfr;

    private A320TabletLoading(double payloadKg, double fuelKg, int passengers, double[] airports, bool verifiedSayIntentionsIfr)
    {
        _payloadKg = payloadKg;
        _fuelKg = fuelKg;
        _passengers = passengers;
        _airports = airports;
        _verifiedSayIntentionsIfr = verifiedSayIntentionsIfr;
    }

    public static A320TabletLoading? FromPlan(ImportedFlightPlan plan, bool verifiedSayIntentionsIfr = false)
    {
        var payload = A320NativeSimBrief.PlannedKilograms(plan.PayloadWeight, plan.Units);
        var fuel = A320NativeSimBrief.PlannedKilograms(plan.BlockFuel, plan.Units);
        if (!(payload is >= 0 and <= 40000) || !(fuel is > 0 and <= 19050)
            || !(plan.PassengerCount is >= 0 and <= 186)
            || !A320NativeSimBrief.IsIcao(plan.OriginIcao) || !A320NativeSimBrief.IsIcao(plan.DestinationIcao))
            return null;

        return new A320TabletLoading(payload.Value, fuel.Value, plan.PassengerCount.Value,
            new[] { EncodePair(plan.OriginIcao, 0), EncodePair(plan.OriginIcao, 2),
                EncodePair(plan.DestinationIcao, 0), EncodePair(plan.DestinationIcao, 2) }, verifiedSayIntentionsIfr);
    }

    private static double EncodePair(string airport, int index) => airport[index] * 100 + airport[index + 1];

    public bool IsLoaded(AircraftState state) => IsLoaded(state, taxiFuelKg: 0);

    public bool IsLoaded(AircraftState state, double taxiFuelKg) => state.IsA320NeoV2
        && Math.Abs(state.A320PayloadKg - _payloadKg) <= PayloadToleranceKg
        && state.FuelOnBoardKg >= _fuelKg - Math.Max(FuelToleranceKg, taxiFuelKg)
        && state.FuelOnBoardKg <= _fuelKg + FuelToleranceKg;

    public string DescribeWeights(AircraftState state) =>
        $"Payload {state.A320PayloadKg:N0}/{_payloadKg:N0} kg · fuel {state.FuelOnBoardKg:N0}/{_fuelKg:N0} kg.";

    public async Task VerifyOrRefreshOfpAsync(ImportedFlightPlan plan, CancellationToken sessionToken)
    {
        if (plan.GeneratedUtc is not { } generated || string.IsNullOrWhiteSpace(plan.FlightNumber))
            throw new InvalidOperationException("The SimBrief plan is missing its release time or callsign.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var requestId = 0;
        var expected = serializer.Serialize(new
        {
            airports = _airports,
            number = plan.FlightNumber.Trim().ToUpperInvariant(),
            route = plan.OriginIcao + "-" + plan.DestinationIcao,
            release = generated.ToUniversalTime().ToString("HHmm ddMMMyy", System.Globalization.CultureInfo.InvariantCulture)
                .ToUpperInvariant()
        });
        Task<string?> EvaluateAsync(string action) => EvaluateTabletAsync(socket, serializer, ++requestId,
            BuildTabletExpression(expected, action, OfpControls), token);

        if (await EvaluateAsync("ofp-verify").ConfigureAwait(false) == "verified") return;
        await WaitForComputerAsync(EvaluateAsync, "ofp-open", "ready",
            "The aircraft tablet could not open its SimBrief OFP page.", token).ConfigureAwait(false);
        if (await EvaluateAsync("ofp-request").ConfigureAwait(false) != "requested")
            throw new InvalidOperationException("The aircraft tablet could not request the current SimBrief release.");
        await WaitForComputerAsync(EvaluateAsync, "ofp-verify", "verified",
            "The tablet did not show the same SimBrief release, route and callsign as Copilot.", token).ConfigureAwait(false);
    }

    public async Task ApplyAsync(CancellationToken sessionToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var requestId = 0;
        var expected = serializer.Serialize(new {
            airports = _airports, passengers = _passengers, payload = _payloadKg, fuel = _fuelKg,
            payloadTolerance = PayloadToleranceKg, fuelTolerance = FuelToleranceKg
        });

        Task<string?> EvaluateAsync(string action) => EvaluateTabletAsync(socket, serializer, ++requestId,
            BuildTabletExpression(expected, action, LoadControls), token);

        var opened = await EvaluateAsync("open").ConfigureAwait(false);
        if (opened != "ready")
            throw new InvalidOperationException("The aircraft tablet could not open the Payload page.");

        await WaitForAsync("import", "imported", TimeSpan.FromSeconds(5),
            "The aircraft tablet did not accept the SimBrief payload request.").ConfigureAwait(false);
        var load = await WaitForAsync("apply", "applied", TimeSpan.FromSeconds(23),
            "The tablet's imported passenger count, payload or fuel did not match the SimBrief plan.",
            alternateResult: "already-loaded").ConfigureAwait(false);
        if (load == "applied")
            await WaitForAsync("instant", "started", TimeSpan.FromSeconds(4),
                "The aircraft tablet did not accept Instant loading.").ConfigureAwait(false);

        async Task<string> WaitForAsync(string action, string result, TimeSpan duration, string error,
            string? alternateResult = null)
        {
            var until = DateTime.UtcNow + duration;
            do
            {
                var response = await EvaluateAsync(action).ConfigureAwait(false);
                if (response == result || alternateResult != null && response == alternateResult) return response!;
                if (response != "waiting") throw new InvalidOperationException(error);
                await Task.Delay(350, token).ConfigureAwait(false);
            } while (DateTime.UtcNow < until);
            throw new InvalidOperationException(error);
        }
    }

    public async Task<(double ZeroFuelKg, double TakeoffKg)> ReadDepartureWeightsAsync(
        ImportedFlightPlan plan, CancellationToken sessionToken)
    {
        var plannedFuel = A320NativeSimBrief.PlannedKilograms(
            plan.TakeoffFuel ?? (plan.TakeoffWeight - plan.ZeroFuelWeight), plan.Units);
        if (!(plannedFuel is > 0) || plannedFuel > _fuelKg)
            throw new InvalidOperationException("SimBrief takeoff fuel is missing or exceeds block fuel.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var expected = serializer.Serialize(new { airports = _airports, payload = _payloadKg,
            minFuel = plannedFuel - FuelToleranceKg, maxFuel = _fuelKg + FuelToleranceKg, takeoffFuel = plannedFuel });
        var result = await EvaluateTabletAsync(socket, serializer, 1, BuildTabletExpression(expected, "weights", """
            const gross = sim("TOTAL WEIGHT", "kilograms");
            const fuel = sim("FUEL TOTAL QUANTITY WEIGHT", "kilograms");
            const payload = sim("L:INI_PAYLOAD_WEIGHT_TOTAL", "number");
            const zfw = gross - fuel;
            const tow = zfw + Math.min(expected.takeoffFuel, fuel);
            return Math.abs(payload - expected.payload) <= 20 && fuel >= expected.minFuel && fuel <= expected.maxFuel
                && zfw >= 40000 && zfw <= 68000 && tow > zfw && tow <= 80000
                ? JSON.stringify([zfw, tow]) : "blocked";
            """), token).ConfigureAwait(false);
        if (result == null || result == "blocked")
            throw new InvalidOperationException("The live takeoff weight could not be verified against the loaded SimBrief payload and fuel.");
        var weights = serializer.Deserialize<double[]>(result);
        return (weights[0], weights[1]);
    }

    internal sealed record TakeoffPerformance(int V1, int Vr, int V2, int FlexTemperature)
    {
        public bool UsesFlex => FlexTemperature > 0;
        public string Thrust => UsesFlex ? $"FLX/MCT ({FlexTemperature}°C)" : "TOGA";
        public string Summary => $"{V1}/{Vr}/{V2} kt, {Thrust}";
    }

    public async Task<TakeoffPerformance> StageTakeoffAsync(ImportedFlightPlan plan, double weight,
        CancellationToken sessionToken, int? availableMeters = null, bool enginesRunning = false)
    {
        var runway = plan.OriginRunway.Trim().ToUpperInvariant();
        if (!Regex.IsMatch(runway, @"\A(?:0[1-9]|[12][0-9]|3[0-6])[LCR]?\z") || !(weight is >= 40000 and <= 80000))
            throw new InvalidOperationException("Takeoff calculation needs a valid departure runway and takeoff weight in the SimBrief plan.");

        var flaps = plan.TakeoffFlaps.Trim().ToUpperInvariant() switch
        {
            "" => null,
            "1" or "1+F" or "CONF 1+F" => "CONF 1+F",
            "2" or "CONF 2" => "CONF 2",
            "3" or "CONF 3" => "CONF 3",
            _ => throw new InvalidOperationException("The SimBrief takeoff flap setting is unsupported.")
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(22));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var requestId = 0;
        var expected = serializer.Serialize(new { airports = _airports, runway, weight,
            flaps = availableMeters.HasValue ? "CONF 1+F" : flaps, availableMeters });

        Task<string?> EvaluateAsync(string action) => EvaluateTabletAsync(socket, serializer, ++requestId,
            BuildTabletExpression(expected, enginesRunning ? "holding-takeoff-" + action : action, TakeoffControls), token);

        if (await EvaluateAsync("open").ConfigureAwait(false) != "ready")
            throw new InvalidOperationException("The aircraft tablet could not open the Take Off page.");
        await WaitForTakeoffAction("runway", "ready", "The planned runway is unavailable on the tablet.").ConfigureAwait(false);
        await WaitForTakeoffAction("configure", "ready", "The tablet could not set the takeoff inputs.").ConfigureAwait(false);
        if (await EvaluateAsync("calculate").ConfigureAwait(false) != "calculated")
            throw new InvalidOperationException("The tablet did not calculate takeoff performance.");
        await WaitForTakeoffAction("send", "sent", "The tablet did not produce valid takeoff data to send.").ConfigureAwait(false);
        var staged = await WaitForTakeoffAction("ack", "staged:", "The MCDU did not acknowledge the staged takeoff speeds and thrust.",
            acceptPrefix: true).ConfigureAwait(false);
        var match = Regex.Match(staged, @"\Astaged:(\d{3}),(\d{3}),(\d{3}),(\d{1,3})\z", RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidOperationException("The tablet returned invalid takeoff speeds or thrust.");
        return new TakeoffPerformance(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value),
            int.Parse(match.Groups[3].Value), int.Parse(match.Groups[4].Value));

        async Task<string> WaitForTakeoffAction(string action, string result, string error, bool acceptPrefix = false)
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var response = await EvaluateAsync(action).ConfigureAwait(false);
                if (acceptPrefix ? response?.StartsWith(result, StringComparison.Ordinal) == true : response == result)
                    return response!;
                if (response != "waiting") break;
                await Task.Delay(350, token).ConfigureAwait(false);
            }
            throw new InvalidOperationException(error);
        }
    }

    public async Task<TakeoffPerformance> ConfigureHoldingTakeoffAsync(ImportedFlightPlan plan, int? availableMeters,
        CancellationToken token)
    {
        var serializer = CreateSerializer();
        var expected = serializer.Serialize(new { airports = _airports });
        string? result;
        using (var socket = await ConnectAsync(serializer, token).ConfigureAwait(false))
            result = await EvaluateTabletAsync(socket, serializer, 1, BuildTabletExpression(expected, "holding-takeoff-weight",
                """return JSON.stringify(sim("TOTAL WEIGHT", "kilograms"));"""), token).ConfigureAwait(false);
        if (result == "blocked")
            throw new InvalidOperationException("The tablet blocked holding-point takeoff preparation. Verify the loaded route, parking brake, engine state and IFR clearance.");
        if (result == null || !double.TryParse(result, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var weight) || !(weight is >= 40000 and <= 80000))
            throw new InvalidOperationException("The tablet could not read the current takeoff weight.");
        var staged = await StageTakeoffAsync(plan, weight, token, availableMeters, enginesRunning: true).ConfigureAwait(false);
        await ConfirmTakeoffAsync(plan.OriginRunway, staged, token, availableMeters, enginesRunning: true).ConfigureAwait(false);
        return staged;
    }

    private static JavaScriptSerializer CreateSerializer() => new() { MaxJsonLength = MessageLimit };

    private static async Task<ClientWebSocket> ConnectAsync(JavaScriptSerializer serializer, CancellationToken token)
    {
        var page = await FindTabletAsync(serializer, token).ConfigureAwait(false);
        return await ConnectToPageAsync(page, token).ConfigureAwait(false);
    }

    private static async Task<ClientWebSocket> ConnectToPageAsync(DebuggerPage page, CancellationToken token)
    {
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:19999/devtools/page/{page.id}"), token)
                .ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<DebuggerPage> FindTabletAsync(JavaScriptSerializer serializer, CancellationToken token)
    {
        try
        {
            var pages = (await ReadPagesAsync(serializer, token).ConfigureAwait(false))
                .Where(page => page.id >= 0 && page.title?.EndsWith(" - iniEfbA320Neo", StringComparison.Ordinal) == true
                    && string.Equals(page.url, "coui://html_UI/Pages/VCockpit/Core/VCockpit.html",
                        StringComparison.OrdinalIgnoreCase)).ToArray();
            if (pages.Length == 1) return pages[0];
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("The MSFS Coherent debugger is unavailable. The tablet bridge requires Developer Mode.", ex);
        }
        throw new InvalidOperationException("The MSFS Coherent debugger did not expose a unique A320neo tablet.");
    }

    private static async Task<DebuggerPage[]> ReadPagesAsync(JavaScriptSerializer serializer, CancellationToken token)
    {
        using var response = await Http.GetAsync(Debugger, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return serializer.Deserialize<DebuggerPage[]>(
            await response.Content.ReadAsStringAsync().ConfigureAwait(false));
    }

    private static async Task<string?> EvaluateTabletAsync(ClientWebSocket socket, JavaScriptSerializer serializer,
        int id, string expression, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = new { id, method = "Runtime.evaluate", @params = new { expression, returnByValue = true } };
        var data = Encoding.UTF8.GetBytes(serializer.Serialize(request));
        await socket.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Text, true, token).ConfigureAwait(false);

        var buffer = new byte[4096];
        using var message = new MemoryStream();
        while (true)
        {
            var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
            if (received.MessageType != WebSocketMessageType.Text || message.Length + received.Count > MessageLimit)
                throw new InvalidOperationException("The MSFS tablet bridge returned an invalid message.");
            message.Write(buffer, 0, received.Count);
            if (!received.EndOfMessage) continue;

            var reply = serializer.Deserialize<DebuggerReply>(Encoding.UTF8.GetString(message.ToArray()));
            if (reply.id == id)
            {
                if (reply.result == null || reply.result.wasThrown)
                    throw new InvalidOperationException("The MSFS tablet bridge did not accept the native control.");
                return reply.result.result?.value;
            }
            message.SetLength(0);
        }
    }

    private string BuildTabletExpression(string expected, string action, string controls) =>
        $$"""
        (() => {
            const expected = {{expected}};
            let action = "{{action}}";
            const sim = (name, unit) => SimVar.GetSimVarValue(name, unit);
            const ifrCleared = {{(_verifiedSayIntentionsIfr ? "true" : "false")}} || sim("ATC CLEARED IFR", "bool");
            const airports = ["INI_DEP_ICAO_EFB", "INI_DEP_ICAO2_EFB", "INI_ARR_ICAO_EFB", "INI_ARR_ICAO2_EFB"];
            const tablet = document.querySelector("ini-efb-a320neo");
            const onGround = sim("SIM ON GROUND", "bool");
            const climbAltitude = action.startsWith("climb-fcu-altitude-") || action === "airborne-identity"
                || action === "arrival-ils" || action.startsWith("arrival-radio-") || action.startsWith("arrival-perf-");
            if (!tablet) return "blocked";
            const airportsMatch = airports.every((name, i) => sim("L:" + name, "number") === expected.airports[i]);
            // Only the parked OFP download may replace another route. Verification
            // can poll while the EFB updates its four airport variables.
            if (!airportsMatch && action !== "ofp-open" && action !== "ofp-request" && action !== "ofp-verify")
                return "blocked";
            if (climbAltitude) {
                if (onGround || sim("L:INI_AP1_ON", "number") !== 1 || !ifrCleared) return "blocked";
            } else if (!onGround || !sim("BRAKE PARKING POSITION", "bool")) return "blocked";
            else if (action.startsWith("holding-takeoff-")) {
                if (!(Math.abs(sim("GROUND VELOCITY", "knots")) <= 0.5)
                    || !sim("GENERAL ENG COMBUSTION:1", "bool") || !sim("GENERAL ENG COMBUSTION:2", "bool")
                    || !ifrCleared) return "blocked";
                action = action.slice("holding-takeoff-".length);
            }
            else if (action === "taxi-identity" || action === "arrival-ground-identity") {
                if (!(Math.abs(sim("GROUND VELOCITY", "knots")) <= 0.5)
                    || !sim("GENERAL ENG COMBUSTION:1", "bool") || !sim("GENERAL ENG COMBUSTION:2", "bool")
                    || (action === "taxi-identity" && !sim("ATC CLEARED IFR", "bool"))) return "blocked";
            } else if (action.startsWith("fcu-altitude-")) {
                if (!(Math.abs(sim("GROUND VELOCITY", "knots")) <= 0.5)) return "blocked";
            } else if (!(Math.abs(sim("GROUND VELOCITY", "knots")) <= 0.5
                    || (action === "attached-tug-end-identity"
                        || action === "attached-tug-identity"
                            && Math.abs(sim("GROUND VELOCITY", "knots")) <= expected.maximumFrozenTowSpeed)
                        && sim("L:FSDT_GSX_DEPARTURE_STATE", "number") === 5
                        && sim("L:FSDT_GSX_BYPASS_PIN", "number") === 1
                        && sim("L:FSDT_VAR_Frozen", "number") === 1)
                || sim("GENERAL ENG COMBUSTION:1", "bool") || sim("GENERAL ENG COMBUSTION:2", "bool")
                || sim("GENERAL ENG STARTER:1", "bool") || sim("GENERAL ENG STARTER:2", "bool"))
                return "blocked";
            const visible = element => element && element.offsetWidth > 0 && element.offsetHeight > 0;
            const control = selector => tablet.querySelector(selector);
            const click = selector => {
                const element = control(selector);
                if (!visible(element) || element.disabled) return false;
                element.click();
                return true;
            };
            {{controls}}
        })()
        """;

    private const string LoadControls = """
            const importButton = "#simbriefDlButton";
            if (action === "open")
                return (visible(control(importButton)) || click(".sidebar-button[rel=payload]")) ? "ready" : "blocked";
            if (action === "import") return click(importButton) ? "imported" : "waiting";

            const kg = label => {
                const row = Array.from(tablet.querySelectorAll(".acdata")).find(node =>
                    visible(node) && node.firstElementChild && node.firstElementChild.textContent.trim() === label);
                const match = row && /^([\d.,]+)\s*(kg|lbs?)$/i.exec(row.lastElementChild.textContent.trim());
                if (!match) return NaN;
                const value = Number(match[1].replace(/,/g, ""));
                return match[2].toLowerCase() === "kg" ? value : value * 0.45359237;
            };
            const pax = control("#paxText");
            if (!pax || !String(pax.value).trim() || Number(pax.value) !== expected.passengers
                || !(Math.abs(kg("ZFW") - kg("Dry Weight") - expected.payload) <= 5)
                || !(Math.abs(kg("Fuel Wgt") - expected.fuel) <= 5))
                return "waiting";
            if (action === "apply") {
                if (Math.abs(sim("L:INI_PAYLOAD_WEIGHT_TOTAL", "number") - expected.payload) <= expected.payloadTolerance
                    && Math.abs(sim("FUEL TOTAL QUANTITY WEIGHT", "kilograms") - expected.fuel) <= expected.fuelTolerance)
                    return "already-loaded";
                return click("#applyLoadButton") ? "applied" : "waiting";
            }
            if (action === "instant") return click("#startLoad_instant") ? "started" : "waiting";
            return "blocked";
        """;

    private const string OfpControls = """
            if (action === "ofp-verify") {
                if (!airportsMatch) return "waiting";
                const text = control("#ofp");
                if (!text) return "waiting";
                const match = text.textContent.split("\n").slice(0, 12).some(line => {
                    const words = line.trim().toUpperCase().split(/\s+/);
                    const release = words.indexOf("RELEASE");
                    return words[0] === expected.number && words.indexOf(expected.route) >= 0
                        && words.indexOf("A20N") >= 0 && release >= 0
                        && words.slice(release + 1, release + 3).join(" ") === expected.release;
                });
                return match ? "verified" : "waiting";
            }
            if (action === "ofp-open")
                return visible(control("#simbriefDlButtonDash")) || visible(control("#simbriefDlButtonOFP"))
                    ? "ready" : click(".sidebar-button[rel=dash]") ? "waiting" : "blocked";
            if (action === "ofp-request")
                return click("#simbriefDlButtonDash") || click("#simbriefDlButtonOFP") ? "requested" : "blocked";
            return "blocked";
        """;

    private const string TakeoffControls = """
            const value = selector => {
                const element = control(selector);
                return visible(element) ? element.value : "";
            };
            const runway = "#show_runway_select";
            if (action === "open")
                return (value(runway) || click(".sidebar-button[rel=takeoff]")) ? "ready" : "blocked";
            if (action === "runway") {
                if (value(runway) === "RWY " + expected.runway) return "ready";
                if (!value(runway)) return "waiting";
                const runwayCard = control('[id="' + expected.runway + '"]');
                if (visible(runwayCard))
                    return /^RWY\s/.test(runwayCard.innerText) && click('[id="' + expected.runway + '"]')
                        ? "waiting" : "blocked";
                if (visible(control("#hide_runway_select"))) return "blocked";
                return click(runway) ? "waiting" : "blocked";
            }
            if (value(runway) !== "RWY " + expected.runway || !(Number(value("#output_tora")) > 0)) return "blocked";
            if (expected.flaps && value("#input_flaps") !== expected.flaps)
                return action === "configure" && click("#input_flaps") ? "waiting" : "blocked";

            const intersection = Number.isInteger(expected.availableMeters);
            const toga = "#input_toga";
            const antiIce = "#input_antiice";
            const weightInput = control("#input_weight");
            const unit = weightInput && weightInput.nextElementSibling && weightInput.nextElementSibling.innerText.trim();
            const takeoffWeight = Math.round(unit === "KG" ? expected.weight : unit === "LBS" || unit === "LB"
                ? expected.weight / 0.45359237 : NaN);
            if (!Number.isFinite(takeoffWeight)) return "blocked";
            if (action === "configure") {
                const windDirection = sim("AMBIENT WIND DIRECTION", "degrees");
                const windSpeed = sim("AMBIENT WIND VELOCITY", "knots");
                const temperature = sim("AMBIENT TEMPERATURE", "celsius");
                const pressure = sim("SEA LEVEL PRESSURE", "millibars");
                if (!(windDirection >= 0 && windDirection <= 360 && windSpeed >= 0 && windSpeed <= 100
                    && temperature >= -80 && temperature <= 60 && pressure >= 850 && pressure <= 1100)) return "blocked";
                const gross = sim("TOTAL WEIGHT", "kilograms");
                if (!(gross - expected.weight >= -50 && gross - expected.weight <= 2000)) return "blocked";
                const set = (selector, input) => {
                    const element = control(selector);
                    if (!visible(element) || element.disabled) return false;
                    element.value = String(input);
                    element.dispatchEvent(new Event("blur"));
                    return true;
                };
                const direction = ("000" + Math.round(windDirection)).slice(-3);
                const published = sim("L:INI_DEP_RUNWAY_LENGTH", "number") * 0.3048;
                if (intersection) {
                    if (!(expected.availableMeters >= 1800 && expected.availableMeters < published)) return "blocked";
                    const ice = sim("GENERAL ENG ANTI ICE POSITION:1", "bool") || sim("GENERAL ENG ANTI ICE POSITION:2", "bool");
                    const antiIceSetting = ice ? "ON" : "OFF";
                    if (value(toga) !== "ON") return click(toga) ? "waiting" : "blocked";
                    if (value(antiIce) !== antiIceSetting) return click(antiIce) ? "waiting" : "blocked";
                    if (!set("#output_tora", expected.availableMeters)) return "blocked";
                } else if (published > 0 && Math.abs(Number(value("#output_tora")) - published) > 2) {
                    if (!set("#output_tora", Math.round(published))) return "blocked";
                }
                return set("#input_wind", direction + "/" + Math.round(windSpeed))
                    && set("#input_temp", Math.round(temperature)) && set("#input_alt", Math.round(pressure))
                    && set("#input_weight", takeoffWeight) ? "ready" : "blocked";
            }
            if (intersection && (Number(value("#output_tora")) !== expected.availableMeters || value(toga) !== "ON"))
                return "blocked";
            if (Number(value("#input_weight")) !== takeoffWeight || !/^\d{3}\/\d{1,3}$/.test(value("#input_wind"))
                || !value("#input_temp") || !value("#input_alt")) return "blocked";
            if (action === "calculate") {
                for (const id of intersection ? ["#output_v1", "#output_vr", "#output_v2", "#output_mtow"]
                    : ["#output_v1", "#output_vr", "#output_v2"]) {
                    const output = control(id);
                    if (!visible(output)) return "blocked";
                    output.value = "";
                }
                const flexOutput = control("#output_flex");
                if (flexOutput) flexOutput.value = "";
                return click("#calculate") ? "calculated" : "blocked";
            }

            const v1 = Number(value("#output_v1"));
            const vr = Number(value("#output_vr"));
            const v2 = Number(value("#output_v2"));
            if (!(100 <= v1 && v1 <= vr && vr <= v2 && v2 <= 190)) return "waiting";
            if (intersection && !(Number(value("#output_mtow")) * 1000 >= takeoffWeight)) return "waiting";
            const flexOutput = value("#output_flex").trim().toUpperCase();
            const flex = value(toga) === "ON" || flexOutput === "TOGA" ? 0 : Number(flexOutput);
            if (value(toga) !== "ON" && flexOutput !== "TOGA"
                && !(Number.isInteger(flex) && flex > 0 && flex <= 100)) return "waiting";
            if (action === "send") return click("#send") ? "sent" : "waiting";
            if (action === "ack")
                return sim("L:FMGS_SEND_TO_PERF", "number") === 1
                    && sim("L:FMGS_V1_PERF", "number") === v1 && sim("L:FMGS_VR_PERF", "number") === vr
                    && sim("L:FMGS_V2_PERF", "number") === v2
                    ? "staged:" + [v1, vr, v2, flex].join(",")
                    : "waiting";
            return "blocked";
        """;

    private sealed class DebuggerPage
    {
        public int id { get; set; }
        public string? title { get; set; }
        public string? url { get; set; }
    }

    private sealed class DebuggerReply
    {
        public int id { get; set; }
        public Evaluation? result { get; set; }
    }

    private sealed class Evaluation
    {
        public bool wasThrown { get; set; }
        public EvaluationValue? result { get; set; }
    }

    private sealed class EvaluationValue
    {
        public string? value { get; set; }
    }
}
