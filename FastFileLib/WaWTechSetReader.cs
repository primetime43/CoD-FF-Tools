using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace FastFileLib;

public readonly record struct WaWTechSetString(int FileOffset, int BlockOffset, int Length);

public readonly record struct WaWTechSetStringReference(uint Pointer, int FileOffset);

public readonly record struct WaWTechSetPass(int FileOffset, uint DeclarationPointer,
    uint VertexShaderPointer, WaWTechSetString? VertexShaderName,
    uint PixelShaderPointer, WaWTechSetString? PixelShaderName, int ArgumentCount)
{
    public WaWTechSetString? WiiResourceName { get; init; }
    public uint WiiResourcePointer { get; init; }
    public WaWShaderProgram? VertexProgram { get; init; }
    public WaWShaderProgram? PixelProgram { get; init; }
    public WaWVertexDeclaration? Declaration { get; init; }
    public byte CustomSamplerFlags { get; init; }
    public uint PassWord10 { get; init; }
    public int BlockOffset { get; init; }
    public uint ArgumentPointer { get; init; }
    public byte PerPrimitiveCount { get; init; }
    public byte PerObjectCount { get; init; }
    public byte StableCount { get; init; }
    public IReadOnlyList<WaWShaderArgument> Arguments { get; init; } = [];
}

public readonly record struct WaWTechnique(uint Pointer, WaWTechSetString? Name, ushort Flags,
    IReadOnlyList<WaWTechSetPass> Passes, int StartOffset, int EndOffset, int BlockOffset)
{
    public ushort PassCount => (ushort)Passes.Count;
    public uint NamePointer { get; init; }
}

public sealed record WaWTechSet(WaWTechSetString? Name, byte WorldVertFormat, IReadOnlyList<WaWTechnique> Techniques,
    IReadOnlyList<WaWTechSetString> ShaderNames, int StartOffset, int EndOffset, int EndBlockOffset)
{
    public Platform NativePlatform { get; init; } = Platform.PS3;
    public IReadOnlyList<WaWTechSetStringReference> PackedShaderNames { get; init; } = [];
    public uint NamePointer { get; init; }
}

/// <summary>Reads the supported PS3 WaW TechSet layouts at a known asset boundary.</summary>
public static class WaWTechSetReader
{
    public const int TechniqueCount = 51;
    private const int TechniqueArrayOffset = 8;
    internal const int HeaderSize = TechniqueArrayOffset + TechniqueCount * sizeof(uint);
    private const int TechniqueSize = 8;
    private const int PassSize = 0x18;
    private const uint Inline = uint.MaxValue;
    private const uint InlineAssetWithAlias = uint.MaxValue - 1;

    // The fixed TechSet header is temporary. Its name, inline techniques, and their
    // pass data load in block 4. Alignment advances the block cursor only.
    public static bool TryReadPs3(ReadOnlySpan<byte> zone, int offset, int blockOffset,
        [NotNullWhen(true)] out WaWTechSet? techSet) => TryReadPs3(zone, offset, blockOffset, out techSet, null);

    internal static bool TryReadPs3(ReadOnlySpan<byte> zone, int offset, int blockOffset,
        [NotNullWhen(true)] out WaWTechSet? techSet, WaWZoneStreams? streams, WaWPassData? shared = null)
    {
        techSet = null;
        if (offset < 0 || offset > zone.Length - HeaderSize || blockOffset < 0 || blockOffset >= 0x20000000)
            return false;

        using var frame = streams?.PushTemporary();
        streams?.Allocate(0, HeaderSize, 4, offset);
        int cursor = offset + HeaderSize;
        int blockCursor = blockOffset;
        if (!TryReadString(zone, offset, ref cursor, ref blockCursor, streams, out var name))
            return false;

        shared ??= new WaWPassData();
        var techniques = new WaWTechnique[TechniqueCount];
        List<WaWTechSetString>? shaderNames = null;
        List<WaWTechSetStringReference>? packedShaderNames = null;
        for (int slot = 0; slot < techniques.Length; slot++)
        {
            int slotField = offset + TechniqueArrayOffset + slot * sizeof(uint);
            uint pointer = ReadWord(zone, slotField);
            if (pointer != Inline)
            {
                if (pointer == InlineAssetWithAlias)
                    return false;
                if (pointer != 0)
                    streams?.CheckData(pointer, slotField, blockCursor, "technique", TechniqueSize);
                techniques[slot] = new WaWTechnique(pointer, null, 0, [], -1, -1, -1);
                continue;
            }

            int start = cursor;
            if (start > zone.Length - TechniqueSize)
                return false;
            ushort flags = BinaryPrimitives.ReadUInt16BigEndian(zone[(start + 4)..]);
            ushort passCount = BinaryPrimitives.ReadUInt16BigEndian(zone[(start + 6)..]);
            int passBytes = passCount * PassSize;
            int passStart = start + TechniqueSize;
            if (passBytes > zone.Length - passStart)
                return false;
            cursor = passStart + passBytes;
            streams?.Relocation?.Align(blockCursor, 4);
            int techniqueBlockOffset = Align4(blockCursor);
            blockCursor = techniqueBlockOffset + TechniqueSize + passBytes;
            var passes = new WaWTechSetPass[passCount];

            streams?.MapFields(passStart, techniqueBlockOffset + TechniqueSize, passBytes);
            // The entire pass array is serialized before the inline payloads of its passes.
            for (int pass = passStart; pass < passStart + passBytes; pass += PassSize)
            {
                uint declaration = ReadWord(zone, pass);
                if (declaration == InlineAssetWithAlias)
                    return false;
                const int declarationSize = 0x22;
                WaWVertexDeclaration? layout = null;
                if (declaration == Inline)
                {
                    if (cursor > zone.Length - declarationSize || zone[cursor] > 16)
                        return false;
                    var routes = new WaWVertexRoute[zone[cursor]];
                    for (int i = 0; i < routes.Length; i++)
                        routes[i] = new(zone[cursor + 2 + 2 * i], zone[cursor + 3 + 2 * i]);
                    layout = new(cursor, zone[cursor + 1] != 0, Array.AsReadOnly(routes));
                    shared.Declarations[WaWModelReadContext.Block4Pointer(Align4(blockCursor))] = layout;
                    cursor += declarationSize;
                    streams?.DefineData(Align4(blockCursor), "vertex declaration", declarationSize);
                    streams?.Relocation?.Align(blockCursor, 4);
                    blockCursor = Align4(blockCursor) + declarationSize;
                }
                else if (declaration != 0)
                {
                    streams?.CheckData(declaration, pass, blockCursor, "vertex declaration", declarationSize);
                    shared.Declarations.TryGetValue(declaration, out layout);
                }

                uint vertexShader = ReadWord(zone, pass + 4);
                uint pixelShader = ReadWord(zone, pass + 8);
                if (!TryReadShader(zone, vertexShader, pass + 4, WaWShaderStage.Vertex, ref cursor, ref blockCursor,
                        ref shaderNames, ref packedShaderNames, streams, out var vertexProgram) ||
                    !TryReadShader(zone, pixelShader, pass + 8, WaWShaderStage.Pixel, ref cursor, ref blockCursor,
                        ref shaderNames, ref packedShaderNames, streams, out var pixelProgram))
                    return false;

                uint argumentPointer = ReadWord(zone, pass + 0x14);
                byte primitiveCount = zone[pass + 0x0C];
                byte objectCount = zone[pass + 0x0D];
                byte stableCount = zone[pass + 0x0E];
                WaWShaderArgument[] arguments = [];
                if (argumentPointer != 0)
                {
                    int argumentCount = primitiveCount + objectCount + stableCount;
                    int argumentStart = cursor;
                    int argumentBytes = argumentCount * 8;
                    if (argumentBytes > zone.Length - cursor)
                        return false;
                    cursor += argumentBytes;
                    streams?.Relocation?.Align(blockCursor, 4);
                    blockCursor = Align4(blockCursor) + argumentBytes;
                    arguments = new WaWShaderArgument[argumentCount];

                    for (int arg = argumentStart; arg < argumentStart + argumentBytes; arg += 8)
                    {
                        ushort type = BinaryPrimitives.ReadUInt16BigEndian(zone[arg..]);
                        ushort destination = BinaryPrimitives.ReadUInt16BigEndian(zone[(arg + 2)..]);
                        uint value = ReadWord(zone, arg + 4);
                        int? literalOffset = null;
                        Vector4? literal = null;
                        if (type is 1 or 7)
                        {
                            if (value == InlineAssetWithAlias)
                                return false;
                            const int literalSize = 4 * sizeof(float);
                            if (value == Inline)
                            {
                                if (literalSize > zone.Length - cursor)
                                    return false;
                                literalOffset = cursor;
                                literal = ReadLiteral(zone, cursor);
                                shared.Literals[WaWModelReadContext.Block4Pointer(Align4(blockCursor))] = (cursor, literal.Value);
                                cursor += literalSize;
                                streams?.DefineData(Align4(blockCursor), "shader literal", literalSize);
                                streams?.Relocation?.Align(blockCursor, 4);
                                blockCursor = Align4(blockCursor) + literalSize;
                            }
                            else if (value != 0)
                            {
                                streams?.CheckData(value, arg + 4, blockCursor, "shader literal", literalSize);
                                if (shared.Literals.TryGetValue(value, out var vector))
                                    (literalOffset, literal) = vector;
                            }
                        }
                        arguments[(arg - argumentStart) / 8] = new WaWShaderArgument(arg, type, destination, value,
                            literalOffset, literal);
                    }
                }
                passes[(pass - passStart) / PassSize] = new WaWTechSetPass(pass, declaration,
                    vertexShader, vertexProgram?.Name, pixelShader, pixelProgram?.Name, arguments.Length)
                {
                    VertexProgram = vertexProgram,
                    PixelProgram = pixelProgram,
                    Declaration = layout,
                    CustomSamplerFlags = zone[pass + 0x0F],
                    PassWord10 = ReadWord(zone, pass + 0x10),
                    BlockOffset = techniqueBlockOffset + pass - start,
                    ArgumentPointer = argumentPointer,
                    PerPrimitiveCount = primitiveCount,
                    PerObjectCount = objectCount,
                    StableCount = stableCount,
                    Arguments = Array.AsReadOnly(arguments)
                };
            }

            if (!TryReadString(zone, start, ref cursor, ref blockCursor, streams, out var techniqueName))
                return false;
            streams?.DefineData(techniqueBlockOffset, "technique", TechniqueSize);
            techniques[slot] = new WaWTechnique(pointer, techniqueName, flags, passes, start, cursor, techniqueBlockOffset)
                { NamePointer = ReadWord(zone, start) };
        }

        if (blockCursor > 0x20000000)
            return false;
        techSet = new WaWTechSet(name, zone[offset + 4], techniques, shaderNames ?? [], offset, cursor, blockCursor)
        {
            PackedShaderNames = packedShaderNames ?? [],
            NamePointer = ReadWord(zone, offset)
        };
        return true;
    }

    // Shader headers and their optional microcode load in temporary block 0.
    // Names and the insertion slots for -2 pointers are stored in block 4.
    private static bool TryReadShader(ReadOnlySpan<byte> zone, uint pointer, int field, WaWShaderStage stage, ref int cursor,
        ref int blockCursor, ref List<WaWTechSetString>? shaderNames,
        ref List<WaWTechSetStringReference>? packedShaderNames, WaWZoneStreams? streams, out WaWShaderProgram? shader)
    {
        shader = null;
        using var shaderFixup = streams?.BeginAlias(pointer, field, blockCursor, cursor,
            stage == WaWShaderStage.Vertex ? "vertexshader" : "pixelshader");
        if (pointer < InlineAssetWithAlias)
            return true;
        if (!TryReadShaderBody(zone, stage, pointer, ref cursor, ref blockCursor, streams, out var body))
            return false;
        shader = body;
        if (body.Name is { } inlineName)
            (shaderNames ??= []).Add(inlineName);
        else if (body.NamePointer != 0)
            (packedShaderNames ??= []).Add(new WaWTechSetStringReference(body.NamePointer, body.HeaderOffset));
        return true;
    }

    internal static bool TryReadShaderBody(ReadOnlySpan<byte> zone, WaWShaderStage stage, uint pointer,
        ref int cursor, ref int blockCursor, WaWZoneStreams? streams, out WaWShaderProgram shader)
    {
        shader = default;
        bool vertex = stage == WaWShaderStage.Vertex;
        int headerSize = vertex ? 0x0C : 0x14;
        if (headerSize > zone.Length - cursor)
            return false;
        using var frame = streams?.PushTemporary();
        streams?.Allocate(0, headerSize, 4, cursor);
        uint? shaderAlias = ReserveAlias(pointer, ref blockCursor, streams);

        int nameField = cursor;
        uint name = ReadWord(zone, nameField);
        uint program = ReadWord(zone, cursor + 4);
        uint programSize = ReadWord(zone, cursor + 8);
        if (program == 0 && programSize != 0)
            return false;
        uint? word0C = headerSize == 0x14 ? ReadWord(zone, cursor + 0x0C) : null;
        uint? word10 = headerSize == 0x14 ? ReadWord(zone, cursor + 0x10) : null;
        cursor += headerSize;
        if (!TryReadString(zone, nameField, ref cursor, ref blockCursor, streams, out var text))
            return false;
        using var programFixup = streams?.BeginAlias(program, nameField + 4, blockCursor, cursor,
            vertex ? "vertex microcode" : "pixel microcode", size: programSize);
        uint? programAlias = ReserveAlias(program, ref blockCursor, streams);
        int? programOffset = null;
        if (program >= InlineAssetWithAlias)
        {
            if (programSize > zone.Length - cursor)
                return false;
            programOffset = cursor;
            streams?.Allocate(0, programSize, 16, cursor);
            cursor += (int)programSize;
        }
        shader = new WaWShaderProgram(nameField, name, text, program, programSize, programOffset, shaderAlias,
            programAlias, word0C, word10);
        return true;
    }

    private static uint? ReserveAlias(uint pointer, ref int blockCursor, WaWZoneStreams? streams)
    {
        if (pointer != InlineAssetWithAlias)
            return null;
        streams?.Relocation?.Align(blockCursor, 4);
        int offset = Align4(blockCursor);
        blockCursor = offset + sizeof(uint);
        return WaWModelReadContext.Block4Pointer(offset);
    }

    private static bool TryReadString(ReadOnlySpan<byte> zone, int field, ref int cursor, ref int blockCursor,
        WaWZoneStreams? streams, out WaWTechSetString? value)
    {
        uint pointer = ReadWord(zone, field);
        streams?.Relocation?.Reference(field, pointer);
        streams?.RecordReference(pointer);
        value = null;
        if (pointer != Inline)
            return pointer != InlineAssetWithAlias;
        int length = zone.Slice(cursor, Math.Min(zone.Length - cursor, 16_384)).IndexOf((byte)0);
        if (length < 0)
            return false;
        value = new WaWTechSetString(cursor, blockCursor, length);
        cursor += length + 1;
        blockCursor += length + 1;
        return true;
    }

    private static int Align4(int value) => (value + 3) & ~3;

    public static Vector4 ReadLiteral(ReadOnlySpan<byte> zone, int offset) =>
        new(ReadFloat(zone, offset), ReadFloat(zone, offset + 4), ReadFloat(zone, offset + 8), ReadFloat(zone, offset + 12));

    private static uint ReadWord(ReadOnlySpan<byte> zone, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(zone[offset..]);

    private static float ReadFloat(ReadOnlySpan<byte> zone, int offset) =>
        BinaryPrimitives.ReadSingleBigEndian(zone[offset..]);
}
