using System.Diagnostics;
using System.Drawing.Imaging;
using System.Numerics;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

internal sealed class WaWEffectPreview : UserControl
{
    private sealed class Viewport : Panel
    {
        public Viewport() { DoubleBuffered = true; ResizeRedraw = true; }
    }

    private readonly Viewport _canvas = new() { Dock = DockStyle.Fill };
    private readonly TrackBar _time = new() { Dock = DockStyle.Bottom, TickStyle = TickStyle.None, AutoSize = false, Height = 25 };
    private readonly Button _play = new() { AutoSize = true, Text = "Pause" };
    private readonly CheckBox _slow = new() { AutoSize = true, Text = "¼ speed", Anchor = AnchorStyles.Left };
    private readonly Label _path = new() { Text = "Straight path (units/s)", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly NumericUpDown _speed = new() { Minimum = 1, Maximum = 4096, Value = 512, Increment = 128,
        Width = 65, Anchor = AnchorStyles.Left, AccessibleName = "Straight path speed in units per second" };
    private readonly Label _status = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
    private readonly Stopwatch _clock = new();
    private readonly Dictionary<(WaWModelImage, bool), Bitmap?> _textures = [];
    private WaWEffectPlayback? _clip;
    private byte[] _zone = [];
    private WaWEffectMaterials? _materials;
    private WaWTrailRenderer? _trails;
    private float _zoom = 1;
    private Vector2 _center, _extent;
    private int _start;
    private string _empty = "";

    public WaWEffectPreview()
    {
        Dock = DockStyle.Fill;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        var restart = new Button { Text = "Restart", AutoSize = true };
        var fit = new Button { Text = "Fit", AutoSize = true };
        bar.Controls.AddRange([_play, restart, fit, _slow, _path, _speed, _status]);
        _speed.ValueChanged += (_, _) => Fit();
        Controls.AddRange([_canvas, _time, bar]);
        _canvas.Paint += Draw;
        _canvas.MouseWheel += (_, e) =>
        {
            _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.2f : 1 / 1.2f), 0.1f, 30);
            _canvas.Invalidate();
        };
        fit.Click += (_, _) => { _zoom = 1; _canvas.Invalidate(); };
        _time.Scroll += (_, _) => Play(false);
        _time.ValueChanged += (_, _) => UpdateFrame();
        _play.Click += (_, _) => Play(!_timer.Enabled);
        _slow.CheckedChanged += (_, _) => Play(_timer.Enabled);
        restart.Click += (_, _) => { _time.Value = 0; Play(true); };
        _timer.Tick += (_, _) =>
        {
            if (_clip != null && Visible)
                _time.Value = (int)((_start + _clock.ElapsedMilliseconds / (_slow.Checked ? 4 : 1)) % (_time.Maximum + 1));
        };
    }

    private void Play(bool running)
    {
        _start = _time.Value;
        _clock.Restart();
        _timer.Enabled = running && _clip?.HasPreview == true;
        _play.Text = _timer.Enabled ? "Pause" : "Play";
    }

    public void ShowEmitters(byte[] zone, WaWEffectMaterials materials, IEnumerable<WaWEffectElement> elements,
        string? empty = null, bool preserveTime = false)
    {
        bool resume = !preserveTime || _timer.Enabled;
        if (!ReferenceEquals(_zone, zone)) ClearTextures();
        _zone = zone;
        _materials = materials;
        _empty = empty ?? "No previewable sprites or trails in this selection. See the emitter list and references.";
        _clip = new WaWEffectPlayback(zone, elements.Select(materials.Resolve));
        _trails?.Dispose();
        _trails = _clip.TrailEmitters > 0 ? new WaWTrailRenderer() : null;
        _path.Visible = _speed.Visible = _trails != null;
        _time.Maximum = Math.Max(350, _clip.Duration + 150) - 1;
        if (!preserveTime) _time.Value = 0;
        _time.Enabled = _play.Enabled = _slow.Enabled = _clip.HasPreview;
        Fit();
        Play(resume);
    }

    private void Fit()
    {
        if (_clip == null) return;
        _zoom = 1;
        var min = Vector2.Zero;
        var max = Vector2.Zero;
        for (int i = 0; i < 24; i++)
        {
            int time = (_clip.Duration - 1) * i / 23;
            foreach (var particle in _clip.Sample(time))
            {
                Include(particle.Position, particle.Radius);
            }
            foreach (var quad in _clip.SampleTrails(time, (int)_speed.Value))
            {
                Include(quad.A.Position);
                Include(quad.B.Position);
                Include(quad.C.Position);
                Include(quad.D.Position);
            }
        }
        _center = (min + max) / 2;
        _extent = Vector2.Max(new Vector2(0.1f), max - min);
        UpdateFrame();

        void Include(Vector3 position, Vector2 radius = default)
        {
            var point = Project(position);
            min = Vector2.Min(min, point - radius);
            max = Vector2.Max(max, point + radius);
        }
    }

    private static Vector2 Project(Vector3 point) => new(point.X * 0.8f - point.Y * 0.6f,
        -point.Z * 0.94f + point.X * 0.2f + point.Y * 0.27f);

    private void UpdateFrame()
    {
        if (_clip == null) return;
        string warning = _clip.Limited ? "  •  Preview capped" : "";
        string trails = _clip.TrailEmitters > 0 ? $"  •  Trails {_clip.TrailEmitters}" : "";
        _status.Text = !_clip.HasPreview ? "" :
            $"{Math.Min(_time.Value, _clip.Duration):N0} / {_clip.Duration:N0} ms  •  Sprite emitters {_clip.SpriteEmitters}{trails}  •  Wheel to zoom{warning}";
        _canvas.Invalidate();
    }

    private void Draw(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        var background = Color.FromArgb(29, 33, 40);
        g.Clear(background);
        var bounds = _canvas.ClientRectangle;
        if (_clip == null || bounds.Width < 1 || bounds.Height < 1) return;
        if (!_clip.HasPreview)
        {
            TextRenderer.DrawText(g, _empty, Font, bounds, Color.Gainsboro,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        float scale = 0.86f * Math.Min(bounds.Width / _extent.X, bounds.Height / _extent.Y) * _zoom;
        var origin = new Vector2(bounds.Width / 2f, bounds.Height / 2f) - _center * scale;
        bool missing = _trails?.Draw(g, bounds.Size, background, _clip.SampleTrails(_time.Value, (int)_speed.Value),
            point => origin + Project(point) * scale, Decode) == true;
        using var axis = new Pen(Color.FromArgb(60, 70, 85));
        g.DrawLine(axis, origin.X - 6, origin.Y, origin.X + 6, origin.Y);
        g.DrawLine(axis, origin.X, origin.Y - 6, origin.X, origin.Y + 6);
        using var attributes = new ImageAttributes();
        var tint = new ColorMatrix();
        int count = 0;
        foreach (var particle in _clip.Sample(_time.Value))
        {
            var point = origin + Project(particle.Position) * scale;
            var size = particle.Radius * scale;
            if (size.X < 0.2f || size.Y < 0.2f || size.X > 16000 || size.Y > 16000 || particle.Color.W <= 0) continue;
            if (++count > 384) break;
            g.TranslateTransform(point.X, point.Y);
            g.RotateTransform(particle.Rotation * (180 / MathF.PI));
            int x = (int)MathF.Ceiling(size.X), y = (int)MathF.Ceiling(size.Y);
            var rect = new Rectangle(-x, -y, x * 2, y * 2);
            if (particle.Image is { } image && Texture(image, particle.Additive) is { } bitmap)
            {
                var color = particle.Color;
                tint.Matrix00 = color.X;
                tint.Matrix11 = color.Y;
                tint.Matrix22 = color.Z;
                tint.Matrix33 = color.W;
                attributes.SetColorMatrix(tint);
                float w = (float)bitmap.Width / particle.Columns, h = (float)bitmap.Height / particle.Rows;
                g.DrawImage(bitmap, rect, particle.Frame % particle.Columns * w, particle.Frame / particle.Columns * h,
                    w, h, GraphicsUnit.Pixel, attributes);
            }
            else
            {
                missing = true;
                g.DrawRectangle(Pens.LightSlateGray, rect);
            }
            g.ResetTransform();
        }
        string caption = (_trails == null ? "Sprite preview" : "Simulated straight path") +
            (missing ? "  •  Outlines indicate unavailable textures" : "") +
            (count > 384 ? "  •  Draw limit reached" : "");
        TextRenderer.DrawText(g, caption, Font, new Point(9, 8), Color.LightSteelBlue);
    }

    private WaWModelTexture? Decode(WaWModelImage image) => _materials?.Texture(image) ?? image.DecodeBaseMip(_zone);

    private Bitmap? Texture(WaWModelImage image, bool additive)
    {
        if (!_textures.TryGetValue((image, additive), out var bitmap))
            _textures[(image, additive)] = bitmap = Decode(image) is { } decoded
                ? WaWTextureBitmap.Create(decoded, additive) : null;
        return bitmap;
    }

    private void ClearTextures()
    {
        foreach (var bitmap in _textures.Values) bitmap?.Dispose();
        _textures.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _trails?.Dispose(); ClearTextures(); }
        base.Dispose(disposing);
    }
}
