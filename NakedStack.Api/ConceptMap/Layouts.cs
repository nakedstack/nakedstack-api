using NakedStack.Contracts.ConceptMap;

namespace NakedStack.Api.ConceptMap;

/// <summary>Dimensioni e costanti di layout dei nodi.</summary>
public static class LayoutConstants
{
    public const double NodeWidth = 180;
    public const double NodeHeight = 72;
    public const double MinGap = 24;
    public const double DefaultRadius = 200;
    public const double DefaultClusterRadius = 140;
    public const double MinArcGap = 190;
    public const int CollisionIterations = 60;
    public const double CanvasWidth = 800;
    public const double CanvasHeight = 500;
}

/// <summary>Layout radiale a stella con cluster e risoluzione collisioni (porting di radial-layout.ts).</summary>
public static class RadialLayout
{
    private sealed class Pos
    {
        public double X;
        public double Y;
    }

    private readonly record struct Rect(double X, double Y, double W, double H);

    private static Rect ToRect(Pos p) => new(p.X, p.Y, LayoutConstants.NodeWidth, LayoutConstants.NodeHeight);

    private static bool Overlap(Rect a, Rect b)
    {
        const double gap = LayoutConstants.MinGap;
        return a.X < b.X + b.W + gap && a.X + a.W + gap > b.X
            && a.Y < b.Y + b.H + gap && a.Y + a.H + gap > b.Y;
    }

    private static Pos AngleToPos(double cx, double cy, double angle, double radius) => new()
    {
        X = cx + radius * Math.Cos(angle) - LayoutConstants.NodeWidth / 2,
        Y = cy + radius * Math.Sin(angle) - LayoutConstants.NodeHeight / 2,
    };

    public static Dictionary<string, NodePosition> Compute(
        IReadOnlyList<RawGraphNode> nodes,
        IReadOnlyList<RawGraphEdge> edges,
        double width = LayoutConstants.CanvasWidth,
        double height = LayoutConstants.CanvasHeight,
        double baseRadius = LayoutConstants.DefaultRadius,
        double baseClusterRadius = LayoutConstants.DefaultClusterRadius)
    {
        var result = new Dictionary<string, NodePosition>();
        if (nodes.Count == 0) return result;

        var cx = width / 2;
        var cy = height / 2;
        if (nodes.Count == 1)
        {
            result[nodes[0].Id] = new NodePosition { X = cx, Y = cy };
            return result;
        }

        // 1. Nodo centrale: grado massimo.
        var degree = nodes.ToDictionary(n => n.Id, _ => 0);
        foreach (var e in edges)
        {
            if (degree.ContainsKey(e.Source)) degree[e.Source]++;
            if (degree.ContainsKey(e.Target)) degree[e.Target]++;
        }
        var centerId = nodes[0].Id;
        var maxDeg = 0;
        foreach (var (id, deg) in degree)
        {
            if (deg > maxDeg) { maxDeg = deg; centerId = id; }
        }

        // 2. Adjacency.
        var adjacency = nodes.ToDictionary(n => n.Id, _ => new List<string>());
        foreach (var e in edges)
        {
            if (adjacency.TryGetValue(e.Source, out var s)) s.Add(e.Target);
            if (adjacency.TryGetValue(e.Target, out var t)) t.Add(e.Source);
        }

        // 3. Classificazione primo livello / sotto-nodi.
        var firstLevel = new HashSet<string>(adjacency[centerId]);
        var subNodes = nodes.Where(n => n.Id != centerId && !firstLevel.Contains(n.Id)).Select(n => n.Id).ToList();

        // 4. Associa ogni sotto-nodo al genitore di primo livello.
        var parentMap = new Dictionary<string, string>();
        foreach (var snId in subNodes)
        {
            var neighbors = adjacency[snId];
            foreach (var nb in neighbors)
            {
                if (firstLevel.Contains(nb)) { parentMap[snId] = nb; break; }
            }
            if (!parentMap.ContainsKey(snId))
            {
                foreach (var nb in neighbors)
                {
                    if (parentMap.TryGetValue(nb, out var gp)) { parentMap[snId] = gp; break; }
                }
            }
        }

        // 5. Raggio dinamico.
        var flArray = firstLevel.ToList();
        var flCount = flArray.Count;
        var dynamicRadius = flCount > 0
            ? Math.Max(baseRadius, flCount * LayoutConstants.MinArcGap / (2 * Math.PI))
            : baseRadius;

        // 6. Centro e primo livello.
        var positions = new Dictionary<string, Pos>
        {
            [centerId] = new() { X = cx - LayoutConstants.NodeWidth / 2, Y = cy - LayoutConstants.NodeHeight / 2 },
        };
        var flAngles = new Dictionary<string, double>();
        for (var i = 0; i < flCount; i++)
        {
            var angle = 2 * Math.PI * i / flCount - Math.PI / 2;
            flAngles[flArray[i]] = angle;
            positions[flArray[i]] = new Pos
            {
                X = cx + dynamicRadius * Math.Cos(angle) - LayoutConstants.NodeWidth / 2,
                Y = cy + dynamicRadius * Math.Sin(angle) - LayoutConstants.NodeHeight / 2,
            };
        }

        // 7. Cluster dei sotto-nodi.
        var clusters = new Dictionary<string, List<string>>();
        foreach (var (snId, parentId) in parentMap)
        {
            if (!clusters.TryGetValue(parentId, out var list)) clusters[parentId] = list = new List<string>();
            list.Add(snId);
        }

        var usedRects = positions.Values.Select(ToRect).ToList();
        var clusterDistances = new[]
        {
            baseClusterRadius + 40, baseClusterRadius + 20, baseClusterRadius,
            baseClusterRadius - 20, baseClusterRadius - 40,
        };

        foreach (var (parentId, children) in clusters)
        {
            if (!positions.TryGetValue(parentId, out var parentPos)) continue;
            var parentAngle = flAngles.TryGetValue(parentId, out var a) ? a : 0;
            var pcx = parentPos.X + LayoutConstants.NodeWidth / 2;
            var pcy = parentPos.Y + LayoutConstants.NodeHeight / 2;
            var childCount = children.Count;

            for (var childIdx = 0; childIdx < childCount; childIdx++)
            {
                var childId = children[childIdx];
                var placed = false;

                foreach (var cr in clusterDistances)
                {
                    var candidates = new List<Pos>();
                    if (childCount == 1)
                    {
                        candidates.Add(AngleToPos(pcx, pcy, parentAngle, cr));
                        candidates.Add(AngleToPos(pcx, pcy, parentAngle - 0.3, cr));
                        candidates.Add(AngleToPos(pcx, pcy, parentAngle + 0.3, cr));
                    }
                    else
                    {
                        var spread = Math.Min(Math.PI / 3, childCount * 0.35);
                        var start = parentAngle - spread / 2;
                        var step = spread / (childCount - 1);
                        var primaryAngle = start + step * childIdx;
                        candidates.Add(AngleToPos(pcx, pcy, primaryAngle, cr));
                        candidates.Add(AngleToPos(pcx, pcy, primaryAngle - 0.2, cr));
                        candidates.Add(AngleToPos(pcx, pcy, primaryAngle + 0.2, cr));
                    }

                    foreach (var cand in candidates)
                    {
                        var rect = ToRect(cand);
                        if (usedRects.Any(r => Overlap(rect, r))) continue;
                        positions[childId] = cand;
                        usedRects.Add(rect);
                        placed = true;
                        break;
                    }
                    if (placed) break;
                }

                if (!placed)
                {
                    var fallback = AngleToPos(pcx, pcy, parentAngle + childIdx * 0.5, baseClusterRadius);
                    positions[childId] = fallback;
                    usedRects.Add(ToRect(fallback));
                }
            }
        }

        // 8. Nodi orfani: posizione deterministica attorno al centro.
        var orphanIndex = 0;
        foreach (var n in nodes)
        {
            if (positions.ContainsKey(n.Id)) continue;
            var angle = 2 * Math.PI * orphanIndex / Math.Max(1, nodes.Count - positions.Count);
            positions[n.Id] = new Pos
            {
                X = cx + dynamicRadius * 1.2 * Math.Cos(angle) - LayoutConstants.NodeWidth / 2,
                Y = cy + dynamicRadius * 1.2 * Math.Sin(angle) - LayoutConstants.NodeHeight / 2,
            };
            orphanIndex++;
        }

        // 9. Risoluzione collisioni.
        ResolveOverlaps(positions, centerId);

        foreach (var (id, pos) in positions)
        {
            result[id] = new NodePosition { X = Math.Round(pos.X, 2), Y = Math.Round(pos.Y, 2) };
        }
        return result;
    }

    private static void ResolveOverlaps(Dictionary<string, Pos> positions, string centerId)
    {
        var ids = positions.Keys.ToList();
        if (ids.Count <= 1) return;

        for (var iter = 0; iter < LayoutConstants.CollisionIterations; iter++)
        {
            var moved = false;
            for (var i = 0; i < ids.Count; i++)
            {
                for (var j = i + 1; j < ids.Count; j++)
                {
                    var idA = ids[i];
                    var idB = ids[j];
                    var a = positions[idA];
                    var b = positions[idB];
                    if (!Overlap(ToRect(a), ToRect(b))) continue;

                    moved = true;
                    var dx = (a.X + LayoutConstants.NodeWidth / 2) - (b.X + LayoutConstants.NodeWidth / 2);
                    var dy = (a.Y + LayoutConstants.NodeHeight / 2) - (b.Y + LayoutConstants.NodeHeight / 2);
                    var dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < 1e-9) dist = 1;
                    dx /= dist;
                    dy /= dist;

                    var force = 3 * (1 - (double)iter / LayoutConstants.CollisionIterations);
                    if (idA != centerId) { a.X += dx * force; a.Y += dy * force; }
                    if (idB != centerId) { b.X -= dx * force; b.Y -= dy * force; }
                }
            }
            if (!moved) break;
        }
    }
}

/// <summary>Layout gerarchico a livelli (porting semplificato di dagre-layout.ts).</summary>
public static class HierarchicalLayout
{
    public static Dictionary<string, NodePosition> Compute(
        IReadOnlyList<RawGraphNode> nodes,
        IReadOnlyList<RawGraphEdge> edges,
        double nodeSep = 50,
        double rankSep = 80)
    {
        var result = new Dictionary<string, NodePosition>();
        if (nodes.Count == 0) return result;

        var ids = nodes.Select(n => n.Id).ToHashSet();
        var incoming = nodes.ToDictionary(n => n.Id, _ => new List<string>());
        foreach (var e in edges)
        {
            if (ids.Contains(e.Source) && ids.Contains(e.Target)) incoming[e.Target].Add(e.Source);
        }

        // Assegna i rank con BFS dai nodi senza predecessori.
        var rank = new Dictionary<string, int>();
        var queue = new Queue<string>(nodes.Where(n => incoming[n.Id].Count == 0).Select(n => n.Id));
        foreach (var id in queue) rank[id] = 0;
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var e in edges.Where(e => e.Source == current && ids.Contains(e.Target)))
            {
                var nextRank = rank[current] + 1;
                if (!rank.TryGetValue(e.Target, out var existing) || nextRank > existing)
                {
                    rank[e.Target] = nextRank;
                    queue.Enqueue(e.Target);
                }
            }
        }
        foreach (var n in nodes) rank.TryAdd(n.Id, 0);

        var levels = nodes.GroupBy(n => rank[n.Id]).OrderBy(g => g.Key).ToList();
        var maxPerLevel = levels.Max(g => g.Count());
        var totalWidth = maxPerLevel * (LayoutConstants.NodeWidth + nodeSep);
        var y = 40.0;
        foreach (var level in levels)
        {
            var items = level.ToList();
            var levelWidth = items.Count * (LayoutConstants.NodeWidth + nodeSep) - nodeSep;
            var x = (totalWidth - levelWidth) / 2;
            foreach (var node in items)
            {
                result[node.Id] = new NodePosition { X = Math.Round(x, 2), Y = Math.Round(y, 2) };
                x += LayoutConstants.NodeWidth + nodeSep;
            }
            y += LayoutConstants.NodeHeight + rankSep;
        }
        return result;
    }
}
