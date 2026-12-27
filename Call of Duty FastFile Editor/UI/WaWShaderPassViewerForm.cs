using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using static Call_of_Duty_FastFile_Editor.Models.TechSetAsset;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWShaderPassViewerForm : Form
{
    public WaWShaderPassViewerForm(string? name, WaWStandaloneShader shader, WaWTechniqueReferences? references, byte[] zone)
    {
        name ??= $"0x{shader.Program.HeaderOffset:X}";
        Text = $"{shader.Stage} shader – {name.TrimStart(',')}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(960, 620);
        MinimumSize = new Size(600, 360);
        var program = references?.ResolveShader(shader.Stage, shader.PoolPointer, shader.Program) ?? shader.Program;
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(ShaderPage($"{shader.Stage} Shader", name, shader.PoolPointer, program,
            WaWCgProgram.Read(zone, program, shader.Stage), standalone: true));
        Controls.Add(tabs);
        ThemeManager.ApplyTheme(this);
    }

    public WaWShaderPassViewerForm(string technique, int passIndex, TechniquePassInfo info, WaWTechSetPass pass,
        int initialTab, WaWMaterialDetails? material, byte[] zone, Action<WaWValueEdit>? applied = null)
    {
        Text = $"Rendering pass {passIndex} – {technique}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1090, 665);
        MinimumSize = new Size(600, 360);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var vertex = info.VertexProgram is { } vs ? WaWCgProgram.Read(zone, vs, WaWShaderStage.Vertex) : null;
        var pixel = info.PixelProgram is { } ps ? WaWCgProgram.Read(zone, ps, WaWShaderStage.Pixel) : null;
        tabs.TabPages.Add(ShaderPage("Vertex Shader", info.VertexShader, pass.VertexShaderPointer, info.VertexProgram, vertex));
        tabs.TabPages.Add(ShaderPage("Pixel Shader", info.PixelShader, pass.PixelShaderPointer, info.PixelProgram, pixel));
        tabs.TabPages.Add(ArgumentsPage(pass, material, vertex, pixel, zone, applied));
        tabs.TabPages.Add(DeclarationPage(pass));
        tabs.SelectedIndex = initialTab;
        Controls.Add(tabs);
        Controls.Add(new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"Pass offset 0x{pass.FileOffset:X}  •  {pass.Arguments.Count} arguments" +
                $"  •  Custom sampler flags 0x{pass.CustomSamplerFlags:X2}  •  Pass word +0x10  0x{pass.PassWord10:X8}"
        });
        ThemeManager.ApplyTheme(this);
    }

    private static TabPage ShaderPage(string title, string name, uint pointer, WaWShaderProgram? details, WaWCgProgram? cg,
        bool standalone = false)
    {
        var page = new TabPage(title);
        var fields = CreateList(title, ("Property", 235), ("Value", 460));
        Add(standalone ? "Pool slot" : "Pass binding", Pointer(pointer));
        if (details is { } shader)
        {
            Add("Shader name", name.TrimStart(','));
            if (name.StartsWith(','))
                Add("Entry", "Named reference");
            Add("Header offset", $"0x{shader.HeaderOffset:X}");
            Add("Name pointer", Pointer(shader.NamePointer));
            Add("Program pointer", Pointer(shader.ProgramPointer));
            Add("Declared program size", $"{shader.ProgramSize:N0} bytes");
            Add("Program offset", shader.ProgramSize > 0 && shader.ProgramOffset is int offset ? $"0x{offset:X}" : "—");
            if (shader.PixelWord0C is uint word0C)
                Add("Header word +0x0C", $"0x{word0C:X8}");
            if (shader.PixelWord10 is uint word10)
                Add("Header word +0x10", $"0x{word10:X8}");
        }
        else
        {
            Add("Shader body", pointer == 0 ? "Empty binding" : "Unresolved packed shader");
        }
        if (cg == null)
        {
            if (details is { ProgramSize: > 0, ProgramOffset: not null })
                Add("Program layout", "Incomplete or unsupported Cg program");
            page.Controls.Add(fields);
            return page;
        }
        Add("Cg program", $"Revision 6  ·  {cg.InstructionCount} instructions  ·  {cg.RegisterCount} registers");
        Add("Microcode", $"0x{cg.MicrocodeOffset:X}  ·  {cg.MicrocodeSize:N0} bytes");
        Add("Attribute input mask", $"0x{cg.InputMask:X8}");
        if (cg.Vertex is { } vs)
        {
            Add("Instruction slot", vs.InstructionSlot.ToString());
            Add("Output mask", $"0x{vs.OutputMask:X8}");
            Add("Clip mask", $"0x{vs.ClipMask:X8}");
        }
        if (cg.Pixel is { } ps)
        {
            Add("Texture coordinates", $"Input 0x{ps.TexCoordMask:X4}  ·  2D 0x{ps.TexCoord2D:X4}  ·  Centroid 0x{ps.TexCoordCentroid:X4}");
            Add("Partial texture types", $"0x{ps.PartialTextureTypes:X8}");
            Add("Fragment output", $"From H0 {ps.OutputFromH0}  ·  Depth replace {ps.DepthReplace}  ·  Pixel kill {ps.PixelKill}");
        }
        var parameters = CreateList("Cg parameters", ("Index", 45), ("Parameter", 200), ("Semantic", 100),
            ("Resource", 72), ("Register", 65), ("Type", 60), ("Used", 50), ("Shared", 55),
            ("Default", 145), ("Microcode offsets", 135), ("Direction", 75), ("Variability", 80), ("Number", 65));
        foreach (var p in cg.Parameters)
        {
            string embedded = string.Join(", ", p.EmbeddedOffsets.Select(o => $"0x{o:X}"));
            parameters.Items.Add(new ListViewItem([parameters.Items.Count.ToString(), p.Name ?? "—", p.Semantic ?? "—",
                $"0x{p.Resource:X}", p.ResourceIndex < 0 ? "—" : p.ResourceIndex.ToString(), $"0x{p.Type:X}",
                p.Referenced ? "Yes" : "No", p.Shared ? "Yes" : "No",
                p.DefaultValue is { } vector ? FormatVector(vector) : "—", embedded, $"0x{p.Direction:X}",
                $"0x{p.Variability:X}", p.Number.ToString()]));
        }
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(1040, 550), SplitterDistance = 270
        };
        split.Panel1.Controls.Add(fields);
        split.Panel2.Controls.Add(parameters);
        page.Controls.Add(split);
        return page;

        void Add(string key, string value) => fields.Items.Add(new ListViewItem([key, value]));
    }

    private static TabPage DeclarationPage(WaWTechSetPass pass)
    {
        var page = new TabPage("Vertex layout");
        var list = CreateList("Vertex streams", ("Stream", 80), ("Source", 235), ("Source ID", 90), ("Destination register", 165));
        string description = pass.DeclarationPointer == 0 ? "No vertex declaration" :
            $"Unresolved declaration {Pointer(pass.DeclarationPointer)}";
        if (pass.Declaration is { } declaration)
        {
            description = $"{Pointer(pass.DeclarationPointer)}  ·  Zone offset 0x{declaration.FileOffset:X}" +
                $"  ·  Optional source {(declaration.HasOptionalSource ? "yes" : "no")}";
            foreach (var route in declaration.Routes)
                list.Items.Add(new ListViewItem([list.Items.Count.ToString(), route.SourceName,
                    route.Source.ToString(), route.Destination.ToString()]));
        }
        page.Controls.Add(list);
        page.Controls.Add(new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), Text = description });
        return page;
    }

    private TabPage ArgumentsPage(WaWTechSetPass pass, WaWMaterialDetails? material, WaWCgProgram? vertex, WaWCgProgram? pixel,
        byte[] zone, Action<WaWValueEdit>? applied)
    {
        var page = new TabPage("Arguments");
        var grid = CreateList("Shader argument bindings", ("Group", 95), ("Type", 182), ("Destination", 85),
            ("Shader parameter", 178), ("Binding", 320), ("Raw value", 100), ("Offset", 80));
        for (int index = 0; index < pass.Arguments.Count; index++)
        {
            var argument = pass.Arguments[index];
            // Another pass can have edited this same vector since the viewer was opened.
            if (argument.LiteralOffset is int address)
                argument = argument with { Literal = WaWTechSetReader.ReadLiteral(zone, address) };
            string group = index < pass.PerPrimitiveCount ? "Per primitive" :
                index < pass.PerPrimitiveCount + pass.PerObjectCount ? "Per object" : "Stable";
            var program = argument.Stage == WaWShaderStage.Vertex ? vertex : pixel;
            string binding = Binding(argument, material);
            var row = new ListViewItem([group, $"{argument.Type} · {argument.Kind}", argument.Destination.ToString(),
                program?.ParameterName(argument) ?? "—", binding, $"0x{argument.Value:X8}", $"0x{argument.Offset:X}"])
                { ToolTipText = binding };
            row.Tag = argument;
            if (argument.LiteralOffset is int literalOffset)
                row.ToolTipText = $"Vector payload at 0x{literalOffset:X}";
            grid.Items.Add(row);
        }
        page.Controls.Add(grid);
        if (applied != null && pass.Arguments.Any(a => a.LiteralOffset.HasValue))
        {
            grid.HideSelection = false;
            var button = new Button { Text = "Edit literal…", AutoSize = true, Enabled = false };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
            bar.Controls.Add(button);
            page.Controls.Add(bar);
            grid.SelectedIndexChanged += (_, _) => button.Enabled = grid.SelectedItems.Count == 1 &&
                grid.SelectedItems[0].Tag is WaWShaderArgument { Literal: not null };
            button.Click += (_, _) =>
            {
                if (grid.SelectedItems.Count != 1 || grid.SelectedItems[0].Tag is not WaWShaderArgument
                    { Literal: { } vector, LiteralOffset: int offset } selected) return;
                using var dialog = new WaWValueEditDialog($"Shader literal at 0x{offset:X}",
                    "This updates the stored vector for every pass and material that shares it.",
                    [("X", vector.X), ("Y", vector.Y), ("Z", vector.Z), ("W", vector.W)], values =>
                    {
                        var value = new System.Numerics.Vector4(values[0], values[1], values[2], values[3]);
                        applied(WaWValueEditor.SetShaderLiteral(zone, selected, value));
                        foreach (ListViewItem row in grid.Items)
                            if (row.Tag is WaWShaderArgument arg && arg.LiteralOffset == offset)
                            {
                                row.Tag = arg with { Literal = value };
                                row.SubItems[4].Text = FormatVector(value);
                            }
                    });
                dialog.ShowDialog(this);
            };
        }
        page.Controls.Add(new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"Argument pointer {Pointer(pass.ArgumentPointer)}  •  {pass.PerPrimitiveCount} per primitive" +
                $"  •  {pass.PerObjectCount} per object  •  {pass.StableCount} stable"
        });
        return page;
    }

    private static string FormatVector(System.Numerics.Vector4 vector) =>
        FormattableString.Invariant($"{vector.X:R}, {vector.Y:R}, {vector.Z:R}, {vector.W:R}");

    private static string Binding(WaWShaderArgument argument, WaWMaterialDetails? material)
    {
        if (argument.CodeConstant is { } code)
            return $"Constant {code.Index}  ·  First row {code.FirstRow}  ·  Rows {code.RowCount}";
        if (argument.CodeSampler is uint sampler)
            return $"Engine sampler {sampler}";
        if (argument.Literal is { } vector)
            return FormatVector(vector);
        if (argument.MaterialHash is uint hash)
        {
            if (material == null)
                return $"Material hash 0x{hash:X8}";
            var names = argument.Kind == WaWShaderArgumentType.MaterialPixelSampler
                ? material.Textures.Entries.Where(t => t.NameHash == hash)
                    .Select(t => $"{t.Role}  ·  {t.ImageName ?? Pointer(t.ResourcePointer)}")
                : material.Constants.Entries.Where(c => c.NameHash == hash).Select(c => c.Name);
            string binding = string.Join(", ", names);
            return binding.Length > 0 ? binding : "No matching material entry";
        }
        return argument.Type is 1 or 7 ? argument.Value == 0 ? "No literal" : "Unresolved literal" : "Unknown type";
    }

    private static string Pointer(uint value) => value switch
    {
        0 => "None",
        uint.MaxValue => "Inline",
        uint.MaxValue - 1 => "Inline alias",
        _ => $"0x{value:X8}"
    };

    private static ListView CreateList(string title, params (string Name, int Width)[] columns)
    {
        var list = new ListView
        {
            AccessibleName = title, Dock = DockStyle.Fill, View = View.Details, GridLines = true, MultiSelect = false,
            HideSelection = false, FullRowSelect = true, ShowItemToolTips = true
        };
        foreach (var (name, width) in columns)
            list.Columns.Add(name, width);
        return list;
    }
}
