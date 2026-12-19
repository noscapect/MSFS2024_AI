using System.Globalization;
using System.Text.RegularExpressions;
using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed partial class A320TabletLoading
{
    internal sealed record ArrivalIls(int FrequencyHz, double Course, int? ThresholdFeet, int? InterceptFeet,
        double? Latitude = null, double? Longitude = null, double? TrueCourse = null, double ThresholdOffsetNm = 0,
        string Runway = "", string Suffix = "", string Star = "", string FinalFixes = "", string TransitionFixes = "")
    {
        public bool IsFinalFix(string? waypoint) => ContainsFix(FinalFixes, waypoint);
        public bool IsApproachFix(string? waypoint) => IsFinalFix(waypoint) || ContainsFix(TransitionFixes, waypoint);

        private static bool ContainsFix(string fixes, string? waypoint) => !string.IsNullOrWhiteSpace(waypoint)
            && fixes.Split(',').Contains(waypoint!.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    internal static int NormalizeIlsHz(int frequency) => (int)Math.Round(frequency / 50000.0) * 50000;

    internal async Task TuneArrivalIlsAsync(ArrivalIls ils, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, timeout.Token).ConfigureAwait(false);
        var settings = serializer.Serialize(new { airports = _airports });
        var request = 0;
        Task<string?> ReadAsync(string action) => EvaluateTabletAsync(socket, serializer, ++request,
            BuildTabletExpression(settings, action, ArrivalRadioControls), timeout.Token);
        await WaitForComputerAsync(ReadAsync, "arrival-radio-open", "ready", "The captain MCDU F-PLN page did not open.", timeout.Token)
            .ConfigureAwait(false);
        var radioPage = await WaitForComputerAsync(ReadAsync, "arrival-radio-page", "rad-nav:", "The captain MCDU RAD NAV page did not open.",
            timeout.Token, acceptPrefix: true).ConfigureAwait(false);
        if (!int.TryParse(radioPage.Substring("rad-nav:".Length), out var page))
            throw new InvalidOperationException("The MCDU RAD NAV page could not be verified.");
        var frequency = (ils.FrequencyHz / 1e6).ToString("F2", CultureInfo.InvariantCulture);
        var keys = new[] { "CLR" }.Concat(frequency.Select(digit => digit == '.' ? "DECIMAL" : digit.ToString())).Append("LSK3L");
        foreach (var key in keys)
        {
            if (await ReadAsync($"arrival-radio-key-{page}-{key}").ConfigureAwait(false) != "ready")
                throw new InvalidOperationException("The aircraft interrupted the RAD NAV ILS entry.");
            await Task.Delay(180, timeout.Token).ConfigureAwait(false);
        }
    }

    private const string ArrivalRadioControls = """
        const page = sim("L:INI_FMC_PAGE1", "number");
        if (sim("L:FMGS1_ACTIVE_SUBSYSTEM", "number") !== 1) return "blocked";
        const press = key => SimVar.SetSimVarValue("L:INI_MCDU1_" + key, "number", 1);
        if (action === "arrival-radio-open") {
            if (page === 4) {
                press("RADNAV");
                return "ready";
            }
            if (!sim("L:INI_MCDU1_FPLAN", "number")) press("FPLAN");
            return "waiting";
        }
        if (action === "arrival-radio-page") return page !== 4 && page > 0 ? "rad-nav:" + page : "waiting";
        const key = /^arrival-radio-key-(\d+)-(CLR|[0-9]|DECIMAL|LSK3L)$/.exec(action);
        if (!key || Number(key[1]) !== page || page === 4) return "blocked";
        press(key[2]);
        return "ready";
        """;

    internal async Task<ArrivalIls> ReadArrivalIlsAsync(string airport, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, timeout.Token).ConfigureAwait(false);
        var expected = serializer.Serialize(new { airports = _airports, airport, request = Guid.NewGuid().ToString("N") });
        var expression = BuildTabletExpression(expected, "arrival-ils", ArrivalFacilityControls);
        var request = 0;
        var response = await WaitForComputerAsync(action => EvaluateTabletAsync(socket, serializer, ++request,
            expression, timeout.Token), "arrival-ils", "ready:", "Could not verify an active FMGS ILS procedure and its runway facility.",
            timeout.Token, acceptPrefix: true).ConfigureAwait(false);
        var fields = response.Split(':');
        if (fields.Length != 14 || !Regex.IsMatch(fields[9], @"\A(?:0[1-9]|[12][0-9]|3[0-6])[LCR]?\z")
            || !int.TryParse(fields[1], out var frequency) || frequency is < 108099500 or > 111950500
            || !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var course)
            || course is < 0 or >= 360 || double.IsNaN(course))
            throw new InvalidOperationException("The runway ILS frequency or course is invalid.");
        var channel = NormalizeIlsHz(frequency);
        if (Math.Abs(channel - frequency) > 500) throw new InvalidOperationException("Invalid ILS channel.");
        double? Coordinate(int i, double limit) =>
            double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && Math.Abs(value) <= limit ? value : null;
        return new ArrivalIls(channel, course,
            int.TryParse(fields[3], out var elevation) && elevation is >= -1500 and <= 15000 ? elevation : null,
            int.TryParse(fields[4], out var intercept) && intercept is >= 1000 and <= 20000 ? intercept : null,
            Coordinate(5, 90), Coordinate(6, 180), Coordinate(7, 360), Coordinate(8, 2) ?? 0,
            fields[9], fields[10], fields[11], fields[12], fields[13]);
    }

    private const string ArrivalFacilityControls = """
        let session = window.__vfoArrivalFacility;
        if (!session) {
            session = window.__vfoArrivalFacility = {};
            session.routes = RegisterViewListener("JS_LISTENER_PLANNEDROUTE", () => {
                session.routes.on("AvionicsRouteRequestResponse", (route, id) => session.routeResponse = { route, id });
                session.routesReady = true;
            });
            session.listener = RegisterViewListener("JS_LISTENER_FACILITY", () => {
                session.listener.on("SendAirport", airport => {
                    if (airport.icaoStruct && airport.icaoStruct.ident === session.airport
                        && Array.isArray(airport.runways) && airport.runways.length) session.facility = airport;
                });
                session.ready = true;
            });
        }
        if (!session.ready || !session.routesReady) return "waiting";
        if (session.routeRequest !== expected.request) {
            session.routeRequest = expected.request;
            session.routeResponse = null;
            session.routeId = null;
            session.routeFailed = false;
            Coherent.call("REQUEST_AVIONICS_ROUTE").then(id => session.routeId = id, () => session.routeFailed = true);
            return "waiting";
        }
        if (session.routeFailed) return "unavailable";
        if (!session.routeResponse || session.routeId !== session.routeResponse.id) return "waiting";
        const route = session.routeResponse.route;
        const approach = route && route.approach;
        if (!route || route.destinationAirport?.ident !== expected.airport || approach?.type !== "ILS" || !approach.runway)
            return "unavailable";
        const activeRunway = String(approach.runway.number).padStart(2, "0") + (approach.runway.designator || "");
        const suffix = approach.suffix || "";
        if (session.airport !== expected.airport || (!session.facility && Date.now() - session.requestedAt > 2500)) {
            session.airport = expected.airport;
            session.facility = null;
            session.requestedAt = Date.now();
            // Request approaches alongside runways for the final approach fix altitude.
            Coherent.call("LOAD_AIRPORT_FROM_STRUCT", { __Type: "JS_ICAO", type: "A", region: "", airport: "",
                ident: expected.airport }, 69).catch(() => {});
        }
        if (!session.facility) return "waiting";
        const designators = ["", "L", "R", "C"];
        for (const runway of session.facility.runways) {
            const ends = runway.designation.split("-");
            const primary = ends[0].padStart(2, "0") + (designators[runway.designatorCharPrimary] || "");
            const secondary = (ends[1] || "").padStart(2, "0") + (designators[runway.designatorCharSecondary] || "");
            const ils = primary === activeRunway ? runway.primaryILSFrequency
                : secondary === activeRunway ? runway.secondaryILSFrequency : null;
            if (!ils || !(ils.freqMHz > 0)) continue;
            const elevation = primary === activeRunway ? runway.primaryElevation : runway.secondaryElevation;
            const threshold = Number.isFinite(elevation) ? elevation : runway.elevation;
            const fixes = [];
            const finalFixes = new Set();
            const transitionFixes = new Set();
            const fixIdent = leg => leg.fixIcaoStruct?.ident || String(leg.fixIcao || "").slice(7).trim();
            for (const app of session.facility.approaches || []) {
                const end = String(app.runwayNumber).padStart(2, "0")
                    + (designators[app.runwayDesignation === undefined ? app.runwayDesignator : app.runwayDesignation] || "");
                if (app.approachType !== 4 || end !== activeRunway || (app.approachSuffix || "") !== suffix) continue;
                const faf = (app.finalLegs || []).find(leg => (leg.fixTypeFlags & 8) !== 0);
                if (faf && faf.altitude1 > 0) fixes.push(Math.round(faf.altitude1 / 0.3048));
                for (const leg of app.finalLegs || []) {
                    const ident = fixIdent(leg);
                    if (ident) finalFixes.add(ident);
                }
                const transition = (app.transitions || []).find(item => item.name === route.approachTransition);
                for (const leg of transition?.legs || []) {
                    const ident = fixIdent(leg);
                    if (ident) transitionFixes.add(ident);
                }
            }
            return ["ready", Math.round(ils.freqMHz * 1000000), ils.localizerCourse,
                Number.isFinite(threshold) ? Math.round(threshold / 0.3048) : "",
                fixes.length ? Math.max(...fixes) : "", runway.latitude, runway.longitude,
                (runway.direction + (primary === activeRunway ? 0 : 180)) % 360,
                (runway.length / 2 - ((primary === activeRunway ? runway.primaryThresholdLength
                    : runway.secondaryThresholdLength) || 0)) / 1852, activeRunway, suffix, route.arrival || "",
                [...finalFixes].join(","), [...transitionFixes].join(",")].join(":");
        }
        return "unavailable";
        """;
    public async Task<string> PrepareRouteAsync(ImportedFlightPlan plan, bool fileWithSimulatorAtc, CancellationToken sessionToken)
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
        var arrival = await WaitForComputerAsync(EvaluateAsync, "route-verify", "verified:",
            "The aircraft could not verify the SimBrief procedures and route with the selected approach.", token,
            acceptPrefix: true);
        if (fileWithSimulatorAtc)
            await WaitForComputerAsync(EvaluateAsync, "route-file", "filed", "Built-in ATC did not verify receipt of the filed flight plan.", token);
        return arrival.Substring("verified:".Length);
    }

    public async Task PrepareWeightsAsync(ImportedFlightPlan plan, double zfw, double tow, CancellationToken sessionToken)
    {
        await RunComputerAsync(new { airports = _airports, zfw, tow, costIndex = plan.CostIndex },
            new[] { "navdata", "loadsheet", "fmgc-menu", "fmgc-select", "fplan", "init", "init-a", "init-b",
                "block", "verify-weight", "radio" },
            sessionToken).ConfigureAwait(false);
    }

    public async Task ConfirmTakeoffAsync(string runway, TakeoffPerformance performance, CancellationToken sessionToken,
        int? availableMeters = null, bool enginesRunning = false)
    {
        var actions = enginesRunning ? new[] { "holding-takeoff-perf", "holding-takeoff-confirm-perf", "holding-takeoff-verify-perf" }
            : new[] { "perf", "confirm-perf", "verify-perf", "close-doors" };
        await RunComputerAsync(new { airports = _airports, runway, availableMeters, v1 = performance.V1,
            vr = performance.Vr, v2 = performance.V2, flexTemperature = performance.FlexTemperature },
            actions, sessionToken).ConfigureAwait(false);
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
        string action, string result, string error, CancellationToken token, bool acceptKeys = false, bool acceptPrefix = false)
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var response = await evaluate(action).ConfigureAwait(false);
            if (response == result || acceptKeys && response?.StartsWith("keys:", StringComparison.Ordinal) == true
                || acceptPrefix && response?.StartsWith(result, StringComparison.Ordinal) == true)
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
        const sameApproach = (one, other) => one.type === other.type && (one.suffix || "") === (other.suffix || "")
            && sameRunway(one.runway, other.runway);
        const fix = leg => leg && (leg.fixIcaoStruct ? leg.fixIcaoStruct.ident : String(leg.fixIcao || "").slice(7).trim());
        const restrictSpl = expected.destination === "EHAM";
        const usesSpl = legs => legs.some(leg => fix(leg) === "SPL");
        const selectArrival = (airport, route) => {
            const star = airport.arrivals.find(item => item.name === expected.star);
            const designators = ["", "L", "R", "C"];
            const runwayMatches = item => Number(item.runwayNumber) === Number(expected.arrivalRunway.number)
                && designators[item.runwayDesignation === undefined ? item.runwayDesignator : item.runwayDesignation]
                    === expected.arrivalRunway.designator;
            const starRunway = star && star.runwayTransitions.find(runwayMatches);
            const starLegs = (starRunway && starRunway.legs.length ? starRunway.legs : star && star.commonLegs) || [];
            const starExit = fix(starLegs[starLegs.length - 1]);
            const ils = airport.approaches.filter(item => item.approachType === 4 && runwayMatches(item)
                && (!restrictSpl || !usesSpl(item.finalLegs)));
            const matches = [];
            for (const approach of ils)
                for (const transition of approach.transitions)
                    if (starExit && transition.name && fix(transition.legs[0]) === starExit
                        && (!restrictSpl || !usesSpl(transition.legs)))
                        matches.push({ approach, transition: transition.name });
            const prior = route.approach.type === "ILS" && sameRunway(route.approach.runway, expected.arrivalRunway)
                ? route.approach.suffix : undefined;
            const selected = matches.find(item => item.approach.approachSuffix === prior && item.transition === route.approachTransition)
                || matches.find(item => !item.approach.approachSuffix && item.transition === starExit)
                || matches.find(item => !item.approach.approachSuffix) || matches[0];
            const approach = selected ? selected.approach
                : ils.find(item => item.approachSuffix === prior) || ils.find(item => !item.approachSuffix) || ils[0];
            return { hasIls: !!approach, suffix: approach ? approach.approachSuffix : "",
                transition: selected ? selected.transition : "" };
        };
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
            session.facilities = RegisterViewListener("JS_LISTENER_FACILITY", () => {
                session.facilities.on("SendAirport", airport => {
                    if (airport.icaoStruct && airport.icaoStruct.ident === session.destination
                        && Array.isArray(airport.approaches) && Array.isArray(airport.arrivals))
                        session.airport = airport;
                });
                session.facilitiesReady = true;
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
            session.destination = expected.destination;
            session.airport = null;
            session.airportRequested = false;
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
            if (!session.airportRequested && session.facilitiesReady) {
                session.airportRequested = true;
                session.airportRequestedAt = Date.now();
                Coherent.call("LOAD_AIRPORT_FROM_STRUCT", route.destinationAirport, 5).catch(() => {});
            }
            if (!session.airport && Date.now() - (session.airportRequestedAt || session.requestTime) < 4000) return "waiting";
            const arrival = session.airport ? selectArrival(session.airport, route) : { hasIls: false, transition: "" };
            const retainApproach = !arrival.hasIls && route.approach.type
                && sameRunway(route.approach.runway, expected.arrivalRunway);
            route.departureRunway = expected.departureRunway;
            route.destinationRunway = expected.arrivalRunway;
            route.departure = expected.sid;
            route.departureTransition = expected.sidTransition;
            route.arrival = expected.star;
            route.arrivalTransition = expected.starTransition;
            route.cruiseAltitude = { __Type: "JS_FlightAltitude", altitude: expected.altitude / 100, isFlightLevel: true };
            if (!retainApproach)
                route.approach = { __Type: "JS_ApproachIdentifier", type: "ILS", runway: expected.arrivalRunway,
                    suffix: arrival.suffix || "" };
            route.approachTransition = retainApproach && !restrictSpl ? route.approachTransition || "" : arrival.transition;
            const existing = route.enroute;
            route.enroute = expected.fixes.map(fix => existing.find(leg => leg.fixIcao.ident === fix.id
                && (!leg.hasLatLon || (Math.abs(leg.lat - fix.lat) < .02 && Math.abs(leg.lon - fix.lon) < .02)))
                || { __Type: "JS_EnrouteLeg", fixIcao: { __Type: "JS_ICAO", type: "U", region: "", airport: "", ident: fix.id },
                    via: "", isPpos: false, hasLatLon: true, lat: fix.lat, lon: fix.lon, hasPointBearingDistance: false,
                    referenceIcao: { __Type: "JS_ICAO", type: "", region: "", airport: "", ident: "" }, bearing: 0, distance: 0,
                    name: "", altitude: null });
            session.route = route;
            session.requestedTransition = route.approachTransition;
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
        if (route.departure !== expected.sid || route.arrival !== expected.star
            || (expected.starTransition && route.arrivalTransition !== expected.starTransition)
            || !sameApproach(route.approach, session.route.approach)
            || (route.approachTransition && (session.requestedTransition || restrictSpl)
                && route.approachTransition !== session.requestedTransition)
            || (route.departureRunway.number && !sameRunway(route.departureRunway, expected.departureRunway))
            || !(sim("L:INI_DEP_RUNWAY_LENGTH", "number") > 0) || !(sim("L:INI_ARR_RUNWAY_LENGTH", "number") > 0)
            || !(JSON.stringify(actual) === JSON.stringify(required.map(fix => fix.id))
                || JSON.stringify(actual) === JSON.stringify(expected.fixes.map(fix => fix.id)))
            || (firstGap >= 0 && (firstGap < lastFix || !expected.star))) {
            if (Date.now() - session.requestTime >= 1000) request(session);
            return "waiting";
        }
        const approach = route.approach.type + " " + route.approach.runway.number
            + route.approach.runway.designator + (route.approach.suffix || "");
        return "verified:" + (route.arrival || "No STAR") + " / " + approach
            + (route.approachTransition ? " via " + route.approachTransition
                : session.requestedTransition ? " (" + session.requestedTransition + " requested; transition not confirmed by the FMGS)"
                    : " (no connected approach transition)");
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
            return page === 17 && local("FMGS1_PERF_PAGE") === 0 && local("FMGS_SEND_TO_PERF") === 0
                && local("FMGS_V1_PERF") === expected.v1 && local("FMGS_VR_PERF") === expected.vr
                && local("FMGS_V2_PERF") === expected.v2 && local("FMGS_FLEX_PERF") === expected.flexTemperature
                && local("INI_FLEX_TEMPERATURE") === expected.flexTemperature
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
