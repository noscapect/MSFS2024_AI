namespace Msfs2024Ai.Copilot.FullFlight;

internal readonly record struct TaxiPosition(double East, double North)
{
    public static TaxiPosition operator +(TaxiPosition a, TaxiPosition b) => new(a.East + b.East, a.North + b.North);
    public static TaxiPosition operator -(TaxiPosition a, TaxiPosition b) => new(a.East - b.East, a.North - b.North);
    public static TaxiPosition operator *(TaxiPosition a, double scale) => new(a.East * scale, a.North * scale);
    public double Length => Math.Sqrt(Dot(this));
    public double Dot(TaxiPosition other) => East * other.East + North * other.North;
    public double Bearing => Math.Atan2(East, North) * 180 / Math.PI;
    public static double Turn(double heading, double target) => (target - heading + 540) % 360 - 180;
    public static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(value, max));
    public static TaxiPosition Direction(double heading)
    {
        var radians = heading * Math.PI / 180;
        return new TaxiPosition(Math.Sin(radians), Math.Cos(radians));
    }

    public double Projection(TaxiPosition from, TaxiPosition to)
    {
        var delta = to - from;
        return Clamp((this - from).Dot(delta) / delta.Dot(delta), 0, 1);
    }
}

internal sealed record A320TaxiClearance(string Runway, IReadOnlyList<string> Taxiways, string? HoldTaxiway = null);
internal readonly record struct TaxiNode(TaxiPosition Position, int Type)
{
    public bool RunwayHoldShort => Type is 2 or 5;
    public bool HoldShort => RunwayHoldShort || Type is 4 or 6;
}

internal readonly record struct TaxiEdge(int Start, int End, double Width, string Name, bool Runway, string RunwayId);
internal readonly record struct TaxiLeg(TaxiPosition Start, TaxiPosition End, double Width)
{
    public double Length => (End - Start).Length;
}

internal readonly record struct TaxiRunway(TaxiPosition Center, double Heading, double Length, double Width, string Primary, string Secondary)
{
    public double Distance(TaxiPosition position)
    {
        var delta = position - Center;
        var along = Math.Max(0, Math.Abs(delta.Dot(TaxiPosition.Direction(Heading))) - Length / 2);
        var across = Math.Max(0, Math.Abs(delta.Dot(TaxiPosition.Direction(Heading + 90))) - Width / 2);
        return Math.Sqrt(along * along + across * across);
    }

    // A displaced threshold or intersection departure can put a valid hold
    // well beyond a fixed radius. Measure lateral separation independently.
    public bool IsDepartureHold(TaxiPosition position, string runway)
    {
        if (Distance(position) is <= 5 or > 220) return false;
        var axis = TaxiPosition.Direction(Heading + (runway == Primary ? 0 : 180));
        var along = (position - Threshold(runway)).Dot(axis);
        return Length - Math.Max(0, along) >= A320RunwayEntry.MinimumTakeoffMeters + 48;
    }

    public TaxiPosition Threshold(string runway) => Center + TaxiPosition.Direction(Heading) * (runway == Primary ? -Length / 2 : Length / 2);
}

internal sealed record A320TaxiRoute(string Runway, IReadOnlyList<TaxiLeg> Legs, TaxiPosition HoldLine,
    bool StartsOutsideTaxiway = false)
{
    private readonly record struct Step(int From, int Node, int Taxiway, int ConnectorMeters = 0);
    private const int MaximumTaxiwayConnectorMeters = 180;

    public A320TaxiRoute? RemainingFrom(TaxiPosition position, double heading)
    {
        // A restart may occur on an unnamed connector. Match against the verified route
        // in the direction of travel, then retain every segment from there to the same hold line.
        var matches = Legs.Select((leg, index) =>
        {
            var delta = leg.End - leg.Start;
            var start = leg.Start + delta * position.Projection(leg.Start, leg.End);
            return (Index: index, Start: start, Offset: (position - start).Length,
                HeadingError: Math.Abs(TaxiPosition.Turn(heading, delta.Bearing)));
        }).Where(candidate => candidate.Offset <= 5 && candidate.HeadingError <= 35)
            .OrderBy(candidate => candidate.Offset + candidate.HeadingError * 0.1).ToArray();
        if (matches.Length == 0) return null;
        var match = matches[0];
        if (matches.Any(other => Math.Abs(other.Index - match.Index) > 2
            && Math.Abs(other.Offset - match.Offset) < 2 && Math.Abs(other.HeadingError - match.HeadingError) < 10))
            return null;
        var remaining = Legs.Skip(match.Index).ToList();
        if ((remaining[0].End - match.Start).Length > 0.3)
            remaining[0] = remaining[0] with { Start = match.Start };
        else if (remaining.Count > 1)
            remaining.RemoveAt(0);
        return this with { Legs = remaining };
    }

    public static A320TaxiRoute? Plan(TaxiPosition aircraft, double heading, IReadOnlyDictionary<int, TaxiNode> nodes,
        IReadOnlyList<TaxiEdge> edges, IReadOnlyList<TaxiRunway> runways, A320TaxiClearance clearance, out string error,
        bool requireRunwayEntry = false, bool pavedStart = false, bool allowHoldOnly = false, bool allowApronConnector = false)
    {
        error = "The airport scenery did not supply the cleared runway and named taxiways.";
        var runway = runways.FirstOrDefault(item => item.Primary == clearance.Runway || item.Secondary == clearance.Runway);
        if (!(runway.Length > 0) || nodes.Count == 0 || clearance.Taxiways.Count == 0) return null;
        var sceneryNames = new HashSet<string>(edges.Where(edge => !edge.Runway).Select(edge => edge.Name), StringComparer.Ordinal);
        IReadOnlyList<string> names = clearance.Taxiways.Select(name => ResolveTaxiwayName(name, sceneryNames)).ToArray();
        var missing = names.FirstOrDefault(name => !sceneryNames.Contains(name));
        if (missing != null)
        {
            error = $"Taxiway {missing} from the clearance is missing from this airport's MSFS scenery.";
            return null;
        }
        var holdTaxiway = clearance.HoldTaxiway == null ? null : ResolveTaxiwayName(clearance.HoldTaxiway, sceneryNames);
        var threshold = runway.Threshold(clearance.Runway);
        var holds = new HashSet<int>(nodes.Where(pair => pair.Value.HoldShort
            && (holdTaxiway == null || edges.Any(edge => edge.Name == holdTaxiway
                && (edge.Start == pair.Key || edge.End == pair.Key)))
            && (requireRunwayEntry
                ? runway.IsDepartureHold(pair.Value.Position, clearance.Runway)
                : runway.Distance(pair.Value.Position) is > 5 and <= 170
                    && (pair.Value.Position - threshold).Length <= Math.Max(300, runway.Length * 0.30)))
            .Select(pair => pair.Key));
        if (holds.Count == 0)
        {
            error = $"No scenery holding point could be verified near runway {clearance.Runway}.";
            return null;
        }

        var usable = edges.Where(edge => !edge.Runway && edge.Width >= 10 && nodes.ContainsKey(edge.Start)
            && nodes.ContainsKey(edge.End) && edge.Start != edge.End
            && (nodes[edge.Start].Position - nodes[edge.End].Position).Length > 0.3)
            .SelectMany(edge => new[] { edge, edge with { Start = edge.End, End = edge.Start } })
            .Where(edge => !runways.Any(item => IntersectsRunway(nodes[edge.Start].Position, nodes[edge.End].Position, item)))
            .ToArray();
        var adjacency = usable.ToLookup(edge => edge.Start);
        // Only inspect these edges after the runway-entry planner has validated
        // a lineup. Taxi search must never use links inside the runway buffer.
        var entryLinks = new Lazy<ILookup<int, TaxiEdge>>(() => edges
            .Where(e => !e.Runway && e.Width >= 10 && nodes.ContainsKey(e.Start) && nodes.ContainsKey(e.End))
            .SelectMany(e => new[] { e, e with { Start = e.End, End = e.Start } })
            .ToLookup(e => e.Start));
        // A scenery junction can carry the connecting lane's name only on
        // a branch. Count the junction without driving down that branch and back.
        int AdvanceAtJunction(int node, int index, string name)
        {
            var next = EnterTaxiway(names, index, name);
            if (!allowApronConnector || next >= 0 || index < 0 || index + 2 >= names.Count) return next;
            return name == names[index + 2] && adjacency[node].Any(e => e.Name == names[index + 1])
                ? index + 2 : next;
        }
        var costs = new Dictionary<Step, double>();
        var legs = new Dictionary<Step, (Step? Previous, TaxiLeg Leg)>();
        var joins = new Dictionary<Step, IReadOnlyList<TaxiLeg>>();
        var queue = new SortedDictionary<double, Queue<Step>>();

        bool Visit(Step next, Step? previous, TaxiLeg leg, double cost)
        {
            if (costs.TryGetValue(next, out var existing) && existing <= cost) return false;
            costs[next] = cost;
            legs[next] = (previous, leg);
            if (!queue.TryGetValue(cost, out var ties)) queue[cost] = ties = new Queue<Step>();
            ties.Enqueue(next);
            return true;
        }

        var apron = usable.Select(edge => new TaxiLeg(nodes[edge.Start].Position, nodes[edge.End].Position, edge.Width))
            .Where(leg => (aircraft - (leg.Start + (leg.End - leg.Start)
                * aircraft.Projection(leg.Start, leg.End))).Length < 65).ToArray();
        var apronGap = ApronGap(aircraft, apron);
        var outsideTaxiway = pavedStart && apronGap is > 2 and <= 10;
        foreach (var edge in usable)
        {
            var index = EnterTaxiway(names, -1, edge.Name);
            // After a long push the first short link can already be behind us.
            if (allowApronConnector && index < -1 && names.Count > 1 && edge.Name == names[1]
                && adjacency[edge.Start].Any(e => e.Name == names[0])
                && (aircraft - nodes[edge.Start].Position).Length <= 45)
                index = 1;
            // GSX can leave the aircraft on a named apron lane just beside
            // the start of the clearance. Only use it to reach the first name.
            if (allowApronConnector && index < -1 && !names.Contains(edge.Name)
                && (aircraft - nodes[edge.End].Position).Length <= 70)
                index = -1;
            if (index < -1) continue;
            var start = nodes[edge.Start].Position;
            var end = nodes[edge.End].Position;
            var fraction = aircraft.Projection(start, end);
            var joining = start + (end - start) * fraction;
            var offset = (aircraft - joining).Length;
            var course = (end - start).Bearing;
            var key = new Step(edge.Start, edge.End, index);
            if (offset <= Math.Min(edge.Width / 2 - 3, 10) && (end - joining).Length >= 1
                && Math.Abs(TaxiPosition.Turn(heading, course)) <= 55)
            {
                if (Visit(key, null, new TaxiLeg(joining, end, edge.Width), (end - joining).Length + offset * 6))
                    joins.Remove(key);
                continue;
            }
            if (offset > 47) continue;
            foreach (var fractionAhead in new[] { 0.2, 0.45, 0.7, 0.9 }.Where(value => value >= fraction))
            {
                var merge = start + (end - start) * fractionAhead;
                var join = JoinTaxiway(aircraft, heading, merge, course, apron, runways, outsideTaxiway ? apronGap : 2);
                if (join.Count == 0) continue;
                if (Visit(key, null, new TaxiLeg(merge, end, edge.Width),
                    join.Sum(leg => leg.Length) + (end - merge).Length + offset * 2 + 25))
                    joins[key] = join;
            }
        }
        error = "No connected route from the aircraft to the runway holding point follows the ATC taxiways without crossing a runway.";
        var hasStart = queue.Count > 0;
        int furthest = -1;
        A320TaxiRoute? holdOnly = null;
        while (queue.Count > 0)
        {
            var first = queue.First();
            var step = first.Value.Dequeue();
            if (first.Value.Count == 0) queue.Remove(first.Key);
            if (costs[step] != first.Key) continue;
            furthest = Math.Max(furthest, step.Taxiway);
            var complete = step.Taxiway == names.Count - 1;
            // A named entry may begin on the far side of the hold marking.
            // Verify those names on the separate lineup path, never taxi past it.
            if (holds.Contains(step.Node) && (complete || requireRunwayEntry && nodes[step.Node].RunwayHoldShort
                && step.Taxiway >= 0 && entryLinks.Value[step.Node].Any(edge => edge.Name == names[step.Taxiway + 1])))
            {
                var result = new List<TaxiLeg>();
                for (Step? cursor = step; cursor is Step reached; cursor = legs[reached].Previous)
                {
                    result.Add(legs[reached].Leg);
                    if (legs[reached].Previous == null && joins.TryGetValue(reached, out var join))
                        result.AddRange(join.Reverse());
                }
                result.Reverse();
                var hold = nodes[step.Node].Position;
                if (TrimToHold(result, 24))
                {
                    var final = result[result.Count - 1];
                    var entry = requireRunwayEntry ? A320RunwayEntry.Plan(final.End, (final.End - final.Start).Bearing,
                        clearance.Runway, nodes, edges, runways, hold) : null;
                    if (!requireRunwayEntry || entry?.Route is { } lineup && (complete ||
                        EntryMatches(lineup.Legs, step.Node, step.Taxiway, names, nodes, entryLinks.Value)))
                    {
                        error = "";
                        return new A320TaxiRoute(clearance.Runway, result, hold, outsideTaxiway);
                    }
                    if (complete && allowHoldOnly && nodes[step.Node].RunwayHoldShort)
                        holdOnly ??= new A320TaxiRoute(clearance.Runway, result, hold, outsideTaxiway);
                    error = "The cleared taxi route does not lead to a verified departure-end runway entry.";
                }
            }
            // An ILS marker can sit on a cleared connector before the actual runway hold.
            if (holds.Contains(step.Node) && nodes[step.Node].RunwayHoldShort) continue;
            foreach (var edge in adjacency[step.Node])
            {
                var next = AdvanceAtJunction(step.Node, step.Taxiway, edge.Name);
                var leg = new TaxiLeg(nodes[edge.Start].Position, nodes[edge.End].Position, edge.Width);
                var connectorMeters = 0;
                // Scenery can split a junction into several named or unnamed
                // links. They may only bridge consecutive cleared taxiways.
                if (allowApronConnector && next < -1 && step.Taxiway >= 0 && step.Taxiway + 1 < names.Count
                    && !names.Contains(edge.Name))
                {
                    connectorMeters = step.ConnectorMeters + (int)Math.Ceiling(leg.Length);
                    if (connectorMeters > MaximumTaxiwayConnectorMeters || nodes[edge.End].RunwayHoldShort) continue;
                    next = step.Taxiway;
                }
                if (step.ConnectorMeters > 0 && connectorMeters == 0 && next != step.Taxiway + 1) continue;
                if (allowApronConnector && step.Taxiway == -1)
                {
                    if (next < -1 && !names.Contains(edge.Name)) next = -1;
                    if (next == -1 && (first.Key + (nodes[edge.End].Position - nodes[edge.Start].Position).Length > 90
                        || (aircraft - nodes[edge.End].Position).Length > 70)) continue;
                }
                if (next < -1) continue;
                var turn = Math.Abs(TaxiPosition.Turn((legs[step].Leg.End - legs[step].Leg.Start).Bearing, (leg.End - leg.Start).Bearing));
                if (turn > 135) continue;
                var penalty = connectorMeters == 0 ? 0 : leg.Length + (step.ConnectorMeters == 0 ? 100 : 0);
                Visit(new Step(edge.Start, edge.End, next, connectorMeters), step, leg, first.Key + leg.Length + turn * 0.2 + penalty);
            }
        }
        if (holdOnly == null && pavedStart && !allowApronConnector)
        {
            var recovered = Plan(aircraft, heading, nodes, edges, runways, clearance, out error,
                requireRunwayEntry, pavedStart, allowHoldOnly, allowApronConnector: true);
            return recovered;
        }
        if (holdOnly != null) error = "";
        else if (!hasStart) error = "Could not connect the aircraft's current position and heading to the cleared taxiway.";
        else if (furthest >= 0)
            error = furthest + 1 < names.Count
                ? $"Taxi search reached {names[furthest]} but could not connect to {names[furthest + 1]}."
                : $"Taxi search reached {names[furthest]} but found no usable hold for runway {clearance.Runway}.";
        return holdOnly;
    }

    internal static string ResolveTaxiwayName(string name, HashSet<string> labels)
    {
        if (labels.Contains(name)) return name;
        if (name.StartsWith("INN", StringComparison.Ordinal) && name.Length > 3 && char.IsDigit(name[3]))
        {
            var alias = "IN" + name.Substring(3);
            if (labels.Contains(alias)) return alias;
        }
        if (name.StartsWith("IN", StringComparison.Ordinal) && name.Length > 2 && char.IsDigit(name[2]))
        {
            var alias = "INN" + name.Substring(2);
            if (labels.Contains(alias)) return alias;
        }
        return name;
    }

    private static IReadOnlyList<TaxiLeg> JoinTaxiway(TaxiPosition aircraft, double heading, TaxiPosition merge,
        double course, IReadOnlyList<TaxiLeg> apron, IReadOnlyList<TaxiRunway> runways, double startingGap)
    {
        if ((merge - aircraft).Length is < 14 or > 52) return Array.Empty<TaxiLeg>();
        foreach (var startArm in new[] { 13, 17, 21, 25, 9 })
        foreach (var endArm in new[] { 13, 17, 21, 9 })
        {
            var startHandle = aircraft + TaxiPosition.Direction(heading) * startArm;
            var endHandle = merge - TaxiPosition.Direction(course) * endArm;
            var lastSample = aircraft;
            var lastBearing = heading;
            var lastLegEnd = aircraft;
            var legs = new List<TaxiLeg>();
            var allowedGap = startingGap;
            var distance = 0d;
            for (var index = 1; index <= 30; index++)
            {
                var t = index / 30.0;
                var u = 1 - t;
                var sample = aircraft * (u * u * u) + startHandle * (3 * u * u * t)
                    + endHandle * (3 * u * t * t) + merge * (t * t * t);
                var travel = sample - lastSample;
                var turn = Math.Abs(TaxiPosition.Turn(lastBearing, travel.Bearing)) * Math.PI / 180;
                var gap = ApronGap(sample, apron);
                distance += travel.Length;
                if (travel.Length < 7 * turn || runways.Any(runway => runway.Distance(sample) < 8)
                    || gap > allowedGap || (distance > 12 && gap > 2)) break;
                // From a paved pushback endpoint beyond the mapped corridor, every sample must approach it.
                allowedGap = Math.Max(2, gap);
                if ((sample - lastLegEnd).Length >= 4 || index == 30)
                {
                    legs.Add(new TaxiLeg(lastLegEnd, sample, 13));
                    lastLegEnd = sample;
                }
                if (index == 30) return legs;
                lastSample = sample;
                lastBearing = travel.Bearing;
            }
        }
        return Array.Empty<TaxiLeg>();
    }

    private static double ApronGap(TaxiPosition position, IReadOnlyList<TaxiLeg> apron)
    {
        var gap = double.PositiveInfinity;
        foreach (var leg in apron)
        {
            var center = leg.Start + (leg.End - leg.Start) * position.Projection(leg.Start, leg.End);
            gap = Math.Min(gap, (position - center).Length - leg.Width / 2);
        }
        return gap;
    }

    internal static bool EntryMatches(IReadOnlyList<TaxiLeg> legs, int hold, int index, IReadOnlyList<string> names,
        IReadOnlyDictionary<int, TaxiNode> nodes, ILookup<int, TaxiEdge> adjacency)
    {
        var current = hold;
        var started = false;
        foreach (var leg in legs)
        {
            if (!started && leg.Start != nodes[hold].Position) continue;
            started = true;
            if (leg.Start != nodes[current].Position) return false;
            var found = false;
            foreach (var edge in adjacency[current])
            {
                if (nodes[edge.End].Position != leg.End) continue;
                var next = EnterTaxiway(names, index, edge.Name);
                if (next < -1) continue;
                index = next;
                current = edge.End;
                found = true;
                break;
            }
            if (!found) return false;
            if (index == names.Count - 1) return true;
        }
        return false;
    }

    private static int EnterTaxiway(IReadOnlyList<string> names, int index, string name)
    {
        if (string.IsNullOrEmpty(name) || index >= 0 && name == names[index]) return index;
        return index + 1 < names.Count && name == names[index + 1] ? index + 1 : -2;
    }

    internal static bool IntersectsRunway(TaxiPosition start, TaxiPosition end, TaxiRunway runway)
    {
        var length = (end - start).Length;
        var samples = Math.Max(1, (int)Math.Ceiling(length / 6));
        for (var index = 0; index <= samples; index++)
            if (runway.Distance(start + (end - start) * ((double)index / samples)) < 5) return true;
        return false;
    }

    private static bool TrimToHold(List<TaxiLeg> legs, double clearance)
    {
        while (legs.Count > 0)
        {
            var last = legs[legs.Count - 1];
            if (last.Length > clearance + 0.5)
            {
                legs[legs.Count - 1] = last with { End = last.End + (last.Start - last.End) * (clearance / last.Length) };
                return true;
            }
            clearance = Math.Max(0, clearance - last.Length);
            legs.RemoveAt(legs.Count - 1);
        }
        return false;
    }
}
