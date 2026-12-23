namespace FastFileLib;

public readonly record struct WaWPhysicsText(uint Pointer, string? Value);

public abstract record WaWPhysicsAsset(int Offset, WaWPhysicsText Name);

public sealed record WaWPhysicsPreset(int Offset, WaWPhysicsText Name, int Type, float Mass, float Bounce,
    float Friction, float BulletForceScale, float ExplosiveForceScale, WaWPhysicsText SoundAliasPrefix,
    float PiecesSpreadFraction, float PiecesUpwardVelocity, uint FlagsWord, float GravityScale)
    : WaWPhysicsAsset(Offset, Name);

public sealed record WaWPhysicsConstraints(int Offset, WaWPhysicsText Name, uint DeclaredCount,
    IReadOnlyList<WaWPhysicsConstraint> Slots) : WaWPhysicsAsset(Offset, Name);

public sealed record WaWPhysicsConstraint(int Offset, ushort TagId, int Type, WaWPhysicsEndpoint First,
    WaWPhysicsEndpoint Second, int MinimumHealth, int MaximumHealth, WaWModelMaterial Material);

public readonly record struct WaWPhysicsEndpoint(int Type, ushort TagId, WaWPhysicsText Name);
