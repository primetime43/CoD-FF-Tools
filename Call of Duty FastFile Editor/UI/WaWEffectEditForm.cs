using Call_of_Duty_FastFile_Editor.Services;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWEffectEditForm : Form
{
    public WaWAssetRange Result { get; private set; }

    public WaWEffectEditForm(byte[] zone, WaWAssetRange asset, WaWEffectElement element, WaWEffectMaterials materials,
        Func<WaWAssetRange, WaWEffectElement, WaWAssetRange> apply)
    {
        Text = $"Edit emitter {element.Index} – {asset.Name}";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(650, 560);
        Size = new Size(740, 740);
        var preview = new WaWEffectPreview();
        var fields = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 4, AutoSize = true, Padding = new Padding(6) };
        var applyButton = new Button { Text = "Apply changes", AutoSize = true };
        var reset = new Button { Text = "Reset", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        CancelButton = cancel;
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.AddRange([cancel, applyButton, reset]);
        var hint = new Label { Text = "Variation adds a random amount from zero to the value entered. Use File > Save after applying.",
            Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 2, 4, 6) };
        Controls.AddRange([preview, fields, hint, footer]);

        var delay = Field("Delay (ms)", element.Delay.Base);
        var delayRange = Field("Variation (ms)", element.Delay.Amplitude);
        var life = Field("Lifetime (ms)", element.Lifetime.Base);
        var lifeRange = Field("Variation (ms)", element.Lifetime.Amplitude);
        bool loop = element.Group == WaWEffectElementGroup.Looping;
        NumericUpDown? first = null, second = null;
        if (element.Group != WaWEffectElementGroup.Emission)
        {
            first = Field(loop ? "Interval (ms)" : "Burst count", element.LoopInterval ?? element.SpawnCount);
            second = Field(loop ? "Repeat count" : "Variation", element.RepeatCount ?? element.SpawnVariation);
        }
        var motion = new List<TextBox>();
        MotionRange("Origin X", element.Origin.X);
        MotionRange("Origin Y", element.Origin.Y);
        MotionRange("Origin Z", element.Origin.Z);
        MotionRange("Gravity", element.Gravity);
        MotionField("Cull radius", element.CullRadius);
        MotionField("Wind influence", element.WindInfluence);
        MotionRange("Offset radius", element.OffsetRadius);
        MotionRange("Offset height", element.OffsetHeight);
        MotionRange("Initial rotation", element.InitialRotation);
        string instructions = hint.Text;
        WaWEffectElement draft = element;
        void RefreshDraft()
        {
            var values = new float[motion.Count];
            for (int i = 0; i < motion.Count; i++)
            {
                if (WaWValueEditDialog.TryValue(motion[i], out values[i])) continue;
                hint.Text = $"Enter a finite number for {motion[i].AccessibleName}.";
                applyButton.Enabled = false;
                reset.Enabled = true;
                return;
            }
            hint.Text = instructions;
            draft = element with
            {
                Origin = new(new(values[0], values[1]), new(values[2], values[3]), new(values[4], values[5])),
                Gravity = new(values[6], values[7]),
                CullRadius = values[8],
                WindInfluence = values[9],
                OffsetRadius = new(values[10], values[11]),
                OffsetHeight = new(values[12], values[13]),
                InitialRotation = new(values[14], values[15]),
                Delay = new((int)delay.Value, (int)delayRange.Value),
                Lifetime = new((int)life.Value, (int)lifeRange.Value)
            };
            if (first != null && second != null)
                draft = loop ? draft with { LoopInterval = (int)first.Value, RepeatCount = (int)second.Value }
                    : draft with { SpawnCount = (int)first.Value, SpawnVariation = (int)second.Value };
            applyButton.Enabled = reset.Enabled = draft != element;
            preview.ShowEmitters(zone, materials, [draft]);
        }
        foreach (var input in fields.Controls.OfType<NumericUpDown>())
            input.ValueChanged += (_, _) => RefreshDraft();
        foreach (var input in motion) input.TextChanged += (_, _) => RefreshDraft();
        reset.Click += (_, _) =>
        {
            foreach (var input in fields.Controls.OfType<NumericUpDown>()) input.Value = (int)input.Tag!;
            foreach (var input in motion) input.Text = (string)input.Tag!;
        };
        applyButton.Click += (_, _) =>
        {
            try
            {
                UseWaitCursor = true;
                Result = apply(asset, draft);
                DialogResult = DialogResult.OK;
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(this, error.Message, "Cannot apply effect", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { UseWaitCursor = false; }
        };
        RefreshDraft();

        void MotionRange(string label, WaWEffectRange range)
        {
            MotionField(label, range.Base);
            MotionField($"{label} variation", range.Amplitude);
        }

        void MotionField(string label, float value)
        {
            fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
            var input = new TextBox { Text = value.ToString("R"), Width = 128, AccessibleName = label };
            input.Tag = input.Text;
            motion.Add(input);
            fields.Controls.Add(input);
        }

        NumericUpDown Field(string label, int value)
        {
            fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
            var input = new NumericUpDown { Minimum = Math.Min(0, value), Maximum = int.MaxValue, Value = value,
                Tag = value, Width = 128, AccessibleName = label, ThousandsSeparator = true };
            fields.Controls.Add(input);
            return input;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ThemeManager.ApplyTheme(this);
    }
}
