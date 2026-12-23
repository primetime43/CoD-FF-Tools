using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;
using static Call_of_Duty_FastFile_Editor.Models.TechSetAsset;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWShaderPassViewerForm : Form
{
    public WaWShaderPassViewerForm(string technique, int passIndex, TechniquePassInfo info, WaWTechSetPass pass,
        int initialTab)
    {
        Text = $"Rendering pass {passIndex} – {technique}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(900, 570);
        MinimumSize = new Size(600, 360);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(ShaderPage("Vertex Shader", info.VertexShader, pass.VertexShaderPointer, info.VertexProgram));
        tabs.TabPages.Add(ShaderPage("Pixel Shader", info.PixelShader, pass.PixelShaderPointer, info.PixelProgram));
        tabs.TabPages.Add(ArgumentsPage(pass));
        tabs.SelectedIndex = initialTab;
        Controls.Add(tabs);
        Controls.Add(new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"Pass offset 0x{pass.FileOffset:X}  •  Vertex declaration {info.VertexDeclaration}  •  {pass.Arguments.Count} arguments"
        });
        ThemeManager.ApplyTheme(this);
    }

    private static TabPage ShaderPage(string title, string name, uint pointer, WaWShaderProgram? details)
    {
        var page = new TabPage(title);
        var fields = CreateList(title, ("Property", 235), ("Value", 460));
        Add("Pass binding", Pointer(pointer));
        if (details is { } shader)
        {
            Add("Shader name", name.TrimStart(','));
            if (name.StartsWith(','))
                Add("Entry", "Named reference");
            Add("Header offset", $"0x{shader.HeaderOffset:X}");
            Add("Name pointer", Pointer(shader.NamePointer));
            Add("Program pointer", Pointer(shader.ProgramPointer));
            Add("Declared program size", $"{shader.ProgramSize:N0} bytes");
            Add("Verified bytecode offset", shader.ProgramSize > 0 && shader.ProgramOffset is int offset ? $"0x{offset:X}" : "—");
            if (shader.PixelWord0C is uint word0C)
                Add("Header word +0x0C", $"0x{word0C:X8}");
            if (shader.PixelWord10 is uint word10)
                Add("Header word +0x10", $"0x{word10:X8}");
        }
        else
        {
            Add("Shader body", pointer == 0 ? "Empty binding" : "Unresolved packed shader");
        }
        page.Controls.Add(fields);
        return page;

        void Add(string key, string value) => fields.Items.Add(new ListViewItem([key, value]));
    }

    private static TabPage ArgumentsPage(WaWTechSetPass pass)
    {
        var page = new TabPage("Arguments");
        var grid = CreateList("Shader argument bindings", ("Group", 125), ("Type", 135), ("Destination", 90),
            ("Raw value", 100), ("Inline vector", 220), ("Offset", 100));
        for (int index = 0; index < pass.Arguments.Count; index++)
        {
            var argument = pass.Arguments[index];
            string group = index < pass.PerPrimitiveCount ? "Per primitive" :
                index < pass.PerPrimitiveCount + pass.PerObjectCount ? "Per object" : "Stable";
            string type = argument.Type is 1 or 7 ? $"{argument.Type} · Literal constant" : argument.Type.ToString();
            string literal = argument.Literal is { } vector
                ? FormattableString.Invariant($"{vector.X:R}, {vector.Y:R}, {vector.Z:R}, {vector.W:R}")
                : "—";
            var row = new ListViewItem([group, type, argument.Destination.ToString(),
                $"0x{argument.Value:X8}", literal, $"0x{argument.Offset:X}"]);
            if (argument.LiteralOffset is int literalOffset)
                row.ToolTipText = $"Vector payload at 0x{literalOffset:X}";
            grid.Items.Add(row);
        }
        page.Controls.Add(grid);
        page.Controls.Add(new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = $"Argument pointer {Pointer(pass.ArgumentPointer)}  •  {pass.PerPrimitiveCount} per primitive" +
                $"  •  {pass.PerObjectCount} per object  •  {pass.StableCount} stable"
        });
        return page;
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
