using System.Buffers.Binary;
using System.Globalization;
using FastFileLib.GameDefinitions;
using static FastFileLib.WaWWeaponKind;

namespace FastFileLib;

public enum WaWWeaponKind
{
    Count, Signed, Milliseconds, Float, Flag, Choice,
    Reference, ScriptId, Identifier, Derived, Raw
}

/// <summary>A fixed field relative to the start of a WaW WeaponDef.</summary>
public sealed record WaWWeaponField(int Offset, string Group, string Name, WaWWeaponKind Kind,
    IReadOnlyList<string>? Options = null)
{
    public int Size => Kind == WaWWeaponKind.ScriptId ? 2 : 4;
    public bool Editable => Kind is WaWWeaponKind.Count or WaWWeaponKind.Signed or WaWWeaponKind.Milliseconds
        or WaWWeaponKind.Float or WaWWeaponKind.Flag or WaWWeaponKind.Choice;

    public int ReadBits(ReadOnlySpan<byte> header, bool littleEndian = false)
    {
        var bytes = header[Offset..];
        if (Size == 2)
            return littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
        return littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(bytes) : BinaryPrimitives.ReadInt32BigEndian(bytes);
    }

    // These Wii flags use the first byte of the slot. The Xbox samples only
    // contain zero at these offsets, so their true representation is unknown.
    private bool ByteFlag => Kind == Flag && Offset is 0x5F0 or 0x5F4 or 0x62C;

    internal bool SupportsFixed(Platform platform) =>
        Editable && platform is Platform.PC or Platform.Wii or Platform.Xbox360 &&
        !(platform == Platform.Xbox360 && ByteFlag);

    private int OptionBits(int index, Platform platform) =>
        platform == Platform.Wii && ByteFlag ? index << 24 : index;

    private int OptionIndex(int bits, Platform platform)
    {
        if (platform != Platform.Wii || !ByteFlag) return bits;
        return (bits & 0xFFFFFF) == 0 ? bits >>> 24 : -1;
    }

    public bool CanEditFixed(Platform platform, int bits) => SupportsFixed(platform) && Kind switch
    {
        Flag or Choice => (uint)OptionIndex(bits, platform) < Options!.Count,
        Float => float.IsFinite(BitConverter.Int32BitsToSingle(bits)),
        Signed => true,
        _ => bits >= 0
    };

    public string Format(int bits) => Format(bits, Platform.PS3);

    public string Format(int bits, Platform platform)
    {
        if (Options != null)
        {
            int index = OptionIndex(bits, platform);
            if ((uint)index < Options.Count) return Options[index];
        }
        return Kind switch
        {
            WaWWeaponKind.Float or WaWWeaponKind.Derived =>
                BitConverter.Int32BitsToSingle(bits).ToString("R", CultureInfo.InvariantCulture),
            WaWWeaponKind.Raw => $"0x{bits:X8}",
            WaWWeaponKind.Reference => bits switch
            {
                0 => "None", -1 => "Inline", -2 => "Inline with alias", _ => $"Packed 0x{bits:X8}"
            },
            _ => bits.ToString(CultureInfo.InvariantCulture)
        };
    }

    public bool TryEncode(string value, out int bits) => TryEncode(value, Platform.PS3, out bits);

    public bool TryEncode(string value, Platform platform, out int bits)
    {
        bits = 0;
        if (!Editable || platform != Platform.PS3 && !SupportsFixed(platform)) return false;
        if (Options != null)
        {
            for (int i = 0; i < Options.Count; i++)
                if (Options[i].Equals(value, StringComparison.OrdinalIgnoreCase))
                {
                    bits = OptionBits(i, platform);
                    return true;
                }
            return false;
        }
        if (Kind == WaWWeaponKind.Float)
        {
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number)
                || !float.IsFinite(number)) return false;
            bits = BitConverter.SingleToInt32Bits(number);
            return true;
        }
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out bits)
            && (Kind == WaWWeaponKind.Signed || bits >= 0);
    }
}

public static class WaWWeaponDefinition
{
    public const int HeaderSize = 0x9AC, WiiHeaderSize = 0xAE0;

    public const int AnimationCount = 35;
    public const int StartingAmmo = 0x3EC, MaxAmmo = 0x404, ClipSize = 0x408;
    public const int Damage = 0x420, MeleeDamage = 0x430, FireTime = 0x448, MinDamage = 0x914;
    public const int Impact = 0x150;

    // The fixed layouts share the T4 scalar prefix. Pointers, lengths, script
    // IDs, derived words and the additional Wii tail are outside this contract.
    /// <summary>True for scalar slots on at least one fixed platform. Use the platform overload for permissions.</summary>
    public static bool SupportsFixedField(int offset) =>
        ByOffset.TryGetValue(offset, out var field) && field.Editable;

    public static bool SupportsFixedField(int offset, Platform platform) =>
        ByOffset.TryGetValue(offset, out var field) && field.SupportsFixed(platform);

    public static string DisplayLabel(WaWAssetRange range) => !string.IsNullOrWhiteSpace(range.Name)
        ? range.Name : range.UnresolvedNamePointer is { } pointer
            ? $"Unresolved name 0x{pointer:X8}" : $"Weapon at 0x{range.StartOffset:X}";

    public static bool IsLocal(string? name) => !string.IsNullOrWhiteSpace(name) && !name.StartsWith(',');

    internal static void WriteFixed(Span<byte> header, int offset, int bits, Platform platform)
    {
        bool pc = platform == Platform.PC;
        if (!ByOffset.TryGetValue(offset, out var field) || offset > header.Length - 4 ||
            !field.CanEditFixed(platform, bits) || !field.CanEditFixed(platform, field.ReadBits(header, pc)))
            throw new InvalidDataException($"Invalid or read-only {platform} weapon field at +0x{offset:X}.");
        if (pc) BinaryPrimitives.WriteInt32LittleEndian(header[offset..], bits);
        else BinaryPrimitives.WriteInt32BigEndian(header[offset..], bits);
    }

    // Only update the live editor buffer here. The fixed-layout saver rechecks
    // the pool slot and the allowed fields against a fresh walk before committing.
    public static bool ApplyFixed(byte[] zone, WaWAssetRange range, IReadOnlyDictionary<int, string> changes,
        WaWWeaponTableEditor? tables = null, IReadOnlyList<WaWAssetRange>? ranges = null)
    {
        if (tables != null && tables.Modified.Any(f => !f.Numeric))
        {
            WaWFixedWeaponLinkEdit.Apply(zone, range, changes, tables, out _);
            return true;
        }
        return ApplyFixedNumbers(zone, range, changes, tables, ranges);
    }

    internal static bool ApplyFixedNumbers(byte[] zone, WaWAssetRange range, IReadOnlyDictionary<int, string> changes,
        WaWWeaponTableEditor? tables, IReadOnlyList<WaWAssetRange>? ranges)
    {
        if (range.WeaponPlatform == Platform.PS3 || range.WeaponPreview == null || !IsLocal(range.Name))
            throw new InvalidDataException("A verified local Xbox 360, PC or Wii weapon is required.");
        var original = Header(zone, range);
        byte[] staged = original.ToArray();
        foreach (var (offset, value) in changes)
        {
            if (!ByOffset.TryGetValue(offset, out var field) || !field.TryEncode(value, range.WeaponPlatform, out int bits))
                throw new InvalidDataException($"Invalid or read-only weapon field at +0x{offset:X}.");
            WriteFixed(staged, offset, bits, range.WeaponPlatform);
        }
        bool headerChanged = !original.SequenceEqual(staged);
        if (tables is { Count: > 0 })
            WaWFixedWeaponTableEdit.Check(zone, range.WeaponPlatform, ranges, tables.FixedEdits(range), false);
        else if (!headerChanged) return false;
        if (headerChanged) staged.CopyTo(zone, range.StartOffset);
        return true;
    }

    public static IReadOnlyList<WaWWeaponField> Fields { get; } = BuildFields();
    private static readonly Dictionary<int, WaWWeaponField> ByOffset = Fields.ToDictionary(f => f.Offset);
    public static WaWWeaponField Field(int offset) => ByOffset[offset];

    public static bool CanEdit(WaWAssetRange range) =>
        !range.IsXbox360 && range.TypeId == (uint)CoD5AssetTypePS3.weapon && range.WeaponPreview != null &&
        !string.IsNullOrEmpty(range.Name) && !range.Name.StartsWith(',');

    public static ReadOnlySpan<byte> Header(ReadOnlySpan<byte> zone, WaWAssetRange range)
    {
        uint type = range.WeaponPlatform switch
        {
            Platform.PC or Platform.Wii => (uint)CoD5AssetTypePC.weapon,
            Platform.Xbox360 => (uint)CoD5AssetTypeXbox360.weapon,
            _ => (uint)CoD5AssetTypePS3.weapon
        };
        int size = range.WeaponPlatform == Platform.Wii ? WiiHeaderSize : HeaderSize;
        if (range.TypeId != type || range.StartOffset < 0 || range.EndOffset > zone.Length ||
            range.EndOffset - (long)range.StartOffset < size)
            throw new InvalidDataException($"Invalid WaW {range.WeaponPlatform} weapon range at 0x{range.StartOffset:X}.");
        return zone.Slice(range.StartOffset, size);
    }

    // Validate the entire batch before touching the caller's zone. No alignment adjustment,
    // pointer rewrites or re-encoding of untouched floats.
    public static bool Apply(byte[] zone, WaWAssetRange range, IReadOnlyDictionary<int, string> changes)
    {
        var header = Header(zone, range);
        if (!CanEdit(range))
            throw new InvalidDataException("A verified local weapon definition is required.");
        var writes = new List<(int Offset, int Bits)>();
        foreach (var (offset, value) in changes)
        {
            if (!ByOffset.TryGetValue(offset, out var field) || !field.TryEncode(value, out int bits))
                throw new InvalidDataException($"Invalid or read-only weapon field at +0x{offset:X}.");
            if (field.ReadBits(header) != bits)
                writes.Add((offset, bits));
        }
        foreach (var (offset, bits) in writes)
            BinaryPrimitives.WriteInt32BigEndian(zone.AsSpan(range.StartOffset + offset), bits);
        return writes.Count != 0;
    }

    private static IReadOnlyList<WaWWeaponField> BuildFields()
    {
        var fields = new List<WaWWeaponField>();
        IReadOnlyList<string> flags = Array.AsReadOnly(new[] { "No", "Yes" });

        void Add(int offset, string group, WaWWeaponKind kind, params string[] names)
        {
            foreach (string name in names)
            {
                var field = new WaWWeaponField(offset, group, name, kind, kind == WaWWeaponKind.Flag ? flags : null);
                fields.Add(field);
                offset += field.Size;
            }
        }

        void Options(int offset, string group, string name, params string[] options) =>
            fields.Add(new(offset, group, name, WaWWeaponKind.Choice, Array.AsReadOnly(options)));

        void Choice(int offset, string name, params string[] options) =>
            Options(offset, "Classification", name, options);

        void IconRatio(int offset, string name) => Options(offset, "HUD", name, "1:1", "2:1", "4:1");

        static string[] Slots(string name, int count) =>
            Enumerable.Range(0, count).Select(i => $"{name} [{i}]").ToArray();

        Add(0x000, "Identity", Reference, "Internal name", "Display name", "Overlay name");

        Add(0x00C, "Models", Reference, Slots("View model", 16));
        Add(0x04C, "Models", Reference, "Hand model");

        Add(0x050, "Animations", Reference, "Root", "Idle", "Empty idle", "Fire", "Hold fire", "Last shot",
            "Rechamber", "Melee", "Melee charge", "Reload", "Empty reload", "Reload start", "Reload end", "Raise",
            "First raise", "Drop", "Alternate raise", "Alternate drop", "Quick raise", "Quick drop", "Empty raise",
            "Empty drop", "Sprint in", "Sprint loop", "Sprint out", "Deploy", "Breakdown", "Detonate",
            "Night vision on", "Night vision off", "ADS fire", "ADS last shot", "ADS rechamber", "ADS up", "ADS down");

        Add(0x0DC, "Identity", Reference, "Mode name");

        Add(0x0E0, "Script strings", ScriptId, Slots("Hide tags", 8));
        Add(0x0F0, "Script strings", ScriptId, Slots("Notetrack sound map keys", 20));
        Add(0x118, "Script strings", ScriptId, Slots("Notetrack sound map values", 20));

        Add(0x140, "Classification", Identifier, "Player animation type");
        Choice(0x144, "Weapon type", "Bullet", "Grenade", "Projectile", "Binoculars", "Gas", "Bomb", "Mine");
        Choice(0x148, "Weapon class", "Rifle", "MG", "SMG", "Spread", "Pistol", "Grenade", "Rocket launcher",
            "Turret", "Non-player", "Gas", "Item");
        Choice(0x14C, "Penetration", "None", "Small", "Medium", "Large");
        Choice(Impact, "Impact", "None", "Small bullet", "Large bullet", "Armor-piercing bullet", "Shotgun",
            "Grenade bounce", "Grenade explosion", "Rifle grenade", "Rocket explosion", "Projectile dud",
            "Mortar shell", "Tank shell");
        Choice(0x154, "Inventory", "Primary", "Offhand", "Item", "Alternate mode");
        Choice(0x158, "Fire mode", "Full auto", "Single shot", "2-round burst", "3-round burst", "4-round burst");
        Choice(0x15C, "Clip type", "Bottom", "Top", "Left", "DP28", "PTRS", "LMG");

        Add(0x160, "Heat", Flag, "Overheat weapon");
        Add(0x164, "Heat", Float, "Overheat rate", "Cooldown rate", "Overheat end val");
        Add(0x170, "Heat", Flag, "Cool while firing");

        Choice(0x174, "Offhand class", "None", "Frag grenade", "Smoke grenade", "Flash grenade");
        Choice(0x178, "Stance", "Standing", "Crouching", "Prone");

        Add(0x17C, "Effects", Reference, "View flash effect", "World flash effect");

        Add(0x184, "Sounds", Reference, "Pickup sound", "Pickup sound player", "Ammo pickup sound",
            "Ammo pickup sound player", "Projectile sound");
        Add(0x198, "Sounds", Reference, "Pullback sound", "Pullback sound player", "Fire sound", "Fire sound player",
            "Fire loop sound");
        Add(0x1AC, "Sounds", Reference, "Fire loop sound player", "Fire stop sound", "Fire stop sound player",
            "Fire last sound", "Fire last sound player");
        Add(0x1C0, "Sounds", Reference, "Empty fire sound", "Empty fire sound player", "Crack sound", "Whizby sound",
            "Melee swipe sound");
        Add(0x1D4, "Sounds", Reference, "Melee swipe sound player", "Melee hit sound", "Melee miss sound",
            "Rechamber sound", "Rechamber sound player");
        Add(0x1E8, "Sounds", Reference, "Reload sound", "Reload sound player", "Reload empty sound",
            "Reload empty sound player", "Reload start sound");
        Add(0x1FC, "Sounds", Reference, "Reload start sound player", "Reload end sound", "Reload end sound player",
            "Rotate loop sound", "Rotate loop sound player");
        Add(0x210, "Sounds", Reference, "Deploy sound", "Deploy sound player", "Finish deploy sound",
            "Finish deploy sound player", "Breakdown sound");
        Add(0x224, "Sounds", Reference, "Breakdown sound player", "Finish breakdown sound",
            "Finish breakdown sound player", "Detonate sound", "Detonate sound player");
        Add(0x238, "Sounds", Reference, "Night vision wear sound", "Night vision wear sound player",
            "Night vision remove sound", "Night vision remove sound player", "Alt switch sound");
        Add(0x24C, "Sounds", Reference, "Alt switch sound player", "Raise sound", "Raise sound player",
            "First raise sound", "First raise sound player");
        Add(0x260, "Sounds", Reference, "Putaway sound", "Putaway sound player", "Overheat sound",
            "Overheat sound player", "Bounce sound");

        Add(0x274, "Attachments", Reference, "Standing weapon", "Crouching weapon", "Prone weapon");
        Add(0x280, "Attachments", Identifier, "Stand mounted index", "Crouch mounted index", "Prone mounted index");

        Add(0x28C, "Effects", Reference, "View shell eject effect", "World shell eject effect",
            "View last shot eject effect", "World last shot eject effect");

        Add(0x29C, "Reticle", Reference, "Reticle center", "Reticle side");
        Add(0x2A4, "Reticle", Count, "Reticle center size", "Reticle side size", "Reticle min offset");
        Options(0x2B0, "Reticle", "Active reticle type", "None", "Pip on a stick", "Bouncing diamond");

        Add(0x2B4, "Pose", Float, "Stand move X", "Stand move Y", "Stand move Z");
        Add(0x2C0, "Pose", Float, "Stand rot X", "Stand rot Y", "Stand rot Z");
        Add(0x2CC, "Pose", Float, "Crouch offset X", "Crouch offset Y", "Crouch offset Z");
        Add(0x2D8, "Pose", Float, "Crouch move X", "Crouch move Y", "Crouch move Z");
        Add(0x2E4, "Pose", Float, "Crouch sprint offset X", "Crouch sprint offset Y", "Crouch sprint offset Z");
        Add(0x2F0, "Pose", Float, "Crouch sprint rot X", "Crouch sprint rot Y", "Crouch sprint rot Z");
        Add(0x2FC, "Pose", Float, "Crouch sprint bob X", "Crouch sprint bob Y");
        Add(0x304, "Pose", Float, "Crouch sprint scale");
        Add(0x308, "Pose", Float, "Sprint offset X", "Sprint offset Y", "Sprint offset Z");
        Add(0x314, "Pose", Float, "Sprint rot X", "Sprint rot Y", "Sprint rot Z");
        Add(0x320, "Pose", Float, "Sprint bob X", "Sprint bob Y");
        Add(0x328, "Pose", Float, "Sprint scale");
        Add(0x32C, "Pose", Float, "Crouch rot X", "Crouch rot Y", "Crouch rot Z");
        Add(0x338, "Pose", Float, "Prone offset X", "Prone offset Y", "Prone offset Z");
        Add(0x344, "Pose", Float, "Prone move X", "Prone move Y", "Prone move Z");
        Add(0x350, "Pose", Float, "Prone rot X", "Prone rot Y", "Prone rot Z");
        Add(0x35C, "Pose", Float, "Pos move rate", "Pos prone move rate", "Stand move min speed",
            "Crouch move min speed", "Prone move min speed");
        Add(0x370, "Pose", Float, "Pos rot rate", "Pos prone rot rate", "Stand rot min speed", "Crouch rot min speed",
            "Prone rot min speed");

        Add(0x384, "Models", Reference, Slots("World model", 16));
        Add(0x3C4, "Models", Reference, "World clip model", "Rocket model", "Knife model", "World knife model",
            "Mounted model");

        Add(0x3D8, "HUD", Reference, "HUD icon");
        IconRatio(0x3DC, "HUD icon ratio");
        Add(0x3E0, "HUD", Reference, "Ammo counter icon");
        IconRatio(0x3E4, "Ammo counter icon ratio");
        Options(0x3E8, "HUD", "Ammo counter clip", "None", "Magazine", "Short magazine", "Shotgun", "Rocket",
            "Belt-fed", "Alternate weapon");

        Add(StartingAmmo, "Ammo", Count, "Starting ammo");
        Add(0x3F0, "Ammo", Reference, "Ammo name");
        Add(0x3F4, "Ammo", Identifier, "Ammo index");
        Add(0x3F8, "Ammo", Reference, "Clip name");
        Add(0x3FC, "Ammo", Identifier, "Clip index", "Heat index");
        Add(MaxAmmo, "Ammo", Count, "Max ammo");
        Add(ClipSize, "Ammo", Count, "Clip size", "Shot count");
        Add(0x410, "Ammo", Reference, "Shared ammo cap name");
        Add(0x414, "Ammo", Identifier, "Shared ammo cap index");
        Add(0x418, "Ammo", Count, "Shared ammo cap");
        Add(0x41C, "Ammo", Flag, "Unlimited ammo");

        Add(Damage, "Damage", Count, "Base damage");
        // The T4 weapon importer stores these as floats despite the integer C declarations.
        Add(0x424, "Damage", Float, "Damage duration", "Damage interval");
        Add(0x42C, "Damage", Count, "Player damage");
        Add(MeleeDamage, "Damage", Count, "Melee damage");
        Add(0x434, "Damage", Identifier, "Damage type");

        Add(0x438, "Timing", Milliseconds, "Fire delay", "Melee delay", "Melee charge delay", "Detonate delay");
        Add(FireTime, "Timing", Milliseconds, "Fire interval", "Rechamber time", "Rechamber bolt time",
            "Hold fire time", "Detonate time");
        Add(0x45C, "Timing", Milliseconds, "Melee time", "Melee charge time", "Reload time",
            "Reload show rocket time", "Reload empty time");
        Add(0x470, "Timing", Milliseconds, "Reload add time", "Reload empty add time", "Reload start time",
            "Reload start add time", "Reload end time");
        Add(0x484, "Timing", Milliseconds, "Drop time", "Raise time", "Alt drop time", "Alt raise time",
            "Quick drop time");
        Add(0x498, "Timing", Milliseconds, "Quick raise time", "First raise time", "Empty raise time",
            "Empty drop time", "Sprint in time");
        Add(0x4AC, "Timing", Milliseconds, "Sprint loop time", "Sprint out time", "Deploy time", "Breakdown time",
            "Night vision wear time");
        Add(0x4C0, "Timing", Milliseconds, "Night vision wear time fade out end", "Night vision wear time power up",
            "Night vision remove time", "Night vision remove time power down",
            "Night vision remove time fade in start");
        Add(0x4D4, "Timing", Milliseconds, "Fuse time", "AI fuse time");

        Add(0x4DC, "Handling", Flag, "Require lockon to fire", "No ADS when mag empty", "Avoid drop cleanup");
        Add(0x4E8, "Handling", Float, "Auto aim range", "Aim assist range", "Aim assist range ADS");

        Add(0x4F4, "Attachments", Flag, "Mountable weapon");

        Add(0x4F8, "Handling", Float, "Aim padding", "Enemy crosshair range");
        Add(0x500, "Handling", Flag, "Crosshair color change");
        Add(0x504, "Handling", Float, "Move speed scale", "ADS move speed scale", "Sprint duration scale");

        Add(0x510, "Aim down sights", Float, "ADS zoom FOV", "ADS zoom in frac", "ADS zoom out frac");
        Add(0x51C, "Aim down sights", Reference, "Overlay material", "Overlay material low res");
        Options(0x524, "Aim down sights", "Overlay reticle", "None", "Crosshair");
        Options(0x528, "Aim down sights", "Overlay interface", "None", "Javelin", "Turret scope");
        Add(0x52C, "Aim down sights", Float, "Overlay width", "Overlay height", "ADS bob factor", "ADS view bob mult");

        Add(0x53C, "Spread", Float, "Hip spread stand min", "Hip spread crouch min", "Hip spread prone min",
            "Hip spread stand max", "Hip spread crouch max");
        Add(0x550, "Spread", Float, "Hip spread prone max", "Hip spread decay rate", "Hip spread fire add",
            "Hip spread turn add", "Hip spread move add");
        Add(0x564, "Spread", Float, "Hip spread crouch decay", "Hip spread prone decay", "Hip reticle side pos");

        Add(0x570, "Aim down sights", Milliseconds, "ADS transition in time", "ADS transition out time");

        Add(0x578, "Sway", Float, "ADS idle amount", "Hip idle amount", "ADS idle speed", "Hip idle speed",
            "Idle crouch factor");
        Add(0x58C, "Sway", Float, "Idle prone factor", "Gun max pitch", "Gun max yaw", "Sway max angle",
            "Sway lerp speed");
        Add(0x5A0, "Sway", Float, "Sway pitch scale", "Sway yaw scale", "Sway horiz scale", "Sway vert scale",
            "Sway shell shock scale");
        Add(0x5B4, "Sway", Float, "ADS sway max angle", "ADS sway lerp speed", "ADS sway pitch scale",
            "ADS sway yaw scale", "ADS sway horiz scale");
        Add(0x5C8, "Sway", Float, "ADS sway vert scale");

        Add(0x5CC, "Handling", Flag, "Rifle bullet", "Armor piercing", "Bolt action", "Aim down sight",
            "Rechamber while ADS");

        Add(0x5E0, "Aim down sights", Float, "ADS view error min", "ADS view error max");

        Add(0x5E8, "Handling", Flag, "Cook off hold", "Clip only", "Can use in vehicle", "No drops or raises",
            "ADS fire only");
        Add(0x5FC, "Handling", Flag, "Cancel auto holster when empty", "Suppress ammo reserve display");

        Add(0x604, "Attachments", Flag, "Enhanced", "Laser sight during nightvision", "Bayonet");

        Add(0x610, "HUD", Reference, "Kill icon");
        IconRatio(0x614, "Kill icon ratio");
        Add(0x618, "HUD", Flag, "Flip kill icon");
        Add(0x61C, "HUD", Reference, "Dpad icon");
        IconRatio(0x620, "D-pad icon ratio");

        Add(0x624, "Ammo", Flag, "No partial reload", "Segmented reload", "No ADS auto reload");
        Add(0x630, "Ammo", Count, "Reload ammo add (rounds)", "Reload start add (rounds)");

        Add(0x638, "Attachments", Reference, "Alternate weapon");
        Add(0x63C, "Attachments", Identifier, "Alt weapon index");

        Add(0x640, "Ammo", Count, "Drop ammo min", "Drop ammo max");

        Add(0x648, "Handling", Flag, "Blocks prone");

        Add(0x64C, "Attachments", Flag, "Silenced");

        Add(0x650, "Explosives", Count, "Explosion radius", "Explosion radius min", "Explosion inner damage",
            "Explosion outer damage");
        Add(0x660, "Explosives", Float, "Damage cone angle");

        Add(0x664, "Projectile", Count, "Projectile speed");
        Add(0x668, "Projectile", Signed, "Projectile speed up", "Projectile speed forward");
        Add(0x670, "Projectile", Count, "Projectile activate distance");
        Add(0x674, "Projectile", Float, "Proj lifetime", "Time to accelerate", "Projectile curvature");
        Add(0x680, "Projectile", Reference, "Projectile model");
        Options(0x684, "Projectile", "Projectile explosion", "Grenade", "Rocket", "Flashbang", "None", "Dud",
            "Smoke", "Heavy", "Fire", "Napalm blob");
        Add(0x688, "Projectile", Reference, "Proj explosion effect");
        Add(0x68C, "Projectile", Flag, "Proj explosion effect force normal up");
        Add(0x690, "Projectile", Reference, "Proj dud effect");

        Add(0x694, "Sounds", Reference, "Proj explosion sound", "Proj dud sound", "Mortar shell sound",
            "Tank shell sound");

        Add(0x6A4, "Projectile", Flag, "Proj impact explode");
        Options(0x6A8, "Projectile", "Stickiness", "None", "All", "Ground", "Ground with yaw");
        Add(0x6AC, "Projectile", Flag, "Has detonator", "Timed detonation", "Rotate", "Hold button to throw",
            "Freeze movement when firing");

        Add(0x6C0, "Ammo", Float, "Low ammo warning threshold");

        Add(0x6C4, "Bounce", Float, Slots("Parallel bounce", 31));
        Add(0x740, "Bounce", Float, Slots("Perpendicular bounce", 31));

        Add(0x7BC, "Projectile", Reference, "Proj trail effect");
        Add(0x7C0, "Projectile", Float, "Projectile color red", "Projectile color green", "Projectile color blue");
        Options(0x7CC, "Projectile", "Missile guidance", "None", "Sidewinder", "Hellfire", "Javelin", "Ballistic");
        Add(0x7D0, "Projectile", Float, "Max steering accel");
        Add(0x7D4, "Projectile", Milliseconds, "Proj ignition delay");
        Add(0x7D8, "Projectile", Reference, "Proj ignition effect", "Proj ignition sound");

        Add(0x7E0, "Aim down sights", Float, "ADS aim pitch", "ADS crosshair in frac", "ADS crosshair out frac");

        Add(0x7EC, "ADS recoil", Count, "ADS gun kick reduced kick bullets");
        Add(0x7F0, "ADS recoil", Float, "ADS gun kick reduced kick percent", "ADS gun kick pitch min",
            "ADS gun kick pitch max", "ADS gun kick yaw min", "ADS gun kick yaw max");
        Add(0x804, "ADS recoil", Float, "ADS gun kick accel", "ADS gun kick speed max", "ADS gun kick speed decay",
            "ADS gun kick static decay", "ADS view kick pitch min");
        Add(0x818, "ADS recoil", Float, "ADS view kick pitch max", "ADS view kick yaw min", "ADS view kick yaw max",
            "ADS view kick center speed", "ADS view scatter min");
        Add(0x82C, "ADS recoil", Float, "ADS view scatter max");

        Add(0x830, "Spread", Float, "ADS spread");

        Add(0x834, "Hip recoil", Count, "Hip gun kick reduced kick bullets");
        Add(0x838, "Hip recoil", Float, "Hip gun kick reduced kick percent", "Hip gun kick pitch min",
            "Hip gun kick pitch max", "Hip gun kick yaw min", "Hip gun kick yaw max");
        Add(0x84C, "Hip recoil", Float, "Hip gun kick accel", "Hip gun kick speed max", "Hip gun kick speed decay",
            "Hip gun kick static decay", "Hip view kick pitch min");
        Add(0x860, "Hip recoil", Float, "Hip view kick pitch max", "Hip view kick yaw min", "Hip view kick yaw max",
            "Hip view kick center speed", "Hip view scatter min");
        Add(0x874, "Hip recoil", Float, "Hip view scatter max");

        Add(0x878, "AI", Float, "Fight distance", "Max distance");
        Add(0x880, "AI", Reference, "AI vs AI accuracy graph name", "AI vs player accuracy graph name",
            "AI vs AI accuracy graph knots", "AI vs player accuracy graph knots",
            "Original AI vs AI accuracy graph knots");
        Add(0x894, "AI", Reference, "Original AI vs player accuracy graph knots");
        Add(0x898, "AI", Identifier, "AI vs AI accuracy graph knot count", "AI vs player accuracy graph knot count",
            "Original AI vs AI accuracy graph knot count", "Original AI vs player accuracy graph knot count");
        Add(0x8A8, "AI", Milliseconds, "Position reload transition time");
        Add(0x8AC, "AI", Float, "Left arc", "Right arc", "Top arc", "Bottom arc", "Accuracy");
        Add(0x8C0, "AI", Float, "AI spread", "Player spread");
        Add(0x8C8, "AI", Float, "Min turn speed X", "Min turn speed Y");
        Add(0x8D0, "AI", Float, "Max turn speed X", "Max turn speed Y");
        Add(0x8D8, "AI", Float, "Pitch convergence time", "Yaw convergence time", "Suppress time", "Max range",
            "Anim hor rotate inc");
        Add(0x8EC, "AI", Float, "Player position distance");

        Add(0x8F0, "Hints & script", Reference, "Use hint string", "Drop hint string");
        Add(0x8F8, "Hints & script", Identifier, "Use hint string index", "Drop hint string index");

        Add(0x900, "Handling", Float, "Horiz view jitter", "Vert view jitter");

        Add(0x908, "Hints & script", Reference, "Script");

        Add(0x90C, "Timing", Derived, "Inverse position animation length X", "Inverse position animation length Y");

        Add(MinDamage, "Damage", Count, "Min damage", "Min player damage");
        Add(0x91C, "Damage", Float, "Max damage range", "Min damage range");

        Add(0x924, "Projectile", Float, "Destabilization rate time", "Destabilization curvature max");
        Add(0x92C, "Projectile", Count, "Destabilize distance");

        Add(0x930, "Hit multipliers", Float, "Unspecified", "Helmet", "Head", "Neck", "Upper torso", "Lower torso",
            "Right upper arm", "Left upper arm", "Right forearm", "Left forearm", "Right hand", "Left hand",
            "Right thigh", "Left thigh", "Right lower leg", "Left lower leg", "Right foot", "Left foot", "Weapon");

        Add(0x97C, "Effects", Reference, "Fire rumble", "Melee impact rumble");

        Add(0x984, "Depth of field", Float, "ADS DOF start", "ADS DOF end", "Hip DOF start", "Hip DOF end");

        Add(0x994, "Effects", Reference, "Flame table first person", "Flame table third person",
            "Flame table first person ptr", "Flame table third person ptr", "Tag FX preparation effect");
        Add(0x9A8, "Effects", Reference, "Tag flash preparation effect");

        return fields.AsReadOnly();
    }
}
