namespace Msfs2024Ai.Copilot.FullFlight;

internal sealed record PushbackLane(TaxiPosition Center, TaxiPosition AwayFromStand, double Heading)
{
    // Taxi clearance comes later. Estimate the exit direction from the shortest
    // connected path to a departure hold, without routing through a runway.
    public static PushbackLane? Find(TaxiPosition stand, double heading, string runwayName,
        IReadOnlyDictionary<int, TaxiNode> nodes, TaxiEdge[] edges, TaxiRunway[] runways)
    {
        var runway = runways.FirstOrDefault(r => r.Primary == runwayName || r.Secondary == runwayName);
        if (!(runway.Length > 0)) return null;
        var threshold = runway.Threshold(runwayName);
        var reverse = TaxiPosition.Direction(heading + 180);
        var usable = edges.Where(e => !e.Runway && e.Width >= 10 && nodes.ContainsKey(e.Start)
            && nodes.ContainsKey(e.End) && e.Start != e.End
            && !runways.Any(r => A320TaxiRoute.IntersectsRunway(nodes[e.Start].Position, nodes[e.End].Position, r)))
            .ToArray();
        var links = usable.SelectMany(e => new[] { (From: e.Start, To: e.End), (From: e.End, To: e.Start) })
            .ToLookup(pair => pair.From, pair => pair.To);
        var queue = new SortedSet<(double Cost, int Id)>();
        foreach (var pair in nodes)
        {
            var point = pair.Value.Position;
            if (pair.Value.HoldShort && runway.IsDepartureHold(point, runwayName))

                queue.Add(((point - threshold).Length, pair.Key));
        }

        var costs = new Dictionary<int, double>();
        while (queue.Count > 0)
        {
            var current = queue.Min;
            queue.Remove(current);
            if (costs.ContainsKey(current.Id)) continue;
            costs[current.Id] = current.Cost;
            foreach (var next in links[current.Id])
                if (!costs.ContainsKey(next))
                    queue.Add((current.Cost + (nodes[next].Position - nodes[current.Id].Position).Length, next));
        }

        PushbackLane? best = null;
        double bestScore = double.PositiveInfinity;
        foreach (var edge in usable)
        {
            if (!costs.TryGetValue(edge.Start, out var from) || !costs.TryGetValue(edge.End, out var to)) continue;
            var start = nodes[edge.Start].Position;
            var delta = nodes[edge.End].Position - start;
            if (delta.Length < 1) continue;
            var axis = delta * (1 / delta.Length);
            var normal = new TaxiPosition(-axis.North, axis.East);
            if (normal.Dot(reverse) < 0) normal = normal * -1;
            var crossing = normal.Dot(reverse);
            if (crossing < 0.8) continue;
            var distance = (start - stand).Dot(normal) / crossing;
            if (!(distance >= 25 && distance <= 98)) continue;
            var center = stand + reverse * distance;
            var along = (center - start).Dot(axis);
            if (along < -0.5 || along > delta.Length + 0.5
                || runways.Any(r => A320TaxiRoute.IntersectsRunway(stand, center, r))) continue;
            var towardStart = from + along;
            var towardEnd = to + delta.Length - along;
            // Prefer a broad through lane over a short curved stand connector.
            var score = distance + (1 - crossing) * 55 + (edge.Width < 18 ? 15 : 0)
                + (edge.Name.Length == 0 ? 8 : 0) + (delta.Length < 8 ? 8 : 0);
            if (score >= bestScore) continue;
            bestScore = score;
            // At a junction the shortest path from one endpoint may run
            // through the other. Resolve that tie toward decreasing cost.
            var useStart = Math.Abs(towardStart - towardEnd) <= 1 ? from < to : towardStart < towardEnd;
            best = new PushbackLane(center, normal, (useStart ? axis * -1 : axis).Bearing);
        }
        return best;
    }
}
