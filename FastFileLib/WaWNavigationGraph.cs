using System.Numerics;

namespace FastFileLib;

public sealed class WaWNavigationGraph
{
    internal WaWNavigationGraph(WaWNavigationNode[] nodes, WaWNavigationLayout? layout = null)
    {
        Nodes = Array.AsReadOnly(nodes);
        Layout = layout;
    }

    /// <summary>Nodes in serialized index order.</summary>
    public IReadOnlyList<WaWNavigationNode> Nodes { get; }
    internal WaWNavigationLayout? Layout { get; }
    public bool CanEditLinks => Layout.HasValue;
    public int HeaderOffset => Layout?.Header ?? -1;

    public bool HasReturnLink(int sourceIndex, WaWNavigationLink outgoing) =>
        (uint)outgoing.TargetIndex < Nodes.Count &&
        Nodes[outgoing.TargetIndex].Links.Any(link => !link.IsRemoved && link.TargetIndex == sourceIndex);
}

public sealed record WaWNavigationNode(Vector3 Origin, uint Type, IReadOnlyList<WaWNavigationLink> Links)
{
    public bool HasPosition => float.IsFinite(Origin.X) && float.IsFinite(Origin.Y) && float.IsFinite(Origin.Z);
}

public readonly record struct WaWNavigationLink(int TargetIndex, float Distance, bool IsNegotiation)
{
    public bool IsRemoved { get; init; }
    internal int Offset { get; init; }
}

internal readonly record struct WaWNavigationLayout(int Header, int Nodes, int LinksStart, int LinksEnd,
    int Visibility, int VisibleBytes, int VisibilityEnd);
