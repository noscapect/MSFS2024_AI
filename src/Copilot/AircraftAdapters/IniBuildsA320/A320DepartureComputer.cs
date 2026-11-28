using System.Text.RegularExpressions;
using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed partial class A320TabletLoading
{
    public async Task PrepareRouteAsync(ImportedFlightPlan plan, bool fileWithSimulatorAtc, CancellationToken sessionToken)
    {
        var departureRunway = Runway(plan.OriginRunway);
        var arrivalRunway = Runway(plan.DestinationRunway);
        if (departureRunway == null || arrivalRunway == null || plan.CruiseAltitudeFeet is not (>= 1000 and <= 42000))
            throw new InvalidOperationException("The aircraft needs both planned runways and cruise altitude.");

        var fixes = plan.Navlog.Where(fix => !fix.IsSidStar && fix.Identifier is not ("TOC" or "TOD" or "ETP")
            && fix.Identifier != plan.OriginIcao && fix.Identifier != plan.DestinationIcao).ToArray();
        if (fixes.Any(fix => !Regex.IsMatch(fix.Identifier, @"\A[A-Z0-9]{2,12}\z")
            || !(fix.Latitude is >= -90 and <= 90) || !(fix.Longitude is >= -180 and <= 180)))
            throw new InvalidOperationException("One or more SimBrief enroute fixes has no usable location.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var requestId = 0;
        var expected = serializer.Serialize(new
        {
            airports = _airports,
            origin = plan.OriginIcao,
            destination = plan.DestinationIcao,
            departureRunway,
            arrivalRunway,
            sid = plan.SidIdentifier,
            sidTransition = plan.SidTransition,
            star = plan.StarIdentifier,
            starTransition = plan.StarTransition,
            altitude = plan.CruiseAltitudeFeet.Value,
            fixes = fixes.Select(fix => new { id = fix.Identifier, lat = fix.Latitude, lon = fix.Longitude, via = fix.ViaAirway }),
            session = Guid.NewGuid().ToString("N")
        });

        Task<string?> EvaluateAsync(string action) => EvaluateTabletAsync(socket, serializer, ++requestId,
            BuildTabletExpression(expected, action, RouteControls), token);
        await WaitForComputerAsync(EvaluateAsync, "route-open", "ready", "The simulator route interface is unavailable.", token);
        await WaitForComputerAsync(EvaluateAsync, "route-send", "sent", "The aircraft did not supply a matching SimBrief route.", token);
        // The aircraft temporarily publishes its empty route while rebuilding the FMGS legs.
        await Task.Delay(3500, token).ConfigureAwait(false);
        await WaitForComputerAsync(EvaluateAsync, "route-verify", "verified",
            "The aircraft could not verify the SimBrief procedures and route with the selected approach.", token);
        if (fileWithSimulatorAtc)
            await WaitForComputerAsync(EvaluateAsync, "route-file", "filed", "Built-in ATC did not verify receipt of the filed flight plan.", token);
    }

    public async Task PrepareWeightsAsync(ImportedFlightPlan plan, double zfw, double tow, CancellationToken sessionToken)
    {
        await RunComputerAsync(new { airports = _airports, zfw, tow, costIndex = plan.CostIndex },
            new[] { "navdata", "loadsheet", "fmgc-menu", "fmgc-select", "fplan", "init", "init-a", "init-b",
                "block", "verify-weight", "radio" },
            sessionToken).ConfigureAwait(false);
    }

    public async Task ConfirmTakeoffAsync(string runway, CancellationToken sessionToken, int? availableMeters = null)
    {
        var actions = availableMeters.HasValue ? new[] { "intersection-perf", "intersection-confirm-perf", "intersection-verify-perf" }
            : new[] { "perf", "confirm-perf", "verify-perf", "close-doors" };
        await RunComputerAsync(new { airports = _airports, runway, availableMeters }, actions, sessionToken).ConfigureAwait(false);
    }

    public Task ReleaseGroundEquipmentAsync(CancellationToken sessionToken) =>
        RunComputerAsync(new { airports = _airports }, new[] { "remove-equipment", "verify-equipment" }, sessionToken);

    private async Task RunComputerAsync(object input, string[] actions, CancellationToken sessionToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var expected = serializer.Serialize(input);
        var requestId = 0;
        Task<string?> EvaluateAsync(string action) => EvaluateTabletAsync(socket, serializer, ++requestId,
            BuildTabletExpression(expected, action, McduControls), token);

        foreach (var action in actions)
        {
            var response = await WaitForComputerAsync(EvaluateAsync, action, "ready",
                $"The aircraft could not verify the {action} step.", token, acceptKeys: true).ConfigureAwait(false);
            if (response.StartsWith("keys:", StringComparison.Ordinal))
            {
                foreach (var key in response.Substring(5).Split(','))
                {
                    if (!Regex.IsMatch(key, @"\A(?:[0-9]|CLR|SLASH|DECIMAL|LSK[125][LR])\z")
                        || await EvaluateAsync("key-" + key).ConfigureAwait(false) != "ready")
                        throw new InvalidOperationException($"The MCDU interrupted the {action} entry.");
                    await Task.Delay(200, token).ConfigureAwait(false);
                }
            }
            await Task.Delay(300, token).ConfigureAwait(false);
        }
    }

    private static async Task<string> WaitForComputerAsync(Func<string, Task<string?>> evaluate,
        string action, string result, string error, CancellationToken token, bool acceptKeys = false)
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var response = await evaluate(action).ConfigureAwait(false);
            if (response == result || acceptKeys && response?.StartsWith("keys:", StringComparison.Ordinal) == true)
                return response!;
            if (response != "waiting") break;
            await Task.Delay(300, token).ConfigureAwait(false);
        }
        throw new InvalidOperationException(error);
    }

    private static object? Runway(string name)
    {
        var match = Regex.Match(name.Trim().ToUpperInvariant(), @"\A(0[1-9]|[12][0-9]|3[0-6])([LCR]?)\z");
        return match.Success ? new { __Type = "JS_RunwayIdentifier", number = match.Groups[1].Value,
            designator = match.Groups[2].Value } : null;
    }

    private const string RouteControls = """
        const sameAirports = route => route && route.departureAirport.ident === expected.origin
            && route.destinationAirport.ident === expected.destination && !route.isVfr;
        const sameRunway = (one, other) => one.number === other.number && one.designator === other.designator;
        const request = session => {
            session.requestTime = Date.now();
            session.id = null;
            session.response = null;
            Coherent.call("REQUEST_AVIONICS_ROUTE").then(id => session.id = id, () => session.failed = true);
        };
        let session = window.__vfoDepartureRoute;
        if (!session) {
            session = window.__vfoDepartureRoute = {};
            session.listener = RegisterViewListener("JS_LISTENER_PLANNEDROUTE", () => {
                session.listener.on("AvionicsRouteRequestResponse", (route, id) => session.response = { route, id });
                session.ready = true;
            });
        }
        if (!session.ready) return "waiting";
        if (action === "route-open") {
            session.stage = "initial";
            session.generation = expected.session;
            session.failed = false;
            session.filing = false;
            session.fileAccepted = false;
            session.filed = null;
            session.checkedExistingClearance = false;
            request(session);
            return "ready";
        }
        if (session.failed || session.generation !== expected.session) return "blocked";
        if (action === "route-file") {
            const matches = () => sameAirports(session.filed) && session.filed.isVfr === false
                && session.filed.departure === expected.sid && session.filed.arrival === expected.star
                && sameRunway(session.filed.departureRunway, expected.departureRunway)
                && sameRunway(session.filed.destinationRunway, expected.arrivalRunway);
            if (!session.filing && sim("ATC CLEARED IFR", "bool")) {
                if (!session.checkedExistingClearance) {
                    Coherent.call("GET_ATC_ROUTE").then(route => {
                        session.filed = route;
                        session.checkedExistingClearance = true;
                    }, () => session.failed = true);
                    return "waiting";
                }
                if (matches()) return "filed";
            }
            // A cached ATC route can match while the controller still offers VFR options.
            if (!session.filing) {
                session.filing = true;
                Coherent.call("FILE_ROUTE_WITH_ATC", session.route).then(
                    () => session.fileAccepted = true, () => session.failed = true);
                return "waiting";
            }
            if (!session.fileAccepted) return "waiting";
            if (matches()) return "filed";
            Coherent.call("GET_ATC_ROUTE").then(route => session.filed = route, () => session.failed = true);
            return "waiting";
        }
        if (action === "route-verify" && session.stage === "send") {
            session.stage = "verify";
            request(session);
            return "waiting";
        }
        const response = session.response;
        if (!response || session.id !== response.id) {
            if (session.stage === "verify" && Date.now() - session.requestTime >= 2000) request(session);
            return "waiting";
        }
        const route = JSON.parse(JSON.stringify(response.route));
        if (!sameAirports(route)) return "blocked";
        if (action === "route-send") {
            route.departureRunway = expected.departureRunway;
            route.destinationRunway = expected.arrivalRunway;
            route.departure = expected.sid;
            route.departureTransition = expected.sidTransition;
            route.arrival = expected.star;
            route.arrivalTransition = expected.starTransition;
            route.cruiseAltitude = { __Type: "JS_FlightAltitude", altitude: expected.altitude / 100, isFlightLevel: true };
            if (!route.approach.type || !sameRunway(route.approach.runway, expected.arrivalRunway)) {
                route.approach = { __Type: "JS_ApproachIdentifier", type: "ILS", runway: expected.arrivalRunway, suffix: "" };
                route.approachTransition = "";
            }
            const existing = route.enroute;
            route.enroute = expected.fixes.map(fix => existing.find(leg => leg.fixIcao.ident === fix.id
                && (!leg.hasLatLon || (Math.abs(leg.lat - fix.lat) < .02 && Math.abs(leg.lon - fix.lon) < .02)))
                || { __Type: "JS_EnrouteLeg", fixIcao: { __Type: "JS_ICAO", type: "U", region: "", airport: "", ident: fix.id },
                    via: "", isPpos: false, hasLatLon: true, lat: fix.lat, lon: fix.lon, hasPointBearingDistance: false,
                    referenceIcao: { __Type: "JS_ICAO", type: "", region: "", airport: "", ident: "" }, bearing: 0, distance: 0,
                    name: "", altitude: null });
            session.route = route;
            session.stage = "send";
            Coherent.call("SEND_ROUTE_TO_AVIONICS", route).catch(() => session.failed = true);
            return "sent";
        }
        if (action !== "route-verify") return "blocked";
        const required = expected.fixes.filter((fix, index) =>
            !(index === 0 && expected.sid && fix.via === expected.sid && route.departure === expected.sid));
        const actual = route.enroute.filter(leg => leg.fixIcao.ident !== "DISCONTI").map(leg => leg.fixIcao.ident);
        const lastFix = route.enroute.filter(leg => leg.fixIcao.ident !== "DISCONTI").length;
        const firstGap = route.enroute.findIndex(leg => leg.fixIcao.ident === "DISCONTI");
        if (route.departure !== expected.sid || route.arrival !== expected.star || !route.approach.type
            || !sameRunway(route.approach.runway, expected.arrivalRunway)
            || (route.departureRunway.number && !sameRunway(route.departureRunway, expected.departureRunway))
            || !(sim("L:INI_DEP_RUNWAY_LENGTH", "number") > 0) || !(sim("L:INI_ARR_RUNWAY_LENGTH", "number") > 0)
            || !(JSON.stringify(actual) === JSON.stringify(required.map(fix => fix.id))
                || JSON.stringify(actual) === JSON.stringify(expected.fixes.map(fix => fix.id)))
            || (firstGap >= 0 && (firstGap < lastFix || !expected.star))) {
            if (Date.now() - session.requestTime >= 1000) request(session);
            return "waiting";
        }
        return "verified";
        """;

    private const string McduControls = """
        const local = name => sim("L:" + name, "number");
        const page = local("INI_FMC_PAGE1");
        const key = name => {
            SimVar.SetSimVarValue("L:INI_MCDU1_" + name, "number", 1);
            return "ready";
        };
        const numberKeys = text => Array.from(text).map(letter =>
            letter === "." ? "DECIMAL" : letter === "/" ? "SLASH" : letter).join(",");
        if (action === "navdata") {
            const dates = SimVar.GetGameVarValue("FLIGHT NAVDATA DATE RANGE", "string");
            if (typeof dates !== "string") return "blocked";
            const match = /^([A-Z]{3})(\d{2})([A-Z]{3})(\d{2})\/(\d{2})$/.exec(dates.trim());
            if (!match) return "blocked";
            const months = ["JAN","FEB","MAR","APR","MAY","JUN","JUL","AUG","SEP","OCT","NOV","DEC"];
            const start = months.indexOf(match[1]);
            const end = months.indexOf(match[3]);
            const year = 2000 + Number(match[5]);
            if (start < 0 || end < 0) return "blocked";
            const startDay = Number(match[2]);
            const endDay = Number(match[4]);
            const from = Date.UTC(year - (start > end ? 1 : 0), start, startDay);
            const to = Date.UTC(year, end, endDay);
            if (new Date(from).getUTCDate() !== startDay || new Date(to).getUTCDate() !== endDay || from >= to)
                return "blocked";
            // MSFS can publish the upcoming AIRAC cycle the day before its effective date.
            const day = 86400000;
            const now = Date.now();
            return now >= from - day && now < to + day ? "ready" : "blocked";
        }
        if (action === "radio") return local("INI_ILS_AUTOTUNE_ACTIVE") === 1 ? "ready" : "blocked";
        if (action === "loadsheet") {
            const cg = control("#zfwcgval");
            return cg && /ZFWCG.+\d{2}(\.\d)?%/.test(cg.textContent) ? "ready" : "blocked";
        }
        const fmgsActive = local("FMGS1_ACTIVE_SUBSYSTEM") === 1;
        const mcduMenu = page === 1 || page === 22;
        if (action === "fmgc-menu") {
            if (local("FMGS1_LOADING_SUBSYSTEM") !== 0) return "waiting";
            return fmgsActive || mcduMenu ? "ready" : key("MENU");
        }
        if (action === "fmgc-select") {
            if (local("FMGS1_LOADING_SUBSYSTEM") !== 0) return "waiting";
            return fmgsActive ? "ready" : mcduMenu ? key("LSK1L") : "waiting";
        }
        if (action === "fplan") return fmgsActive ? key("FPLAN") : "waiting";
        if (!fmgsActive) return "blocked";
        if (action === "init") return page === 4 ? key("INIT") : "waiting";
        if (action === "init-a") {
            if (page !== 2) return "waiting";
            return Number.isInteger(expected.costIndex) && expected.costIndex >= 0 && expected.costIndex <= 999
                ? "keys:CLR," + numberKeys(String(expected.costIndex)) + ",LSK5L" : "ready";
        }
        if (action === "init-b") return page === 2 ? key("NEXT") : "blocked";
        if (action === "block") {
            if (page !== 2) return "blocked";
            const cg = /([\d.]+)%/.exec(control("#zfwcgval").textContent);
            const weight = Array.from(tablet.querySelectorAll(".acdata")).find(row =>
                row.firstElementChild && row.firstElementChild.textContent.trim() === "Dry Weight");
            const unit = weight && /\b(kg|lbs?)$/i.exec(weight.lastElementChild.textContent.trim());
            if (!cg || !(Number(cg[1]) >= 15 && Number(cg[1]) <= 40) || !unit) return "blocked";
            const factor = unit[1].toLowerCase() === "kg" ? 1 : 0.45359237;
            return "keys:" + numberKeys((expected.zfw / factor / 1000).toFixed(1) + "/" + Number(cg[1]).toFixed(1))
                + ",LSK1R,LSK2R";
        }
        if (action.startsWith("key-")) return page === 2 ? key(action.slice(4)) : "blocked";
        if (action === "verify-weight") return Math.abs(local("FMGS_TAKEOFF_WEIGHT") - expected.tow) <= 150
            ? "ready" : "waiting";
        if (action === "perf") return key("PERF");
        if (action === "confirm-perf") {
            if (page !== 17 || local("FMGS1_PERF_PAGE") !== 0) return "waiting";
            const rwy = control("#show_runway_select");
            const tora = control("#output_tora");
            const expectedTora = expected.availableMeters || local("INI_DEP_RUNWAY_LENGTH") * .3048;
            if (!rwy || rwy.value !== "RWY " + expected.runway || !tora
                || !(Math.abs(expectedTora - Number(tora.value)) <= (expected.availableMeters ? 0 : 2))
                || local("FMGS_SEND_TO_PERF") !== 1) return "blocked";
            return key("LSK6R");
        }
        if (action === "verify-perf") {
            const v1 = local("FMGS_V1_PERF"), vr = local("FMGS_VR_PERF"), v2 = local("FMGS_V2_PERF");
            const output = selector => {
                const element = control(selector);
                return element ? Number(element.value) : NaN;
            };
            return page === 17 && local("FMGS_SEND_TO_PERF") === 0 && v1 >= 100 && vr >= v1 && v2 >= vr
                && (!expected.availableMeters
                    || v1 === output("#output_v1") && vr === output("#output_vr") && v2 === output("#output_v2"))
                ? "ready" : "waiting";
        }
        if (action === "close-doors") {
            if (!visible(control("#configs_CloseAll")))
                return click(".sidebar-button[rel=ground]") ? "waiting" : "blocked";
            return click("#configs_CloseAll") ? "ready" : "blocked";
        }
        if (action === "remove-equipment" || action === "verify-equipment") {
            if (local("INI_EXT_PWR_ON") !== 0 || !local("INI_APU_AVAILABLE")) return "blocked";
            if (!local("INI_GPU_AVAIL") && !local("INI_CHOCKS_ENABLED")) return "ready";
            if (action === "verify-equipment") return "waiting";
            if (!visible(control("#groundEquip_GPU")))
                return click(".sidebar-button[rel=ground]") ? "waiting" : "blocked";
            if (local("INI_GPU_AVAIL") && !click("#groundEquip_GPU")) return "blocked";
            if (local("INI_CHOCKS_ENABLED") && !click("#groundEquip_CHOCKS")) return "blocked";
            return "ready";
        }
        return "blocked";
        """;
}
