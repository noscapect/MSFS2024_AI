using System.Globalization;
using System.Text.RegularExpressions;

namespace Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;

internal sealed partial class A320TabletLoading
{
    internal static string[] DestinationFields(string airport, string report, ArrivalIls ils, double radioHeight)
    {
        var main = Regex.Split(report, @"\s(?:TEMPO|BECMG|RMK|PROB\d\d)\b")[0];
        var wind = Regex.Match(main, @"\b(\d{3}|VRB)(\d{2,3})(?:G\d{2,3})?(KT|MPS)\b");
        var temp = Regex.Match(main, @"\b(M?)(\d\d)/(?:M?\d\d|//)");
        var pressure = Regex.Match(main, @"\b([QA])(\d{4})\b");
        if (!Regex.IsMatch(airport, "^[A-Z0-9]{4}$") || !Regex.IsMatch(main, @"\b" + airport + @"\b")
            || !wind.Success || !temp.Success || !pressure.Success || radioHeight is not (>= 1 and <= 700))
            throw new InvalidOperationException("Missing destination METAR or simulator radio decision height.");
        var hpa = int.Parse(pressure.Groups[2].Value, CultureInfo.InvariantCulture);
        if (pressure.Groups[1].Value == "A") hpa = (int)Math.Round(hpa * 0.3386389);
        var speed = int.Parse(wind.Groups[2].Value, CultureInfo.InvariantCulture);
        if (wind.Groups[3].Value == "MPS") speed = (int)Math.Round(speed * 1.943844);
        var direction = wind.Groups[1].Value == "VRB" ? 0 : int.Parse(wind.Groups[1].Value, CultureInfo.InvariantCulture);
        if (hpa is < 850 or > 1100 || direction > 360 || speed > 250)
            throw new InvalidOperationException("Destination weather outside expected range.");
        // METAR winds are true. PERF APPR expects magnetic wind.
        if (ils.TrueCourse is double course && direction != 0)
            direction = ((int)Math.Round(direction + ils.Course - course) + 720) % 360;
        return new[] { hpa.ToString(CultureInfo.InvariantCulture),
            temp.Groups[2].Value + (temp.Groups[1].Value == "M" ? "-" : ""),
            FormattableString.Invariant($"{direction:000}/{speed:00}"),
            Math.Round(radioHeight).ToString(CultureInfo.InvariantCulture) };
    }

    internal async Task<(int Qnh, string Summary)> EnterDestinationAsync(string airport, ArrivalIls ils, double radioHeight, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        token = limit.Token;
        var serializer = CreateSerializer();
        using var socket = await ConnectAsync(serializer, token).ConfigureAwait(false);
        var expected = serializer.Serialize(new { airports = _airports, airport, id = Guid.NewGuid().ToString("N") });
        var request = 0;
        async Task<string> Read(string action)
        {
            var value = await EvaluateTabletAsync(socket, serializer, ++request,
                BuildTabletExpression(expected, "arrival-perf-" + action, DestinationControls), token).ConfigureAwait(false);
            if (string.IsNullOrEmpty(value) || value == "blocked")
                throw new InvalidOperationException($"PERF APPR interrupted at {action}.");
            return value!;
        }
        async Task<string> Poll(string action)
        {
            for (var i = 0; i < 30; i++)
            {
                var value = await Read(action).ConfigureAwait(false);
                if (value != "waiting") return value;
                await Task.Delay(150, token).ConfigureAwait(false);
            }
            throw new InvalidOperationException($"PERF APPR no response at {action}.");
        }
        var report = await Poll("weather").ConfigureAwait(false);
        var fields = DestinationFields(airport, report, ils, radioHeight);
        var previous = -1;
        for (var i = 0; i < 7; i++)
        {
            var phase = await Read("phase").ConfigureAwait(false);
            if (phase == "4") break;
            if (phase == "open" && previous == -1) await Read("PERF").ConfigureAwait(false);
            else if (int.TryParse(phase, out var index) && index is >= 1 and <= 3 && index > previous)
            {
                previous = index;
                await Read("next" + index).ConfigureAwait(false);
            }
            else throw new InvalidOperationException($"Unexpected PERF phase {phase}.");
            await Task.Delay(750, token).ConfigureAwait(false);
        }
        var selectors = new[] { "LSK1L", "LSK2L", "LSK3L", "LSK3R" };
        async Task Press(string key)
        {
            if (await Read("key-" + key).ConfigureAwait(false) != "sent")
                throw new InvalidOperationException("PERF APPR key unavailable.");
            await Task.Delay(200, token).ConfigureAwait(false);
            if (await Poll("ack").ConfigureAwait(false) != "ready")
                throw new InvalidOperationException($"PERF APPR {key} rejected.");
        }
        for (var field = 0; field < fields.Length; field++)
        {
            if (field == 0) await Press("CLR").ConfigureAwait(false);
            foreach (var digit in fields[field])
                await Press(digit == '/' ? "SLASH" : digit == '-' ? "PLUS" : digit.ToString()).ConfigureAwait(false);
            await Press(selectors[field]).ConfigureAwait(false);
            await Task.Delay(300, token).ConfigureAwait(false);
        }
        return (int.Parse(fields[0], CultureInfo.InvariantCulture),
            $"{airport} QNH {fields[0]}, TEMP {fields[1]}, WIND {fields[2]}, RADIO {fields[3]}");
    }

    private const string DestinationControls = """
        const op = action.slice("arrival-perf-".length);
        if (sim("L:FMGS1_ACTIVE_SUBSYSTEM","number") !== 1) return "blocked";
        let job = window.__vfoDest;
        if (op === "weather" && (!job || job.id !== expected.id)) {
            job = window.__vfoDest = {id:expected.id, report:"waiting"};
            Coherent.call("GET_METAR_BY_IDENT", expected.airport).then(m => {
                job.report = m && m.icao === expected.airport && m.metarString || "blocked";
            }, () => job.report = "blocked");
        }
        if (!job || job.id !== expected.id) return "blocked";
        if (op === "weather") return job.report;
        const phase = sim("L:INI_FMC_PAGE1","number") === 17 ? String(sim("L:FMGS1_PERF_PAGE","number")) : "open";
        if (op === "phase") return phase;
        const press = key => {
            job.ack = "waiting";
            SimVar.SetSimVarValue("L:INI_MCDU1_" + key, "number", 1).then(
                () => job.ack = "ready", () => job.ack = "blocked");
            return "sent";
        };
        if (op === "PERF" && phase === "open") return press("PERF");
        if (op === "next" + phase && /^[123]$/.test(phase)) return press("LSK6R");
        if (phase !== "4") return "blocked";
        if (op === "ack") return job.ack;
        return op.startsWith("key-") ? press(op.slice(4)) : "blocked";
        """;
}
