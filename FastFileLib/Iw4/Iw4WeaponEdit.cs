using System.Buffers.Binary;
using System.Globalization;

namespace FastFileLib.Iw4;

public enum WeaponValueType { Integer, Float, Flag, Choice, Raw }

public sealed record WeaponValue(string Group, string Name, int Address, int RelativeOffset,
    WeaponValueType Type, int Bits, IReadOnlyList<string>? Choices = null, string? ResolvedName = null)
{
    public string Text => Type switch
    {
        WeaponValueType.Float => BitConverter.Int32BitsToSingle(Bits).ToString("R", CultureInfo.InvariantCulture),
        WeaponValueType.Raw when !string.IsNullOrEmpty(ResolvedName) => $"{ResolvedName} (0x{Bits:X8})",
        WeaponValueType.Raw => $"0x{Bits:X8}",
        _ when Choices != null && Bits >= 0 && Bits < Choices.Count => Choices[Bits],
        _ => Bits.ToString(CultureInfo.InvariantCulture)
    };

    internal int Parse(string text)
    {
        if (Choices != null)
        {
            for (int i = 0; i < Choices.Count; i++)
                if (string.Equals(Choices[i], text, StringComparison.OrdinalIgnoreCase)) return i;
        }
        else if (Type == WeaponValueType.Float && float.TryParse(text, NumberStyles.Float,
                     CultureInfo.InvariantCulture, out var f) && float.IsFinite(f))
        {
            if (Name == "adsZoomFov" && (f < 0 || f > 180))
                throw new InvalidDataException("ADS zoom FOV must be between 0 and 180.");
            return BitConverter.SingleToInt32Bits(f);
        }
        else if (Type == WeaponValueType.Integer && int.TryParse(text, NumberStyles.Integer,
                     CultureInfo.InvariantCulture, out var n) && n >= 0) return n;
        throw new InvalidDataException($"Invalid {Type} value for {Group} / {Name}.");
    }
}

/// <summary>A fixed-layout edit bound to a single PS3 weapon in a complete loader walk.</summary>
public sealed class Iw4WeaponEdit
{
    public static IReadOnlyList<string> WeapType { get; } = [ "bullet", "grenade", "projectile", "riotshield" ];
    public static IReadOnlyList<string> WeapClass { get; } =
        [ "rifle", "sniper", "mg", "smg", "spread (shotgun)", "pistol", "grenade", "rocketlauncher", "turret", "throwingknife", "non-player", "item" ];
    public static IReadOnlyList<string> PenetrateType { get; } = [ "none", "small", "medium", "large" ];
    public static IReadOnlyList<string> InventoryType { get; } = [ "primary", "offhand", "item", "altmode", "exclusive", "scavenger" ];
    public static IReadOnlyList<string> FireType { get; } = [ "fullauto", "singleshot", "burst2", "burst3", "burst4", "doublebarrel" ];
    public static IReadOnlyList<string> ImpactType { get; } =
    [
        "none", "bullet small", "bullet large", "bullet ap", "bullet explode", "shotgun",
        "shotgun explode", "grenade bounce", "grenade explode", "rocket explode", "projectile dud"
    ];
    private static readonly string[] SoundSlots = (
        "pickup pickupPlayer ammoPickup ammoPickupPlayer projectile pullback pullbackPlayer fire firePlayer fireAkimbo " +
        "loop loopPlayer stop stopPlayer lastShot lastShotPlayer empty emptyPlayer meleeSwipe meleeSwipePlayer meleeHit meleeMiss " +
        "rechamber rechamberPlayer reload reloadPlayer reloadEmpty reloadEmptyPlayer reloadStart reloadStartPlayer reloadEnd reloadEndPlayer " +
        "detonate detonatePlayer nightVisionOn nightVisionOnPlayer nightVisionOff nightVisionOffPlayer altSwitch altSwitchPlayer " +
        "raise raisePlayer firstRaise firstRaisePlayer putAway putAwayPlayer scan").Split(' ');
    private static readonly string[] Ratio = ["1:1", "2:1", "4:1"];
    private static readonly string[] Boolean = ["False", "True"];
    private readonly Dictionary<int, WeaponValue> _fields = [];
    public IReadOnlyCollection<WeaponValue> Fields => _fields.Values;
    public WeaponVariantDef Variant { get; }
    public bool HasDefinition => Variant.WeaponDefPtr is { Raw: -1, Result: not null };

    public static Iw4WeaponEdit Open(byte[] zone, int offset)
    {
        var walk = new Iw4ZoneReader(zone).Read();
        if (!walk.ReachedPayloadEnd)
            throw new InvalidDataException(walk.Error ?? "Weapon editing requires a complete MW2 PS3 asset walk.");
        foreach (var slot in walk.AssetList.Assets)
            if (slot.Type == XAssetType.Weapon && slot.XAssetPtr is { Raw: -1, Result: WeaponVariantDef weapon } &&
                weapon.Offset == offset && !weapon.InternalName.StartsWith(','))
                return new Iw4WeaponEdit(zone, weapon);
        throw new InvalidDataException($"No inline MW2 PS3 weapon at 0x{offset:X}.");
    }

    private Iw4WeaponEdit(byte[] zone, WeaponVariantDef weapon)
    {
        Variant = weapon;
        int root = weapon.Offset;
        void Word(string group, string name, int offset, WeaponValueType type, IReadOnlyList<string>? options = null)
        {
            int address = checked(root + offset);
            int bits = BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(address));
            if (type == WeaponValueType.Float && !float.IsFinite(BitConverter.Int32BitsToSingle(bits)) ||
                options != null && (uint)bits >= options.Count)
            {
                type = WeaponValueType.Raw;
                options = null;
            }
            _fields.Add(address, new(group, name, address, offset, type, bits, options));
        }
        void Resolve(int offset, string? name)
        {
            if (string.IsNullOrEmpty(name)) return;
            int key = root + offset;
            _fields[key] = _fields[key] with { ResolvedName = name };
        }
        void Series(string group, int start, string names, WeaponValueType type)
        {
            foreach (var name in names.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                Word(group, name, start, type);
                start += 4;
            }
        }
        void Flags(string group, int start, string names)
        {
            foreach (var name in names.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int address = root + start;
                byte value = zone[address];
                _fields.Add(address, new(group, name, address, start++, value <= 1 ? WeaponValueType.Flag : WeaponValueType.Raw,
                    value, value <= 1 ? Boolean : null));
            }
        }
        void Table(string name, ZonePointer<float[]>? pointer)
        {
            if (pointer is not { Raw: -1, SourceOffset: >= 0, Result: { } values } || pointer.SourceLength != values.Length * 4) return;
            int saved = root;
            root = pointer.SourceOffset;
            for (int i = 0; i < values.Length; i++) Word(name, $"{name}[{i}]", i * 4, WeaponValueType.Float);
            root = saved;
        }
        void Graph(string name, ZonePointer<Vec2[]>? pointer)
        {
            if (pointer is not { Raw: -1, SourceOffset: >= 0, Result: { } points } || pointer.SourceLength != points.Length * 8) return;
            int saved = root;
            root = pointer.SourceOffset;
            for (int i = 0; i < points.Length; i++) Series(name, i * 8, $"point[{i}].x point[{i}].y", WeaponValueType.Float);
            root = saved;
        }

        const WeaponValueType number = WeaponValueType.Integer, scalar = WeaponValueType.Float, choice = WeaponValueType.Choice;
        Word("Variant", "adsZoomFov", 0x14, scalar);
        Series("Variant", 0x18, "adsTransInTime adsTransOutTime clipSize", number);
        Word("Variant", "impactType", 0x24, choice, ImpactType);
        Word("Variant", "fireTime", 0x28, number);
        Word("Variant", "dpadIconRatio", 0x2C, choice, Ratio);
        Word("Variant", "fireAnimLength", 0x50, number);
        Series("Variant", 0x30, "penetrateMultiplier adsViewKickCenterSpeed hipViewKickCenterSpeed", scalar);
        Word("Variant", "altRaiseTime", 0x44, number);
        Series("Variant", 0x54, "firstRaiseTime dropAmmoMax", number);
        Series("Variant", 0x5C, "adsDofStart adsDofEnd", scalar);
        Flags("Variant", 0x70, "motionTracker enhanced dpadIconShowsAmmo");
        Graph("Variant accuracy", weapon.accuracyGraphKnots);
        Graph("Variant original accuracy", weapon.originalAccuracyGraphKnots);
        Series("Variant links", 0, "internalName weaponDef displayName hideTags animations", WeaponValueType.Raw);
        Series("Variant links", 0x3C, "altWeaponName altWeaponIndex", WeaponValueType.Raw);
        Series("Variant links", 0x48, "killIcon dpadIcon", WeaponValueType.Raw);
        Series("Variant links", 0x64, "graphCounts graph0 graph1", WeaponValueType.Raw);
        Resolve(0, weapon.InternalName);
        Resolve(8, weapon.DisplayNamePtr?.Result);
        Resolve(0x3C, weapon.szAltWeaponName?.Result);
        _fields.Add(root + 0x73, new("Variant links", "padding", root + 0x73, 0x73, WeaponValueType.Raw, zone[root + 0x73]));
        if (!HasDefinition) return;
        var def = weapon.WeaponDefPtr!.Result!;
        root = def.Offset;
        Word("Classification", "type", 0x2C, choice, WeapType);
        Word("Classification", "class", 0x30, choice, WeapClass);
        Word("Classification", "penetrateType", 0x34, choice, PenetrateType);
        Word("Classification", "inventoryType", 0x38, choice, InventoryType);
        Word("Classification", "fireType", 0x3C, choice, FireType);
        Word("Classification", "stance", 0x44, choice, ["stand", "crouch", "prone"]);
        Series("Reticle", 0x128, "centerSize sideSize minOffset", number);
        Word("Reticle", "activeReticle", 0x134, choice, ["none", "pip on a stick", "bouncing diamond"]);
        int movement = 0x138;
        foreach (string vector in "standMove standRotation strafeMove strafeRotation crouchOffset crouchMove crouchRotation proneOffset proneMove proneRotation".Split(' '))
        {
            Series("View movement", movement, $"{vector}.x {vector}.y {vector}.z", scalar);
            movement += 12;
        }
        Series("View movement", 0x1B0, "moveRate proneMoveRate standMoveMinSpeed crouchMoveMinSpeed proneMoveMinSpeed " +
            "rotationRate proneRotationRate standRotationMinSpeed crouchRotationMinSpeed proneRotationMinSpeed", scalar);
        Word("Icons", "hudIconRatio", 0x1F0, choice, Ratio);
        Word("Icons", "pickupIconRatio", 0x1F8, choice, Ratio);
        Word("Icons", "ammoCounterIconRatio", 0x200, choice, Ratio);
        Word("Icons", "killIconRatio", 0x3D0, choice, Ratio);
        Word("Icons", "ammoCounterClip", 0x204, choice, ["none", "magazine", "short magazine", "shotgun", "rocket", "belt", "alternate"]);
        Word("Ammo", "sharedAmmoCap", 0x22C, number);
        Word("Ammo", "startAmmo", 0x208, number);
        Series("Ammo", 0x21C, "maxAmmo shotCount", number);
        Series("Damage", 0x230, "damage playerDamage meleeDamage", number);
        Series("Damage", 0x598, "minDamage minPlayerDamage", number);
        Series("Damage", 0x5A0, "maxDamageRange minDamageRange", scalar);
        foreach (var field in WeaponGameplay.Read(def))
        {
            if (field.Offset == 0x438)
                Word(field.Group, field.Name, field.Offset, choice, ["none", "all", "all oriented", "ground", "ground with yaw", "knife"]);
            else
                Word(field.Group, field.Name, field.Offset, field.IsFloat ? scalar : number);
            if (_fields[root + field.Offset].Bits != field.Raw)
                throw new InvalidDataException($"Weapon field {field.Name} disagrees with its serialized offset.");
        }

        Word("Overlay", "reticle", 0x318, choice, ["none", "crosshair"]);
        Word("Overlay", "interface", 0x31C, choice, ["none", "javelin", "turret scope"]);
        Word("View movement", "dualWieldViewModelOffset", 0x3CC, scalar);
        Word("Projectile", "explosion", 0x424, choice, ["grenade", "rocket", "flashbang", "none", "dud", "smoke", "heavy"]);
        Series("Projectile", 0x454, "color.r color.g color.b", scalar);
        Word("Projectile", "guidance", 0x460, choice, ["none", "sidewinder", "hellfire", "javelin"]);
        Word("Projectile", "maxSteeringAccel", 0x464, scalar);
        Word("Projectile", "ignitionDelay", 0x468, number);
        Word("Timing (ms)", "positionReloadTransition", 0x520, number);
        Series("AI", 0x578, "horizontalViewJitter verticalViewJitter scanSpeed scanAcceleration", scalar);
        Word("AI", "scanPauseTime", 0x588, number);
        Series("Projectile", 0x5A8, "destabilizationRateTime destabilizationCurvatureMax", scalar);
        Word("Projectile", "destabilizeDistance", 0x5B0, number);
        Series("Turret", 0x5C4, "scopeZoomRate scopeZoomMin scopeZoomMax overheatUpRate overheatDownRate overheatPenalty", scalar);
        Series("Turret", 0x5E8, "spinSpeed spinUpTime spinDownTime", scalar);
        Series("Overlay", 0x320, "width height widthSplitScreen heightSplitScreen", scalar);
        Series("AI", 0x524, "leftArc rightArc topArc bottomArc accuracy aiSpread playerSpread minTurnSpeedX minTurnSpeedY " +
            "maxTurnSpeedX maxTurnSpeedY pitchConvergenceTime yawConvergenceTime suppressTime maxRange horizontalRotateInc playerPositionDist", scalar);
        Series("Missile sound", 0x620, "radiusAtTop radiusAtBase height originOffset volumeAtCore volumeAtEdge coreSize " +
            "pitchAtTop pitchAtBottom pitchTopSize pitchBottomSize crossfadeTopSize crossfadeBottomSize", scalar);
        Flags("Flags", 0x654, "sharedAmmo lockonSupported requireLockonToFire bigExplosion noAdsWhenMagEmpty avoidDropCleanup " +
            "inheritsPerks crosshairColorChange rifleBullet armorPiercing boltAction aimDownSight rechamberWhileAds bulletExplosiveDamage " +
            "cookOffHold clipOnly noAmmoPickup adsFireOnly cancelAutoHolsterWhenEmpty disableSwitchToWhenEmpty suppressAmmoReserveDisplay " +
            "laserSightDuringNightvision markableViewmodel noDualWield flipKillIcon noPartialReload segmentedReload blocksProne silenced " +
            "isRollingGrenade projExplosionEffectForceNormalUp projImpactExplode stickToPlayers hasDetonator disableFiring timedDetonation " +
            "rotate holdButtonToThrow freezeMovementWhenFiring thermalScope altModeSameWeapon turretBarrelSpinEnabled missileConeSoundEnabled " +
            "missileConeSoundPitchshiftEnabled missileConeSoundCrossfadeEnabled offhandHoldIsCancelable");
        Table("Location damage", def.LocationDamageMultipliers);
        Table("Parallel bounce", def.ParallelBounce);
        Table("Perpendicular bounce", def.PerpendicularBounce);
        Graph("Definition accuracy", def.accuracyGraphKnots);
        Graph("Definition original accuracy", def.originalAccuracyGraphKnots);

        // Keep addresses and loader-managed indices visible without turning them into numeric edits.
        const WeaponValueType raw = WeaponValueType.Raw;
        Series("Definition links", 0, "internalName gunModels handModel rightAnimations leftAnimations modeName " +
            "noteSoundKeys noteSoundValues noteRumbleKeys noteRumbleValues playerAnimType", raw);
        Series("Definition links", 0x40, "offhandClass", raw);
        Series("Definition links", 0x48, "viewFlash worldFlash", raw);
        for (int i = 0; i < def.SoundAliases.Length; i++)
        {
            int offset = 0x50 + i * 4;
            Word("Sounds", SoundSlots[i], offset, raw);
            // The inline sound wrapper includes its own XString marker before the alias.
            if (def.SoundAliases[i] is { Raw: -1, Result: { } alias } && alias.StartsWith("\u00FF\u00FF\u00FF\u00FF", StringComparison.Ordinal))
                Resolve(offset, alias[4..]);
        }
        Series("Definition links", 0x10C, "bounceSounds viewEject worldEject viewLastEject worldLastEject centerReticle sideReticle", raw);
        Series("Definition links", 0x1D8, "worldModels clipModel rocketModel knifeModel worldKnifeModel hudIcon", raw);
        Word("Definition links", "pickupIcon", 0x1F4, raw);
        Word("Definition links", "ammoCounterIcon", 0x1FC, raw);
        Series("Definition links", 0x20C, "ammoName ammoIndex clipName clipIndex", raw);
        Series("Definition links", 0x224, "sharedAmmoName sharedAmmoIndex", raw);
        Word("Definition links", "damageType", 0x23C, raw);
        Series("Definition links", 0x308, "overlay overlayLowRes overlayEMP overlayEMPLowRes", raw);
        Word("Definition links", "physics", 0x3C8, raw);
        Word("Definition links", "projectileModel", 0x420, raw);
        Series("Definition links", 0x428, "explosionEffect dudEffect explosionSound dudSound", raw);
        Series("Definition links", 0x444, "parallelBounce perpendicularBounce trailEffect beaconEffect", raw);
        Series("Definition links", 0x46C, "ignitionEffect ignitionSound", raw);
        Series("Definition links", 0x50C, "graphName0 graphName1 knots0 knots1 knotCounts", raw);
        Series("Definition links", 0x568, "useHint dropHint useHintIndex dropHintIndex", raw);
        Series("Definition links", 0x58C, "script inverseAnimLength0 inverseAnimLength1", raw);
        Series("Definition links", 0x5B4, "locationMultipliers fireRumble meleeRumble tracer", raw);
        Series("Definition links", 0x5DC, "overheatSound overheatEffect spinRumble", raw);
        Series("Definition links", 0x5F4, "spinMaxSound spinUp0 spinUp1 spinUp2 spinUp3 spinDown0 spinDown1 spinDown2 spinDown3 " +
            "missileSound missileBaseSound", raw);
        Resolve(0, def.InternalName);
        Resolve(0x14, def.ModeNamePtr?.Result);
        Resolve(0x20C, def.OverlayReticle?.Result);
        Resolve(0x214, def.OverlayInterface?.Result);
        Resolve(0x224, def.ModeNameAlt?.Result);
        Resolve(0x50C, def.AccuracyGraphName0?.Result);
        Resolve(0x510, def.AccuracyGraphName1?.Result);
        Resolve(0x568, def.UseHintString?.Result);
        Resolve(0x56C, def.DropHintString?.Result);
        Resolve(0x58C, def.ScriptName?.Result);
        Resolve(0x5B8, def.FireRumble?.Result);
        Resolve(0x5BC, def.MeleeImpactRumble?.Result);
        for (int i = 0; i < 2; i++)
        {
            int offset = 0x682 + i;
            _fields.Add(root + offset, new("Definition links", $"PS3 tail byte {i}", root + offset, offset,
                raw, zone[root + offset]));
        }
    }

    public Iw4WeaponEdit Apply(byte[] zone, IReadOnlyDictionary<int, string> changes)
    {
        var current = Open(zone, Variant.Offset);
        if (current.Variant.InternalName != Variant.InternalName ||
            current.Variant.WeaponDefPtr?.Result?.Offset != Variant.WeaponDefPtr?.Result?.Offset)
            throw new InvalidDataException("The weapon changed. Reopen the editor.");
        var copy = (byte[])zone.Clone();
        var expected = new Dictionary<int, int>();
        foreach (var (address, text) in changes)
        {
            if (!_fields.TryGetValue(address, out var field) || field.Type == WeaponValueType.Raw ||
                !current._fields.TryGetValue(address, out var live) || field.Bits != live.Bits ||
                field.Type != live.Type || field.Group != live.Group || field.Name != live.Name)
                throw new InvalidDataException($"Stale or read-only weapon field at 0x{address:X}.");
            int bits = field.Parse(text);
            expected.Add(address, bits);
            if (field.Type == WeaponValueType.Flag) copy[address] = checked((byte)bits);
            else BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(address), bits);
        }
        var result = Open(copy, Variant.Offset);
        foreach (var (address, bits) in expected)
            if (!result._fields.TryGetValue(address, out var field) || field.Bits != bits || field.Type != _fields[address].Type)
                throw new InvalidDataException($"Failed to verify weapon field at 0x{address:X}.");
        foreach (int address in expected.Keys)
            copy.AsSpan(address, _fields[address].Type == WeaponValueType.Flag ? 1 : 4).CopyTo(zone.AsSpan(address));
        return result;
    }
}
