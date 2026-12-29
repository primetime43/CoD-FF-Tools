using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWPhysicsText(uint Pointer, string? Value);

public abstract record WaWPhysicsAsset(int Offset, WaWPhysicsText Name)
{
    public Platform NativePlatform { get; init; } = Platform.PS3;
}

public sealed record WaWPhysicsPreset(int Offset, WaWPhysicsText Name, int Type, float Mass, float Bounce,
    float Friction, float BulletForceScale, float ExplosiveForceScale, WaWPhysicsText SoundAliasPrefix,
    float PiecesSpreadFraction, float PiecesUpwardVelocity, uint FlagsWord, float GravityScale)
    : WaWPhysicsAsset(Offset, Name)
{
    public bool CanFloat => FlagsWord != 0;
}

public sealed record WaWPhysicsConstraints(int Offset, WaWPhysicsText Name, uint DeclaredCount,
    IReadOnlyList<WaWPhysicsConstraint> Slots) : WaWPhysicsAsset(Offset, Name);

public sealed record WaWPhysicsConstraint(int Offset, ushort TagId, int Type, WaWPhysicsEndpoint First,
    WaWPhysicsEndpoint Second, int MinimumHealth, int MaximumHealth, WaWModelMaterial Material)
{
    public Vector3 AttachmentOffset { get; init; }
    public Vector3 FirstPosition { get; init; }
    public Vector3 SecondPosition { get; init; }
    public Vector3 Direction { get; init; }
    public uint Flags { get; init; }
    public int Timeout { get; init; }
    public float Distance { get; init; }
    public float Damping { get; init; }
    public float Power { get; init; }
    public Vector3 Scale { get; init; }
    public float SpinScale { get; init; }
    public float MinimumAngle { get; init; }
    public float MaximumAngle { get; init; }
    public int Handle { get; init; }
    public int RopeIndex { get; init; }
}

public readonly record struct WaWPhysicsEndpoint(int Type, ushort TagId, WaWPhysicsText Name)
{
    public int TargetIndex { get; init; }
}
