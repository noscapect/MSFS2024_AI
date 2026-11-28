namespace Msfs2024Ai.Copilot.FullFlight;

internal sealed record A320RunwayEntry(A320TaxiRoute? Route, TaxiRunway Runway, TaxiPosition Threshold, TaxiPosition Direction)
{
    public double Course => Direction.Bearing;
    public double Along(TaxiPosition position) => (position - Threshold).Dot(Direction);
    public double CrossTrack(TaxiPosition position) => (position - Threshold).Dot(new TaxiPosition(Direction.North, -Direction.East));
    public const int MinimumTakeoffMeters = 1800;

    public double RemainingMeters(TaxiPosition position, double publishedMeters) =>
        Math.Min(Runway.Length, publishedMeters) - Math.Max(0, Along(position));

    public static A320RunwayEntry? AtLineup(TaxiPosition aircraft, double heading, string runwayName,
        IReadOnlyList<TaxiRunway> runways)
    {
        var runway = runways.FirstOrDefault(item => item.Primary == runwayName || item.Secondary == runwayName);
        if (runway.Length < MinimumTakeoffMeters || runway.Width < 30) return null;
        var direction = TaxiPosition.Direction(runway.Heading + (runway.Primary == runwayName ? 0 : 180));
        var result = new A320RunwayEntry(null, runway, runway.Threshold(runwayName), direction);
        var along = result.Along(aircraft);
        return along >= 0 && runway.Length - along >= MinimumTakeoffMeters && A320TakeoffTracking.Aligned(result.CrossTrack(aircraft),
            TaxiPosition.Turn(heading, result.Course)) ? result : null;
    }

    public static A320RunwayEntry? Plan(TaxiPosition aircraft, double heading, string runwayName,
        IReadOnlyDictionary<int, TaxiNode> nodes, IReadOnlyList<TaxiEdge> edges,
        IReadOnlyList<TaxiRunway> runways, TaxiPosition? verifiedHold)
    {
        var runway = runways.FirstOrDefault(item => item.Primary == runwayName || item.Secondary == runwayName);
        if (runway.Length < MinimumTakeoffMeters || runway.Width < 30) return null;
        var threshold = runway.Threshold(runwayName);
        var direction = TaxiPosition.Direction(runway.Heading + (runway.Primary == runwayName ? 0 : 180));
        var paths = edges.Where(edge => edge.Width >= 10 && nodes.ContainsKey(edge.Start) && nodes.ContainsKey(edge.End))
            .SelectMany(edge => new[] { edge, edge with { Start = edge.End, End = edge.Start } }).ToArray();
        var starts = FindHoldingApproaches(aircraft, heading, nodes, paths, runway, verifiedHold)
            .OrderBy(match => match.Score).ToArray();
        if (starts.Length == 0) return null;
        var first = starts[0];
        if (starts.Any(match => match.Hold != first.Hold && match.Score <= first.Score + 2)) return null;

        var pathsFrom = paths.Where(edge => !edge.Runway).ToLookup(edge => edge.Start);
        var runwayNodes = new HashSet<int>(paths.Where(edge => edge.Runway &&
            (edge.RunwayId == runway.Primary || edge.RunwayId == runway.Secondary)).Select(edge => edge.Start));
        var queue = new SortedDictionary<double, Queue<(int Node, int Previous, TaxiLeg[] Legs)>>();
        var visited = new HashSet<(int, int)>();
        Enqueue(first.Legs.Sum(leg => leg.Length), (first.Hold, first.Predecessor, first.Legs));
        while (queue.Count != 0)
        {
            var next = queue.First();
            var path = next.Value.Dequeue();
            if (next.Value.Count == 0) queue.Remove(next.Key);
            if (!visited.Add((path.Node, path.Previous)) || next.Key > 350) continue;

            var inbound = path.Legs[path.Legs.Length - 1];
            var at = inbound.End;
            var along = (at - threshold).Dot(direction);
            var center = threshold + direction * along;
            if ((runwayNodes.Contains(path.Node) || (at - center).Length <= 5) && (at - center).Length <= 12
                && along >= -8 && runway.Length - along >= MinimumTakeoffMeters + 48)
            {
                var lineup = CreateLineup(path.Legs, center, direction, runway);
                if (lineup != null)
                    return new A320RunwayEntry(new A320TaxiRoute(runwayName, lineup, nodes[first.Hold].Position), runway, threshold, direction);
            }

            foreach (var edge in pathsFrom[path.Node])
            {
                if (edge.End == path.Previous || nodes[edge.End].HoldShort) continue;
                var leg = new TaxiLeg(at, nodes[edge.End].Position, edge.Width);
                if (leg.Length <= 0.5 || Math.Abs(TaxiPosition.Turn((at - inbound.Start).Bearing, (leg.End - at).Bearing)) > 75
                    || runways.Any(other => other != runway && A320TaxiRoute.IntersectsRunway(leg.Start, leg.End, other))
                    || (leg.End - threshold).Dot(direction) > runway.Length - MinimumTakeoffMeters) continue;
                Enqueue(next.Key + leg.Length, (edge.End, path.Node, path.Legs.Concat(new[] { leg }).ToArray()));
            }
        }
        return null;

        void Enqueue(double distance, (int, int, TaxiLeg[]) path)
        {
            if (!queue.TryGetValue(distance, out var entries))
                queue.Add(distance, entries = new Queue<(int, int, TaxiLeg[])>());
            entries.Enqueue(path);
        }
    }

    private static IEnumerable<(int Hold, int Predecessor, TaxiLeg[] Legs, double Score)> FindHoldingApproaches(
        TaxiPosition aircraft, double heading, IReadOnlyDictionary<int, TaxiNode> nodes, TaxiEdge[] paths,
        TaxiRunway runway, TaxiPosition? verifiedHold)
    {
        var incoming = paths.Where(edge => !edge.Runway).ToLookup(edge => edge.End);
        foreach (var hold in nodes.Where(node => node.Value.HoldShort && (node.Value.Position - aircraft).Length <= 65
            && runway.Distance(node.Value.Position) is > 5 and <= 220
            && (verifiedHold == null || (node.Value.Position - verifiedHold.Value).Length <= 2)))
        {
            var queue = new Queue<(int Node, int Predecessor, TaxiLeg[] Legs, double Distance, int[] Visited)>();
            queue.Enqueue((hold.Key, -1, Array.Empty<TaxiLeg>(), 0, new[] { hold.Key }));
            while (queue.Count != 0)
            {
                var previous = queue.Dequeue();
                foreach (var edge in incoming[previous.Node])
                {
                    if (previous.Visited.Contains(edge.Start) || nodes[edge.Start].HoldShort) continue;
                    var leg = new TaxiLeg(nodes[edge.Start].Position, nodes[edge.End].Position, edge.Width);
                    if (leg.Length <= 0.5 || runway.Distance(leg.Start) < 5
                        || previous.Legs.Length != 0 && Math.Abs(TaxiPosition.Turn((leg.End - leg.Start).Bearing,
                            (previous.Legs[0].End - previous.Legs[0].Start).Bearing)) > 65) continue;
                    var predecessor = previous.Predecessor < 0 ? edge.Start : previous.Predecessor;
                    var join = leg.Start + (leg.End - leg.Start) * aircraft.Projection(leg.Start, leg.End);
                    var offset = (aircraft - join).Length;
                    var turn = Math.Abs(TaxiPosition.Turn(heading, (leg.End - leg.Start).Bearing));
                    var length = (leg.End - join).Length;
                    if (offset <= 5 && turn <= 35 && length > 0.5 && length + previous.Distance is >= 12 and <= 65)
                        yield return (hold.Key, predecessor, new[] { leg with { Start = join } }.Concat(previous.Legs).ToArray(),
                            offset + turn * 0.1);
                    if (previous.Distance + leg.Length <= 65 && previous.Legs.Length < 12)
                        queue.Enqueue((edge.Start, predecessor, new[] { leg }.Concat(previous.Legs).ToArray(),
                            previous.Distance + leg.Length, previous.Visited.Concat(new[] { edge.Start }).ToArray()));
                }
            }
        }
    }

    private static IReadOnlyList<TaxiLeg>? CreateLineup(TaxiLeg[] path, TaxiPosition center,
        TaxiPosition direction, TaxiRunway runway)
    {
        var last = path[path.Length - 1];
        var inbound = (last.End - last.Start) * (1 / last.Length);
        if (Math.Abs(TaxiPosition.Turn(inbound.Bearing, direction.Bearing)) > 115) return null;
        var cut = Math.Min(26, last.Length * 0.85);
        var start = last.End - inbound * cut;
        var end = center + direction * 34;
        var firstHandle = start + inbound * Math.Min(cut * 0.95, 21);
        var secondHandle = end - direction * 22;
        var result = path.Take(path.Length - 1).ToList();
        result.Add(last with { End = start });
        var previous = start;
        for (var index = 1; index <= 12; index++)
        {
            var t = index / 12d;
            var u = 1 - t;
            var point = start * (u * u * u) + firstHandle * (3 * u * u * t)
                + secondHandle * (3 * u * t * t) + end * (t * t * t);
            var taxiCenter = last.Start + (last.End - last.Start) * point.Projection(last.Start, last.End);
            if (runway.Distance(point) > 0 && (point - taxiCenter).Length > last.Width / 2 - 2) return null;
            if ((point - previous).Length > 0.5)
                result.Add(new TaxiLeg(previous, point, Math.Min(runway.Width, Math.Max(15, last.Width))));
            previous = point;
        }
        result.Add(new TaxiLeg(end, end + direction * 14, runway.Width));
        return result;
    }
}
