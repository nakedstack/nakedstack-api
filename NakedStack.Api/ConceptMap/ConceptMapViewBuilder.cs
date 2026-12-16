using NakedStack.Contracts.ConceptMap;

namespace NakedStack.Api.ConceptMap;

/// <summary>Trasforma il payload persistito in una vista pronta al rendering: colori, dimensioni, posizioni e dati per il grafo.</summary>
public static class ConceptMapViewBuilder
{
    private static readonly Dictionary<string, string> GroupColors = new()
    {
        ["concetto"] = "#0069FF",
        ["tecnologia"] = "#00B069",
        ["vantaggio"] = "#7B61FF",
        ["svantaggio"] = "#FF3B30",
        ["correlato"] = "#FF6D00",
    };

    private const string DefaultColor = "#8895AD";
    private const string EdgeColor = "#E2E6ED";

    public static ConceptMapView Build(
        ConceptMapPayload payload,
        long? conceptMapId,
        int version,
        List<ConceptMapVersion> versions,
        bool cached,
        string layout = "radial")
    {
        var positions = payload.Positions is { Count: > 0 }
            ? payload.Positions
            : layout == "dagre"
                ? HierarchicalLayout.Compute(payload.Nodes, payload.Edges)
                : RadialLayout.Compute(payload.Nodes, payload.Edges);

        var edges = payload.Edges.Select((e, i) => new FlowEdge
        {
            Id = $"e-{e.Source}-{e.Target}-{i}",
            Source = e.Source,
            Target = e.Target,
            Data = new FlowEdgeData { Relation = e.Relation, EdgeColor = EdgeColor },
        }).ToList();

        // Per ogni nodo: archi antenati (BFS all'indietro) da evidenziare quando selezionato o in hover.
        var incoming = new Dictionary<string, List<FlowEdge>>();
        foreach (var edge in edges)
        {
            if (!incoming.TryGetValue(edge.Target, out var list)) incoming[edge.Target] = list = new List<FlowEdge>();
            list.Add(edge);
        }

        var nodes = payload.Nodes.Select(n =>
        {
            positions.TryGetValue(n.Id, out var pos);
            var color = GroupColors.TryGetValue(n.Group, out var c) ? c : DefaultColor;
            var connections = payload.Edges
                .Where(e => e.Source == n.Id || e.Target == n.Id)
                .Select(e =>
                {
                    var outgoing = e.Source == n.Id;
                    var otherId = outgoing ? e.Target : e.Source;
                    var other = payload.Nodes.FirstOrDefault(x => x.Id == otherId);
                    return new NodeConnection
                    {
                        OtherNodeId = otherId,
                        OtherNodeLabel = other?.Label ?? otherId,
                        Relation = e.Relation,
                        Direction = outgoing ? "outgoing" : "incoming",
                    };
                })
                .ToList();
            return new FlowNode
            {
                Id = n.Id,
                Position = new NodePosition { X = pos?.X ?? 0, Y = pos?.Y ?? 0 },
                Data = new FlowNodeData
                {
                    Label = n.Label,
                    Group = n.Group,
                    Description = n.Group,
                    Color = color,
                    TextColor = "#FFFFFF",
                    BorderColor = "#FFFFFF",
                    Connections = connections,
                },
            };
        }).ToList();

        // Per ogni arco: id dei nodi per cui va evidenziato (il nodo stesso e i suoi discendenti).
        var ancestorCache = payload.Nodes.ToDictionary(n => n.Id, n => TraceAncestorEdges(n.Id, incoming));
        foreach (var edge in edges)
        {
            edge.Data.HighlightForNodeIds = ancestorCache
                .Where(kv => kv.Value.Contains(edge.Id))
                .Select(kv => kv.Key)
                .ToList();
        }

        var legend = GroupColors.Select(kv => new LegendEntry { Group = kv.Key, Color = kv.Value }).ToList();

        return new ConceptMapView
        {
            Topic = payload.Topic,
            Nodes = nodes,
            Edges = edges,
            Legend = legend,
            ConceptMapId = conceptMapId,
            Version = version,
            Versions = versions,
            Cached = cached,
            Layout = layout,
        };
    }

    private static List<string> TraceAncestorEdges(string startId, Dictionary<string, List<FlowEdge>> incoming)
    {
        var edgeIds = new List<string>();
        var queue = new Queue<string>();
        var visited = new HashSet<string>();
        queue.Enqueue(startId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current)) continue;
            if (!incoming.TryGetValue(current, out var list)) continue;
            foreach (var edge in list)
            {
                if (!edgeIds.Contains(edge.Id)) edgeIds.Add(edge.Id);
                if (!visited.Contains(edge.Source)) queue.Enqueue(edge.Source);
            }
        }
        return edgeIds;
    }
}
