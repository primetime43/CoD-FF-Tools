using System.Text;

namespace FastFileLib;

/// <summary>Maps packed PS3 technique pointers using their verified block offsets.</summary>
public sealed class WaWTechniqueReferences
{
    private readonly Dictionary<uint, WaWTechnique> _techniques = new();
    private readonly Dictionary<(WaWShaderStage, uint), WaWShaderProgram> _shaders = new();
    private readonly Dictionary<(WaWShaderStage, uint), uint> _shaderSlots = new();
    private readonly Dictionary<(WaWShaderStage, uint), (int Offset, uint Size)> _programs = new();
    private readonly Dictionary<uint, string> _shaderNames = new();

    public static WaWTechniqueReferences Create(IEnumerable<WaWTechSet> sets, WaWStringReferences? strings = null)
    {
        var result = new WaWTechniqueReferences();
        foreach (var set in sets)
        {
            foreach (var slot in set.Techniques)
                if (slot.Pointer == uint.MaxValue)
                {
                    result._techniques.TryAdd(0x80000000 + (uint)slot.BlockOffset + 1, slot);
                    foreach (var pass in slot.Passes)
                    {
                        result.AddShader(WaWShaderStage.Vertex, pass.BlockOffset + 4, pass.VertexShaderPointer, pass.VertexProgram);
                        result.AddShader(WaWShaderStage.Pixel, pass.BlockOffset + 8, pass.PixelShaderPointer, pass.PixelProgram);
                    }
                }
            if (strings != null)
                foreach (var name in set.PackedShaderNames)
                    if (!result._shaderNames.ContainsKey(name.Pointer) &&
                        strings.TryResolve(name.Pointer, out _, out var bytes))
                        result._shaderNames.Add(name.Pointer, Encoding.Latin1.GetString(bytes.Span));
        }

        return result;
    }

    public bool TryResolve(uint pointer, out WaWTechnique technique) => _techniques.TryGetValue(pointer, out technique);

    public WaWShaderProgram? ResolveShader(WaWShaderStage stage, uint pointer, WaWShaderProgram? inline)
    {
        var shader = inline;
        HashSet<uint>? visited = null;
        while (shader == null)
        {
            if (_shaders.TryGetValue((stage, pointer), out var shared))
                shader = shared;
            else if (_shaderSlots.TryGetValue((stage, pointer), out uint next) && (visited ??= []).Add(pointer))
                pointer = next;
            else
                break;
        }
        if (shader is { ProgramOffset: null } resolved &&
            _programs.TryGetValue((stage, resolved.ProgramPointer), out var program) && resolved.ProgramSize == program.Size)
            shader = resolved with { ProgramOffset = program.Offset };
        return shader;
    }

    public string? ResolveShaderName(uint pointer) => _shaderNames.GetValueOrDefault(pointer);

    private void AddShader(WaWShaderStage stage, int pointerField, uint pointer, WaWShaderProgram? program)
    {
        uint slot = WaWModelReadContext.Block4Pointer(pointerField);
        if (program is not { } shader)
        {
            if (pointer != 0)
                _shaderSlots.TryAdd((stage, slot), pointer);
            return;
        }
        _shaders.TryAdd((stage, slot), shader);
        if (shader.ShaderAlias is uint alias)
            _shaders.TryAdd((stage, alias), shader);
        if (shader.ProgramAlias is uint programAlias && shader.ProgramOffset is int offset)
            _programs.TryAdd((stage, programAlias), (offset, shader.ProgramSize));
    }
}
