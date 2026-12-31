namespace FastFileLib.Iw4;

public sealed record VehicleDamage(int PlayerProtected, int Bullet, int ArmorPiercing, int Grenade,
    int Projectile, int Splash, int HeavyExplosive);
public sealed record VehicleTurret(ZonePointer<string> Name, float Left, float Right, float Up,
    float Down, float Speed, ZonePointer<string> SpinSound, ZonePointer<string> StopSound);
public sealed record TrophySystem(int Enabled, float Radius, float InactiveRadius, int Ammo,
    float ReloadTime, ushort[] Tags);
public sealed record VehicleAudio(ZonePointer<string>[] Engine, float Speed, ZonePointer<string> Startup,
    int StartupLength, ZonePointer<string>[] Running, int RampUpLength, ZonePointer<string> RampDown,
    int RampDownLength, ZonePointer<string> Soft, float SoftCompression, ZonePointer<string> Hard,
    float HardCompression, ZonePointer<string> Collision, float CollisionBlend,
    ZonePointer<string> SpeedSound, float SpeedBlend, ZonePointer<string> SurfacePrefix,
    ZonePointer<string>[] Surfaces, float SurfaceBlend, float SlideVolume, float SlideBlend, float AirPitch);

// Inferred 32-bit IW4 layout. Preserve unverified tuning sequences in field order.
public sealed class VehicleDef : BaseAsset
{
    private VehicleDef() : base(XAssetType.Vehicle) { }

    public required ZonePointer<string> Name { get; init; }
    public override string? GetDisplayName => Name.Result;
    public int VehicleType { get; init; }
    public int Health { get; init; }
    public float TopSpeed { get; init; }
    public float Acceleration { get; init; }
    public int QuadBarrel { get; init; }
    public float TextureScrollScale { get; init; }
    public required float[] BodyTuning { get; init; }
    public required VehicleDamage Damage { get; init; }
    public int PhysicsEnabled { get; init; }
    public required ZonePointer<string> PresetName { get; init; }
    public required ZonePointer<string> AccelerationGraph { get; init; }
    public required int[] Axles { get; init; }
    public required float[] PhysicsTuning { get; init; }
    public required float[] BoostAndSteering { get; init; }
    public int CameraLookEnabled { get; init; }
    public required float[] CameraTuning { get; init; }
    public required VehicleTurret TurretSettings { get; init; }
    public required TrophySystem Trophy { get; init; }
    public required VehicleAudio Audio { get; init; }
    public int IconWidth { get; init; }
    public int IconHeight { get; init; }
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
        int quad = c.ReadInt32();
        float scroll = c.ReadFloat(), speed = c.ReadFloat(), acceleration = c.ReadFloat();
        var body = Floats(ref c, 27);
        var damage = new VehicleDamage(c.ReadInt32(), c.ReadInt32(), c.ReadInt32(), c.ReadInt32(),
            c.ReadInt32(), c.ReadInt32(), c.ReadInt32());
        int enabled = c.ReadInt32();
        var preset = GenericReader.ReadStringPointer(ref c);
        var physics = c.ReadAssetAlias<PhysPreset>();
        c.ResolveInlinePointer(physics, (ref ZoneReadContext pc, ZonePointer<PhysPreset> p) =>
            p.SetResult(PhysicsReader.ReadPreset(ref pc)));
        var graph = GenericReader.ReadStringPointer(ref c);
        int[] axles = [c.ReadInt32(), c.ReadInt32(), c.ReadInt32()];
        var tuning = Floats(ref c, 38);
        var steering = Floats(ref c, 8);
        int camera = c.ReadInt32();
        var cameraTuning = Floats(ref c, 6);
        var turretName = GenericReader.ReadStringPointer(ref c);
        var turret = c.ReadAssetAlias<WeaponVariantDef>();
        c.ResolveInlinePointer(turret, (ref ZoneReadContext pc, ZonePointer<WeaponVariantDef> p) =>
            p.SetResult(WeaponReader.Read(ref pc)));
        var settings = new VehicleTurret(turretName, c.ReadFloat(), c.ReadFloat(), c.ReadFloat(),
            c.ReadFloat(), c.ReadFloat(), GenericReader.ReadStringPointer(ref c), GenericReader.ReadStringPointer(ref c));
        var trophy = new TrophySystem(c.ReadInt32(), c.ReadFloat(), c.ReadFloat(), c.ReadInt32(), c.ReadFloat(),
            [c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16(), c.ReadUInt16()]);
        var friendly = MaterialReader.ReadMaterialPointer(ref c);
        var enemy = MaterialReader.ReadMaterialPointer(ref c);
        int width = c.ReadInt32(), height = c.ReadInt32();
        var audio = new VehicleAudio(Sounds(ref c, 4), c.ReadFloat(), GenericReader.ReadStringPointer(ref c),
            c.ReadInt32(), Sounds(ref c, 4), c.ReadInt32(), GenericReader.ReadStringPointer(ref c), c.ReadInt32(),
            GenericReader.ReadStringPointer(ref c), c.ReadFloat(), GenericReader.ReadStringPointer(ref c), c.ReadFloat(),
            GenericReader.ReadStringPointer(ref c), c.ReadFloat(), GenericReader.ReadStringPointer(ref c), c.ReadFloat(),
            GenericReader.ReadStringPointer(ref c), Sounds(ref c, 31),
            c.ReadFloat(), c.ReadFloat(), c.ReadFloat(), c.ReadFloat());
        if (c.Position - start != 0x2D0) throw new InvalidDataException("Incorrect vehicle root length.");

        static float[] Floats(ref ZoneReadContext pc, int count)
        {
            var values = new float[count];
            for (int i = 0; i < count; i++) values[i] = pc.ReadFloat();
            return values;
        }

        static ZonePointer<string>[] Sounds(ref ZoneReadContext pc, int count)
        {
            var sounds = new ZonePointer<string>[count];
            for (int i = 0; i < count; i++) sounds[i] = GenericReader.ReadStringPointer(ref pc);
            return sounds;
        }

        return new VehicleDef
        {
            Offset = start, Name = name, VehicleType = type, Health = health, TopSpeed = speed,
            Acceleration = acceleration, UseHint = hint, Physics = physics, Turret = turret,
            QuadBarrel = quad, TextureScrollScale = scroll, BodyTuning = body, Damage = damage,
            PhysicsEnabled = enabled, PresetName = preset, AccelerationGraph = graph, Axles = axles,
            PhysicsTuning = tuning, BoostAndSteering = steering, CameraLookEnabled = camera,
            CameraTuning = cameraTuning, TurretSettings = settings, Trophy = trophy,
            FriendlyIcon = friendly, EnemyIcon = enemy, IconWidth = width, IconHeight = height, Audio = audio
        };
    }
}
