namespace FastFileLib.Iw4;

internal static class AddonMapEntsReader
{
    public static BaseAsset Read(ref ZoneReadContext context)
    {
        int start = context.Position;
        if (context.ReadInt32() != -1 || context.ReadInt32() != -1)
            throw new InvalidDataException("Expected inline addon name and entity text.");
        int length = context.ReadInt32();
        int models = ArrayLength(ref context, 8);
        int hulls = ArrayLength(ref context, 32);
        int slabs = ArrayLength(ref context, 20);
        string name = context.ReadCString();
        if (name.Length == 0 || length <= 0 || length > context.Span.Length - context.Position ||
            context.Span[context.Position + length - 1] != 0)
            throw new InvalidDataException($"Invalid addon entity text at 0x{start:X}.");
        context.Skip(length);
        context.Skip(models);
        context.Skip(hulls);
        context.Skip(slabs);
        return new NamedAsset(XAssetType.AddonMapEnts, name) { Offset = start };
    }

    private static int ArrayLength(ref ZoneReadContext context, int stride)
    {
        int count = context.ReadInt32();
        int pointer = context.ReadInt32();
        if (count < 0 || count > context.Span.Length / stride || pointer != (count == 0 ? 0 : -1))
            throw new InvalidDataException("Invalid addon trigger array.");
        return count * stride;
    }
}
