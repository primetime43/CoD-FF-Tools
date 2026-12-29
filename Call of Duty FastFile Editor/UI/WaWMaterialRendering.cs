using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed partial class WaWMaterialViewerForm
{
    private Control RenderStates(WaWMaterialDetails material, byte[] zone, Action<WaWMaterialEdit>? applied,
        Action<int, int, int>? applySettings)
    {
        var settings = material.Settings;
        var states = CreateList("Render states", ("State", 50), ("Technique slots", 225), ("Cull", 65),
            ("Depth test", 95), ("Write depth", 90), ("Blend", 110), ("Pointer", 100), ("Word 0", 100), ("Word 1", 100));
        var details = CreateList("Rendering settings", ("Setting", 190), ("Value", 735));
        void Add(string name, string value) => details.Items.Add(new ListViewItem([name, value]));
        void ShowSettings()
        {
            details.Items.Clear();
            if (states.SelectedItems.Count == 1 && states.SelectedItems[0].Tag is WaWMaterialState state)
            {
                if (state.Words is { } bits)
                {
                    Add("Color blend", Blend(bits.ColorBlend));
                    Add("Alpha blend", Blend(bits.AlphaBlend));
                    Add("Alpha test", bits.AlphaTest switch
                    {
                        WaWAlphaTest.GreaterThanZero => "Alpha > 0",
                        WaWAlphaTest.Below128 => "Alpha < 128",
                        WaWAlphaTest.AtLeast128 => "Alpha ≥ 128",
                        _ => bits.AlphaTest.ToString()
                    });
                    Add("Write channels", (bits.WriteColor, bits.WriteAlpha) switch
                    {
                        (true, true) => "RGB and alpha", (true, false) => "RGB",
                        (false, true) => "Alpha", _ => "None"
                    });
                    Add("Rasterization", bits.Wireframe ? "Wireframe" : "Solid");
                    Add("Polygon offset", bits.PolygonOffset.ToString());
                    Add("Front stencil", Stencil(bits.FrontStencil));
                    Add("Back stencil", Stencil(bits.BackStencil));
                }
                else
                    Add("State data", state.Pointer == 0 ? "No state bound" : "Shared state could not be resolved");
            }
            Add("State flags", $"{settings.StateFlags}  (0x{(byte)settings.StateFlags:X2})");
            Add("Camera region", settings.CameraRegion.ToString());
            Add("Sort key", settings.SortKey.ToString());
            Add("Atlas (rows × columns)", $"{settings.AtlasRows} × {settings.AtlasColumns}");
            Add("Game flags", $"0x{settings.GameFlags:X2}");
            Add("Draw surface", $"0x{settings.DrawSurface:X16}");
            Add("Surface type bits", $"0x{settings.SurfaceTypeBits:X8}");
            Add("Surface word +0x14", $"0x{settings.SurfaceMetadata:X8}");
            var missing = Enumerable.Range(0, settings.StateIndices.Count)
                .Where(i => settings.StateIndex(i) >= material.States.Entries.Count);
            if (missing.Any())
                Add("Unavailable state for slots", string.Join(", ", missing));
        }

        for (int index = 0; index < material.States.Entries.Count; index++)
        {
            var state = material.States.Entries[index];
            var bits = state.Words;
            var slots = Enumerable.Range(0, settings.StateIndices.Count).Where(i => settings.StateIndex(i) == index);
            string slotNames = string.Join(", ", slots);
            states.Items.Add(new ListViewItem([index.ToString(), slotNames, bits?.Cull.ToString() ?? "—",
                bits?.DepthTest.ToString() ?? "—", bits == null ? "—" : bits.Value.WriteDepth ? "Yes" : "No",
                bits?.ColorBlend.Operation.ToString() ?? "—", material.NativePlatform == Platform.PS3 ? Pointer(state.Pointer) : "Inline",
                bits is { } w ? $"0x{w.Word0:X8}" : "—", bits is { } b ? $"0x{b.Word1:X8}" : "—"])
                { Tag = state, ToolTipText = $"Technique slots  {slotNames}" });
        }

        var split = new SplitContainer
        {
            Orientation = Orientation.Horizontal, Dock = DockStyle.Fill, Size = new Size(960, 490), SplitterDistance = 160
        };
        split.Panel1.Controls.Add(states);
        if (applySettings != null || applied != null && WaWMaterialEditor.CanEditSettings(material))
        {
            var button = new Button { Text = "Edit sort key and atlas…", AutoSize = true };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            bar.Controls.Add(button);
            split.Panel1.Controls.Add(bar);
            button.Click += (_, _) =>
            {
                using var dialog = new WaWValueEditDialog($"Rendering – {material.Name}",
                    (applySettings != null ? "Use a sort key from 0 to 63 and atlas dimensions from 0 to 255." :
                        "Use whole numbers from 0 to 255.") + " Set both atlas dimensions to zero for no atlas. All uses of this material will change.",
                    [("Sort key", settings.SortKey), ("Atlas rows", settings.AtlasRows), ("Atlas columns", settings.AtlasColumns)],
                    values =>
                    {
                        if (values.Any(v => v != MathF.Truncate(v) || v < 0 || v > 255))
                            throw new InvalidDataException("Enter whole numbers from 0 to 255.");
                        if (applySettings != null)
                        {
                            applySettings((int)values[0], (int)values[1], (int)values[2]);
                            settings = material.Settings;
                            return;
                        }
                        var result = WaWMaterialEditor.SetSettings(zone, material, (int)values[0], (int)values[1], (int)values[2]);
                        applied!(result);
                        material = result.References.AssetRanges.SelectMany(r => r.MaterialDetails ?? [])
                            .First(m => m.Offset == material.Offset);
                        settings = material.Settings;
                    });
                if (dialog.ShowDialog(this) == DialogResult.OK) ShowSettings();
            };
        }
        split.Panel2.Controls.Add(details);
        states.SelectedIndexChanged += (_, _) => ShowSettings();
        if (states.Items.Count > 0)
            states.Items[0].Selected = true;
        ShowSettings();
        return split;

        static string Blend(WaWBlend value) => value.Operation == WaWBlendOperation.Disabled ? "Disabled" :
            $"{value.Operation}  ·  Source {value.Source}  ·  Destination {value.Destination}";
        static string Stencil(WaWStencil value) => !value.Enabled ? "Disabled" :
            $"Test {value.Test}  ·  Pass {value.Pass}  ·  Fail {value.Fail}  ·  Depth fail {value.DepthFail}";
    }

    private static string Sampling(WaWSamplerState state)
    {
        string clamp = (state.ClampU ? "U" : "") + (state.ClampV ? "V" : "") + (state.ClampW ? "W" : "");
        return $"{state.Filter}  ·  Mips {state.MipFilter}  ·  {(clamp.Length > 0 ? $"Clamp {clamp}" : "Wrap")}  (0x{state.Value:X2})";
    }
}
