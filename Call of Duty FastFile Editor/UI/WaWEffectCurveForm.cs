using System.Drawing.Drawing2D;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWEffectCurveForm : Form
{
    public WaWValueEdit? Result { get; private set; }

    public WaWEffectCurveForm(byte[] zone, WaWAssetRange asset, int index, WaWEffectMaterials materials,
        Action<WaWFixedCurveEdit>? applyFixed = null)
    {
        var curves = new WaWEffectCurves(zone, asset, index);
        Text = $"Particle curves – {asset.Name} · emitter {index}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(960, 760);
        MinimumSize = new Size(800, 580);
        var preview = new WaWEffectPreview();
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = new Size(900, 680), SplitterDistance = 315, Panel1MinSize = 140, Panel2MinSize = 240 };
        split.Panel1.Controls.Add(preview);
        var graph = new CurvePlot { Dock = DockStyle.Fill, AccessibleName = "Samples over particle lifetime" };
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        var channel = new ComboBox { AccessibleName = "Curve", DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        var channels = Enum.GetValues<WaWCurveChannel>().Where(c => curves.Count(c) > 0).ToArray();
        string[] names = ["Red", "Green", "Blue", "Alpha (opacity)", "Width", "Height",
            "Local velocity X", "Local velocity Y", "Local velocity Z", "World velocity X", "World velocity Y", "World velocity Z"];
        foreach (var c in channels) channel.Items.Add(names[(int)c]);
        channel.SelectedIndex = 0;
        var variation = new CheckBox { Text = "Variation", AutoSize = true, Anchor = AnchorStyles.Left };
        var sample = new NumericUpDown { Minimum = 1, Width = 60, AccessibleName = "Sample number" };
        var value = new TextBox { Width = 105, AccessibleName = "Sample value" };
        var color = new Button { Text = "Pick color…", AutoSize = true };
        var both = new CheckBox { Text = "Both colors", AutoSize = true, Anchor = AnchorStyles.Left };
        var hint = new Label { AutoSize = true, Padding = new Padding(8, 3, 4, 4), Dock = DockStyle.Bottom };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(4) };
        var apply = new Button { Text = "Apply curves", AutoSize = true, Enabled = false };
        var reset = new Button { Text = "Reset all", AutoSize = true, Enabled = false };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        CancelButton = cancel;
        footer.Controls.AddRange([cancel, apply, reset]);
        tools.Controls.AddRange([new Label { Text = "Curve", AutoSize = true, Anchor = AnchorStyles.Left },
            channel, variation, new Label { Text = "Sample", AutoSize = true, Anchor = AnchorStyles.Left },
            sample, new Label { Text = "Value", AutoSize = true, Anchor = AnchorStyles.Left }, value, color, both]);
        split.Panel2.Controls.AddRange([graph, tools, hint]);
        Controls.AddRange([split, footer]);

        WaWCurveChannel Channel() => channels[channel.SelectedIndex];
        int Index() => (int)sample.Value - 1;
        bool changing = false;
        var refresh = new System.Windows.Forms.Timer { Interval = 90 };
        Disposed += (_, _) => refresh.Dispose();
        refresh.Tick += (_, _) =>
        {
            refresh.Stop();
            preview.ShowEmitters(zone, materials, [curves.Preview], preserveTime: true);
        };
        void ShowSelection(bool fit)
        {
            changing = true;
            var c = Channel();
            bool rgba = c <= WaWCurveChannel.Alpha;
            color.Visible = both.Visible = rgba;
            variation.Enabled = !rgba || !both.Checked;
            if (!variation.Enabled) variation.Checked = false;
            sample.Maximum = curves.Count(c);
            var points = Enumerable.Range(0, curves.Count(c)).Select(i => curves.Get(c, variation.Checked, i)).ToArray();
            value.Text = points[Index()].ToString("R");
            double fraction = Index() / (double)Math.Max(1, points.Length - 1);
            hint.Text = $"Drag or enter a value.  •  {fraction:P1} of lifetime ({fraction * curves.Preview.Lifetime.Base:G4} ms at base)  •  " +
                (rgba ? "0–255 per channel. Alpha 0 is transparent." : c <= WaWCurveChannel.Height ?
                    "Variation adds to the base size." : "Stored velocity per interval. Displacement updates automatically.");
            graph.Display(points, Index(), rgba, fit);
            apply.Enabled = curves.Changed;
            changing = false;
        }
        void Put(WaWCurveChannel c, float v)
        {
            curves.Set(c, variation.Checked, Index(), v);
            if (both.Checked && c <= WaWCurveChannel.Alpha) curves.Set(c, !variation.Checked, Index(), v);
        }
        void Edited()
        {
            reset.Enabled = apply.Enabled = curves.Changed;
            refresh.Start();
        }
        void SetValue(float v, bool typed)
        {
            try
            {
                var c = Channel();
                if (!typed && c <= WaWCurveChannel.Alpha) v = MathF.Round(v);
                if (!typed && !variation.Checked && c is WaWCurveChannel.Width or WaWCurveChannel.Height)
                    v = Math.Max(0, v);
                Put(c, v);
                Edited();
                ShowSelection(typed);
            }
            catch (InvalidDataException error)
            {
                if (!typed) ShowSelection(false);
                apply.Enabled = false;
                hint.Text = error.Message;
            }
        }
        void MatchColors()
        {
            both.Checked = curves.Preview.AppearanceCount > 0 && Enumerable.Range(0, curves.Preview.AppearanceCount).All(i =>
            {
                var pair = curves.Preview.ReadAppearance(zone, i);
                return pair.Base.Rgba == pair.Variation.Rgba;
            });
        }
        MatchColors();
        channel.SelectedIndexChanged += (_, _) => ShowSelection(true);
        variation.CheckedChanged += (_, _) => { if (!changing) ShowSelection(true); };
        both.CheckedChanged += (_, _) => ShowSelection(true);
        sample.ValueChanged += (_, _) => { if (!changing) ShowSelection(false); };
        value.TextChanged += (_, _) => { if (!changing) apply.Enabled = true; };
        graph.Selected += i => sample.Value = i + 1;
        graph.Dragged += v => SetValue(v, false);
        graph.MouseUp += (_, _) => ShowSelection(true);
        value.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            graph.Focus();
        };
        value.Leave += (_, _) =>
        {
            if (value.Text == curves.Get(Channel(), variation.Checked, Index()).ToString("R"))
            {
                apply.Enabled = curves.Changed;
                return;
            }
            SetValue(WaWValueEditDialog.TryValue(value, out float v) ? v : float.NaN, true);
        };
        color.Click += (_, _) =>
        {
            int Byte(WaWCurveChannel c) => (int)curves.Get(c, variation.Checked, Index());
            using var picker = new ColorDialog { FullOpen = true,
                Color = Color.FromArgb(Byte(WaWCurveChannel.Red), Byte(WaWCurveChannel.Green), Byte(WaWCurveChannel.Blue)) };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            Put(WaWCurveChannel.Red, picker.Color.R);
            Put(WaWCurveChannel.Green, picker.Color.G);
            Put(WaWCurveChannel.Blue, picker.Color.B);
            Edited();
            ShowSelection(false);
        };
        reset.Click += (_, _) =>
        {
            curves.Reset();
            MatchColors();
            Edited();
            ShowSelection(true);
        };
        apply.Click += (_, _) =>
        {
            try
            {
                UseWaitCursor = true;
                if (applyFixed != null) applyFixed(curves.FixedEdit());
                else Result = curves.Apply(zone);
                DialogResult = DialogResult.OK;
            }
            catch (InvalidDataException error)
            {
                MessageBox.Show(this, error.Message, "Cannot apply curves", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { UseWaitCursor = false; }
        };
        ThemeManager.ApplyTheme(this);
        ShowSelection(true);
        preview.ShowEmitters(zone, materials, [curves.Preview]);
    }

    private sealed class CurvePlot : Control
    {
        public event Action<int>? Selected;
        public event Action<float>? Dragged;
        private float[] _values = [];
        private double _min, _max;
        private int _selected;
        private bool _dragging;
        private Rectangle Plot => new(85, 15, Math.Max(1, Width - 112), Math.Max(1, Height - 48));

        public CurvePlot()
        {
            DoubleBuffered = ResizeRedraw = true;
            Cursor = Cursors.Cross;
        }

        public void Display(float[] values, int selected, bool rgba, bool fit)
        {
            _values = values;
            _selected = selected;
            if (fit)
            {
                _min = 0;
                _max = 255;
                if (!rgba)
                {
                    var finite = values.Where(float.IsFinite).DefaultIfEmpty().ToArray();
                    _min = Math.Min(0, finite.Min());
                    _max = Math.Max(0, finite.Max());
                    double pad = _max > _min ? (_max - _min) * 0.2 : 1;
                    _min -= pad;
                    _max += pad;
                }
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(ThemeManager.Canvas);
            if (_values.Length == 0 || _max <= _min) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = Plot;
            using var grid = new Pen(ThemeManager.Border);
            using var line = new Pen(ThemeManager.Accent, 2);
            using var fill = new SolidBrush(ThemeManager.Accent);
            using var marker = new SolidBrush(ThemeManager.Canvas);
            for (int i = 0; i <= 4; i++)
            {
                int x = r.Left + r.Width * i / 4, y = r.Bottom - r.Height * i / 4;
                g.DrawLine(grid, r.Left, y, r.Right, y);
                g.DrawLine(grid, x, r.Top, x, r.Bottom);
                double tick = _min + (_max - _min) * i / 4;
                if (_min == 0 && _max == 255) tick = Math.Round(tick);
                TextRenderer.DrawText(g, tick.ToString("G4"), Font,
                    new Rectangle(0, y - 11, r.Left - 6, 22), ThemeManager.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, $"{25 * i}%", Font, new Point(x - 13, r.Bottom + 8), ThemeManager.Text);
            }
            var points = _values.Select((v, i) => new PointF(r.Left + r.Width * (i / (float)Math.Max(1, _values.Length - 1)),
                r.Bottom - (float)((float.IsFinite(v) ? v - _min : 0) / (_max - _min)) * r.Height)).ToArray();
            if (points.Length > 1) g.DrawLines(line, points);
            foreach (var p in points) g.FillEllipse(fill, p.X - 3, p.Y - 3, 6, 6);
            var active = points[_selected];
            g.FillEllipse(marker, active.X - 6, active.Y - 6, 12, 12);
            g.DrawEllipse(line, active.X - 6, active.Y - 6, 12, 12);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _values.Length == 0 || !Rectangle.Inflate(Plot, 8, 8).Contains(e.Location)) return;
            Focus();
            int i = (int)Math.Round(Math.Clamp((e.X - Plot.Left) / (double)Plot.Width, 0, 1) * (_values.Length - 1));
            Selected?.Invoke(i);
            _dragging = Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && Capture && e.Button == MouseButtons.Left)
                Dragged?.Invoke((float)(_min + (_max - _min) * Math.Clamp((Plot.Bottom - e.Y) / (double)Plot.Height, 0, 1)));
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            _dragging = false;
            base.OnMouseCaptureChanged(e);
        }
    }
}
