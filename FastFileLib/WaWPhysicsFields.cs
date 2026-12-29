namespace FastFileLib;

internal readonly ref partial struct WaWNativeFields
{
    public WaWPhysicsPreset Preset(int preset, WaWPhysicsText name, WaWPhysicsText sound) =>
        new WaWPhysicsPreset(preset, name,
            unchecked((int)Word(preset + 4)), Single(preset + 8), Single(preset + 0x0C),
            Single(preset + 0x10), Single(preset + 0x14), Single(preset + 0x18),
            sound, Single(preset + 0x20), Single(preset + 0x24),
            Word(preset + 0x28), Single(preset + 0x2C));

    public WaWPhysicsConstraint Constraint(int row, WaWPhysicsText first, WaWPhysicsText second, WaWModelMaterial material) =>
        new WaWPhysicsConstraint(row, HalfWord(row), unchecked((int)Word(row + 4)),
            new WaWPhysicsEndpoint((int)Word(row + 8), HalfWord(row + 0x10), first) { TargetIndex = (int)Word(row + 0x0C) },
            new WaWPhysicsEndpoint((int)Word(row + 0x18), HalfWord(row + 0x20), second) { TargetIndex = (int)Word(row + 0x1C) },
            unchecked((int)Word(row + 0x60)), unchecked((int)Word(row + 0x64)),
            material with { Pointer = Word(row + 0x8C) })
        {
            AttachmentOffset = Vector(row + 0x28), FirstPosition = Vector(row + 0x34),
            SecondPosition = Vector(row + 0x40), Direction = Vector(row + 0x4C),
            Flags = Word(row + 0x58), Timeout = (int)Word(row + 0x5C),
            Distance = Single(row + 0x68), Damping = Single(row + 0x6C), Power = Single(row + 0x70),
            Scale = Vector(row + 0x74), SpinScale = Single(row + 0x80),
            MinimumAngle = Single(row + 0x84), MaximumAngle = Single(row + 0x88),
            Handle = (int)Word(row + 0x90), RopeIndex = (int)Word(row + 0x94)
        };
}
