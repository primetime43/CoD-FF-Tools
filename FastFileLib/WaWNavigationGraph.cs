using System.Numerics;

namespace FastFileLib;

public sealed class WaWNavigationGraph
{
    internal WaWNavigationGraph(WaWNavigationNode[] nodes) => Nodes = Array.AsReadOnly(nodes);

    /// <summary>Nodes in serialized index order.</summary>
    public IReadOnlyList<WaWNavigationNode> Nodes { get; }

    public bool HasReturnLink(int sourceIndex, WaWNavigationLink outgoing) =>
        (uint)outgoing.TargetIndex < Nodes.Count &&
        Nodes[outgoing.TargetIndex].Links.Any(link => link.TargetIndex == sourceIndex);
}

public sealed record WaWNavigationNode(Vector3 Origin, uint Type, IReadOnlyList<WaWNavigationLink> Links)
{
    public bool HasPosition => float.IsFinite(Origin.X) && float.IsFinite(Origin.Y) && float.IsFinite(Origin.Z);
}

public readonly record struct WaWNavigationLink(int TargetIndex, float Distance, bool IsNegotiation);
