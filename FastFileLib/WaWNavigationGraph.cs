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
    public WaWNavigationData? Data { get; internal set; }
    internal WaWNavigationLayout? Layout { get; }
    public bool CanEditLinks => Layout.HasValue;
    public int HeaderOffset => Layout?.Header ?? -1;

    public bool HasReturnLink(int sourceIndex, WaWNavigationLink outgoing) =>
        (uint)outgoing.TargetIndex < Nodes.Count &&
        Nodes[outgoing.TargetIndex].Links.Any(link => !link.IsRemoved && link.TargetIndex == sourceIndex);
}

public sealed record WaWNavigationNode(Vector3 Origin, uint Type, IReadOnlyList<WaWNavigationLink> Links)
{
    public ushort SpawnFlags { get; init; }
    public ushort TargetName { get; init; }
    public ushort LinkName { get; init; }
    public ushort Noteworthy { get; init; }
    public ushort Target { get; init; }
    public ushort AnimationScript { get; init; }
    public int AnimationFunction { get; init; }
    public float Angle { get; init; }
    public Vector2 Forward { get; init; }
    public float Radius { get; init; }
    public float MinUseDistanceSquared { get; init; }
    public short OverlapFirst { get; init; }
    public short OverlapSecond { get; init; }
    public short ChainId { get; init; }
    public short ChainDepth { get; init; }
    public short ChainParent { get; init; }
    public ushort DeclaredLinks { get; init; }
    public WaWPathNodeState State { get; init; }
    public bool HasPosition => float.IsFinite(Origin.X) && float.IsFinite(Origin.Y) && float.IsFinite(Origin.Z);
}

public readonly record struct WaWNavigationLink(int TargetIndex, float Distance, bool IsNegotiation)
{
    public byte DisconnectCount { get; init; }
    public uint BadPlaceCounts { get; init; }
    public bool IsRemoved { get; init; }
    public int Offset { get; internal init; }
}

public readonly record struct WaWPathNodeState(uint Owner, int FreeTime, int ValidTime0, int ValidTime1,
    int ValidTime2, int PlayerSightTime, short LinkCount, short OverlapCount, short Turret, short UserCount,
    int SearchFrame, uint NextOpen, uint PreviousOpen, uint Parent, float Cost, float Heuristic, float CostFactor);

public sealed record WaWNavigationData(uint NodeCount, uint ChainNodeCount, IReadOnlyList<ushort> ChainForNode,
    IReadOnlyList<ushort> NodeForChain, uint VisibilityByteCount, ReadOnlyMemory<byte> Visibility,
    uint TreeCount, IReadOnlyList<WaWPathTreeNode> Tree);

/// <summary>Preorder within each root. A branch holds child pointers, a leaf holds a count and an array pointer.</summary>
public sealed record WaWPathTreeNode(int Offset, int RootIndex, int Axis, float Distance, uint First, uint Second,
    IReadOnlyList<ushort> NodeIndices)
{
    public int? LeftIndex { get; internal set; }
    public int? RightIndex { get; internal set; }
}

internal readonly record struct WaWNavigationLayout(int Header, int Nodes, int LinksStart, int LinksEnd,
    int Visibility, int VisibleBytes, int VisibilityEnd, bool LittleEndian = false);
