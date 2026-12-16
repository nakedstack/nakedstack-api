using NakedStack.Contracts.ConceptMap;

namespace NakedStack.Api.ConceptMap;

/// <summary>Trasforma il payload persistito in una vista pronta al rendering: colori, dimensioni e posizioni.</summary>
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

        var nodes = payload.Nodes.Select(n =>
        {
            positions.TryGetValue(n.Id, out var pos);
            return new PositionedNode
            {
                Id = n.Id,
                Label = n.Label,
                Group = n.Group,
                X = pos?.X ?? 0,
                Y = pos?.Y ?? 0,
                Width = LayoutConstants.NodeWidth,
                Height = LayoutConstants.NodeHeight,
                Color = GroupColors.TryGetValue(n.Group, out var color) ? color : DefaultColor,
            };
        }).ToList();

        var edges = payload.Edges.Select((e, i) => new PositionedEdge
        {
            Id = $"e-{e.Source}-{e.Target}-{i}",
            Source = e.Source,
            Target = e.Target,
            Relation = e.Relation,
            Color = EdgeColor,
        }).ToList();

        return new ConceptMapView
        {
            Topic = payload.Topic,
            Nodes = nodes,
            Edges = edges,
            ConceptMapId = conceptMapId,
            Version = version,
            Versions = versions,
            Cached = cached,
            Layout = layout,
        };
    }
}
