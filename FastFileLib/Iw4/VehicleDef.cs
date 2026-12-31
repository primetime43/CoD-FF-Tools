namespace FastFileLib.Iw4;

// Inferred 32-bit IW4 layout. Only fields with known offsets participate in the walk.
public sealed class VehicleDef : BaseAsset
{
    private VehicleDef() : base(XAssetType.Vehicle) { }

    public required ZonePointer<string> Name { get; init; }
    public override string? GetDisplayName => Name.Result;
    public int VehicleType { get; init; }
    public int Health { get; init; }
    public float TopSpeed { get; init; }
    public float Acceleration { get; init; }
    public required ZonePointer<string> UseHint { get; init; }
    public required ZonePointer<PhysPreset> Physics { get; init; }
    public required ZonePointer<WeaponVariantDef> Turret { get; init; }
    public required ZonePointer<Material> FriendlyIcon { get; init; }
    public required ZonePointer<Material> EnemyIcon { get; init; }

    internal static VehicleDef Read(ref ZoneReadContext c)
    {
        int start = c.Position;
        var name = GenericReader.ReadStringPointer(ref c);
        int type = c.ReadInt32();
        if (type is < 0 or > 6 || name.Kind == PointerKind.Null)
            throw new InvalidDataException($"Invalid vehicle header at 0x{start:X}.");
        var hint = GenericReader.ReadStringPointer(ref c);
        int health = c.ReadInt32();
        c.Skip(8);
        float speed = c.ReadFloat(), acceleration = c.ReadFloat();
        c.Skip(0xAC - 0x20);
        GenericReader.ReadStringPointer(ref c); // physics preset name
        var physics = c.ReadAssetAlias<PhysPreset>();
        c.ResolveInlinePointer(physics, (ref ZoneReadContext pc, ZonePointer<PhysPreset> p) =>
            p.SetResult(PhysicsReader.ReadPreset(ref pc)));
        GenericReader.ReadStringPointer(ref c); // acceleration graph
        c.Skip(0x198 - 0xB8);
        GenericReader.ReadStringPointer(ref c); // turret name
        var turret = c.ReadAssetAlias<WeaponVariantDef>();
        c.ResolveInlinePointer(turret, (ref ZoneReadContext pc, ZonePointer<WeaponVariantDef> p) =>
            p.SetResult(WeaponReader.Read(ref pc)));
        c.Skip(0x14);
        GenericReader.ReadStringPointer(ref c);
        GenericReader.ReadStringPointer(ref c);
        c.Skip(0x1C);
        var friendly = MaterialReader.ReadMaterialPointer(ref c);
        var enemy = MaterialReader.ReadMaterialPointer(ref c);
        // PS3 sound names use the same XString representation as the weapon sound fields.
        foreach (int field in new[] { 0x1E8, 0x1EC, 0x1F0, 0x1F4, 0x1FC, 0x204, 0x208, 0x20C,
                                      0x210, 0x218, 0x220, 0x228, 0x230, 0x238, 0x240 })
        {
            c.Skip(start + field - c.Position);
            GenericReader.ReadStringPointer(ref c);
        }
        for (int i = 0; i < 31; i++) GenericReader.ReadStringPointer(ref c);
        c.Skip(16);
        return new VehicleDef
        {
            Offset = start, Name = name, VehicleType = type, Health = health, TopSpeed = speed,
            Acceleration = acceleration, UseHint = hint, Physics = physics, Turret = turret,
            FriendlyIcon = friendly, EnemyIcon = enemy
        };
    }
}
