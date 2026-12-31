namespace FastFileLib.Iw4;

/// <summary>Read-only PS3 WeaponDef interpretation. Offsets are relative to the definition, not the variant.</summary>
public readonly record struct WeaponField(string Group, string Name, int Offset, int Raw, bool IsFloat)
{
    public string DisplayValue => IsFloat ? BitConverter.Int32BitsToSingle(Raw).ToString("G7") : Raw.ToString();
}

public static class WeaponGameplay
{
    public static IReadOnlyList<WeaponField> Read(WeaponDef def)
    {
        var fields = new List<WeaponField>();
        void Add(string group, int offset, int[] words, string names, int integers = 0)
        {
            string[] labels = names.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (labels.Length != words.Length) throw new InvalidDataException($"Invalid {group} field count.");
            for (int i = 0; i < labels.Length; i++)
                fields.Add(new(group, labels[i], offset + i * 4, words[i], i >= integers));
        }

        Add("Timing (ms)", 0x240, def.WeaponTimingFields,
            "fireDelay meleeDelay meleeChargeDelay detonateDelay rechamber rechamberOneHanded rechamberBolt holdFire " +
            "detonate melee meleeCharge reload reloadShowRocket reloadEmpty reloadAdd reloadStart reloadStartAdd reloadEnd " +
            "drop raise altDrop quickDrop quickRaise breachRaise emptyRaise emptyDrop sprintIn sprintLoop sprintOut " +
            "stunnedBegin stunnedLoop stunnedEnd nightVisionWear wearFadeOutEnd wearPowerUp nightVisionRemove " +
            "removePowerDown removeFadeInStart fuse aiFuse", 40);
        Add("Aim and movement", 0x2E0, def.AimMovementTuningFields,
            "autoAimRange aimAssistRange adsAimAssistRange aimPadding enemyCrosshairRange moveScale adsMoveScale " +
            "sprintDurationScale adsZoomInFraction adsZoomOutFraction");
        Add("Spread and sway", 0x330, def.BobSpreadIdleSwayAdsViewErrorFields,
            "adsBob adsViewBob hipStandMin hipCrouchMin hipProneMin hipStandMax hipCrouchMax hipProneMax " +
            "spreadDecay fireAdd turnAdd moveAdd crouchDecay proneDecay reticleSide adsIdle hipIdle adsIdleSpeed " +
            "hipIdleSpeed crouchIdle proneIdle gunPitchMax gunYawMax swayAngle swayLerp swayPitch swayYaw swayHorizontal " +
            "swayVertical swayShellShock adsSwayAngle adsSwayLerp adsSwayPitch adsSwayYaw adsSwayHorizontal " +
            "adsSwayVertical adsViewErrorMin adsViewErrorMax");
        Add("Ammo", 0x3D4, def.PhysicsFieldsB, "reloadAdd reloadStartAdd dropStockMin dropClipPercentMin dropClipPercentMax", 5);
        Add("Explosion", 0x3E8, def.PhysicsFieldsC,
            "radius radiusMin innerDamage outerDamage coneAngle damageMultiplier radiusMultiplier", 4);
        Add("Projectile", 0x404, def.PhysicsFieldsD,
            "speed speedUp speedForward activationDistance lifetime accelerationTime curvature", 4);
        Add("Projectile", 0x438, def.ProjectileFieldsA, "stickiness lowAmmoWarning ricochetChance", 1);
        Add("ADS", 0x474, def.ShellEjectFields, "aimPitch crosshairInFraction crosshairOutFraction");
        const string kick = "reducedBullets reducedPercent gunPitchMin gunPitchMax gunYawMin gunYawMax " +
            "acceleration speedMax speedDecay staticDecay viewPitchMin viewPitchMax viewYawMin viewYawMax scatterMin scatterMax";
        var recoil = def.AdsHipGunKickAiDistanceFields;
        Add("ADS recoil", 0x480, recoil[..17], kick + " spread", 1);
        Add("Hip recoil", 0x4C4, recoil[17..33], kick, 1);
        Add("AI", 0x504, recoil[33..], "fightDistance maxDistance");
        return fields;
    }
}
