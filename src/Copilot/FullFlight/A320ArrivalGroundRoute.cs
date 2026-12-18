namespace Msfs2024Ai.Copilot.FullFlight;

internal sealed record A320ArrivalTaxiClearance(string Stand, IReadOnlyList<string> Taxiways);

internal static class A320ArrivalGroundRoute
{
    internal sealed record Exit(A320TaxiRoute Route, TaxiRunway Runway, double TurnDistance, string Taxiway);
    internal sealed record StandRoute(A320TaxiRoute Route, TaxiPosition Position, double Heading);

    internal static Exit? FindExit(TaxiPosition position, double heading, double speed, string runwayName,
        IReadOnlyDictionary<int, TaxiNode> nodes, IReadOnlyList<TaxiEdge> edges, IReadOnlyList<TaxiRunway> runways)
    {
        var runway = runways.FirstOrDefault(item => item.Primary == runwayName || item.Secondary == runwayName);
        if (runway.Length <= 0 || runway.Distance(position) > 5) return null;
        var direction = TaxiPosition.Direction(runway.Heading + (runway.Primary == runwayName ? 0 : 180));
        if (Math.Abs(TaxiPosition.Turn(heading, direction.Bearing)) > 20) return null;
        var axis = runway.Threshold(runwayName);
        var otherRunways = runways.Where(item => item != runway).ToArray();
        var paths = Usable(nodes, edges, otherRunways).ToLookup(edge => edge.Start);
        var rolloutDistance = Math.Max(18, (speed * speed - 16 * 16) * 0.514444 * 0.514444 / 2.8 + 22);
        var candidates = paths.SelectMany(group => group)
            .Select(edge => (Edge: edge, Start: nodes[edge.Start].Position, End: nodes[edge.End].Position))
            .Where(item => Math.Abs((item.Start - axis).Dot(TaxiPosition.Direction(direction.Bearing + 90))) <= 8
                && Math.Abs((item.End - item.Start).Dot(TaxiPosition.Direction(direction.Bearing + 90))) >= 1)
            .Select(item => (item.Edge, item.Start, item.End, Ahead: (item.Start - position).Dot(direction)))
            .Where(item => item.Ahead >= rolloutDistance
                && (item.Start - axis).Dot(direction) <= runway.Length
                && Math.Abs(TaxiPosition.Turn(direction.Bearing, (item.End - item.Start).Bearing)) <= 100)
            .OrderBy(item => item.Ahead);
        foreach (var candidate in candidates)
        {
            var startLeg = new TaxiLeg(position, candidate.Start, runway.Width);
            var first = new TaxiLeg(candidate.Start, candidate.End, candidate.Edge.Width);
            var queue = new Queue<(int Node, int Previous, TaxiLeg[] Legs, TaxiPosition? Hold)>();
            queue.Enqueue((candidate.Edge.End, candidate.Edge.Start, new[] { first },
                nodes[candidate.Edge.End].RunwayHoldShort ? candidate.End : null));
            var visited = new HashSet<(int, int, bool)>();
            while (queue.Count > 0)
            {
                var (node, previous, legs, hold) = queue.Dequeue();
                if (!visited.Add((node, previous, hold.HasValue)) || legs.Sum(leg => leg.Length) > 300) continue;
                var last = legs[legs.Length - 1];
                if (hold is { } line && (last.End - line).Length >= 30 && runway.Distance(last.End) >= 30
                    && otherRunways.All(other => other.Distance(last.End) >= 25))
                {
                    var route = new A320TaxiRoute(runwayName, new[] { startLeg }.Concat(legs).ToArray(), line);
                    return new Exit(route, runway, candidate.Ahead, candidate.Edge.Name);
                }
                foreach (var edge in paths[node])
                {
                    if (edge.End == previous || edge.End < 0) continue;
                    var next = new TaxiLeg(last.End, nodes[edge.End].Position, edge.Width);
                    if (next.Length <= 0.5 || Math.Abs(TaxiPosition.Turn((last.End - last.Start).Bearing,
                        (next.End - next.Start).Bearing)) > 95 || hold.HasValue && runway.Distance(next.End) <= 5) continue;
                    queue.Enqueue((edge.End, node, legs.Concat(new[] { next }).ToArray(),
                        hold ?? (nodes[edge.End].RunwayHoldShort && runway.Distance(next.End) > 5 ? next.End : null)));
                }
            }
        }
        return null;
    }

    internal static StandRoute? FindStand(TaxiPosition position, double heading, A320ArrivalTaxiClearance clearance,
        int stand, double standHeading, IReadOnlyDictionary<int, TaxiNode> nodes, IReadOnlyList<TaxiEdge> edges,
        IReadOnlyList<TaxiRunway> runways)
    {
        if (!nodes.TryGetValue(stand, out var end) || clearance.Taxiways.Count == 0) return null;
        var usable = Usable(nodes, edges, runways).Where(edge => edge.End >= 0 || edge.End == stand).ToArray();
        var labels = new HashSet<string>(usable.Select(edge => edge.Name), StringComparer.Ordinal);
        var names = clearance.Taxiways.Select(name => A320TaxiRoute.ResolveTaxiwayName(name, labels)).ToArray();
        if (names.Any(name => !labels.Contains(name))) return null;
        var paths = usable.ToLookup(edge => edge.Start);
        var queue = new SortedDictionary<double, Queue<(int Node, int Previous, int Index, double Gap, TaxiLeg[] Legs)>>();
        var best = new HashSet<(int Node, int Previous, int Index, int Gap)>();
        foreach (var edge in usable.Where(edge => edge.Start >= 0 && edge.End >= 0))
        {
            var a = nodes[edge.Start].Position;
            var b = nodes[edge.End].Position;
            var join = a + (b - a) * position.Projection(a, b);
            var offset = (join - position).Length;
            var turn = Math.Abs(TaxiPosition.Turn(heading, (b - a).Bearing));
            if (offset > Math.Min(8, edge.Width / 2 - 3) || turn > 45 || (b - join).Length < 0.5) continue;
            var index = edge.Name == names[0] ? 0 : -1;
            if (index < 0 && names.Contains(edge.Name)) continue;
            var leg = new TaxiLeg(join, b, edge.Width);
            Enqueue(leg.Length + offset * 4 + turn * 0.1, (edge.End, edge.Start, index, index < 0 ? leg.Length : 0, new[] { leg }));
        }
        while (queue.Count > 0)
        {
            var first = queue.First();
            var (node, previous, index, gap, legs) = first.Value.Dequeue();
            if (first.Value.Count == 0) queue.Remove(first.Key);
            if (!best.Add((node, previous, index, (int)Math.Ceiling(gap / 5)))) continue;
            var last = legs[legs.Length - 1];
            if (node == stand && index == names.Length - 1
                && Math.Abs(TaxiPosition.Turn((last.End - last.Start).Bearing, standHeading)) <= 25)
                return new StandRoute(new A320TaxiRoute("", legs, end.Position), end.Position, standHeading);
            foreach (var edge in paths[node])
            {
                if (edge.End == previous || edge.End == stand && index != names.Length - 1) continue;
                var next = new TaxiLeg(last.End, nodes[edge.End].Position, edge.Width);
                var turn = Math.Abs(TaxiPosition.Turn((last.End - last.Start).Bearing, (next.End - next.Start).Bearing));
                if (next.Length <= 0.5 || turn > 105) continue;
                var nextIndex = index + 1 < names.Length && edge.Name == names[index + 1] ? index + 1 : index;
                var onCleared = nextIndex >= 0 && edge.Name == names[nextIndex];
                var nextGap = onCleared ? 0 : gap + next.Length;
                if (!onCleared && (names.Contains(edge.Name) || nextGap > 180)) continue;
                Enqueue(first.Key + next.Length + turn * 0.2 + (onCleared ? 0 : next.Length),
                    (edge.End, node, nextIndex, nextGap, legs.Concat(new[] { next }).ToArray()));
            }
        }
        return null;

        void Enqueue(double cost, (int Node, int Previous, int Index, double Gap, TaxiLeg[] Legs) state)
        {
            if (!queue.TryGetValue(cost, out var tied)) queue[cost] = tied = new();
            tied.Enqueue(state);
        }
    }

    private static IEnumerable<TaxiEdge> Usable(IReadOnlyDictionary<int, TaxiNode> nodes, IEnumerable<TaxiEdge> edges,
        IEnumerable<TaxiRunway> runways) => edges.Where(edge => !edge.Runway && edge.Width >= 10
            && nodes.TryGetValue(edge.Start, out var from) && nodes.TryGetValue(edge.End, out var to)
            && !runways.Any(runway => A320TaxiRoute.IntersectsRunway(from.Position, to.Position, runway)))
        .SelectMany(edge => edge.End < 0 ? new[] { edge } : new[] { edge, edge with { Start = edge.End, End = edge.Start } });
}
