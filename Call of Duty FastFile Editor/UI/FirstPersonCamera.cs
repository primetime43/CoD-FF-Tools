using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Shared by first-person sessions in the same rendered map.</summary>
internal sealed class FirstPersonSettings
{
    public static ReadOnlySpan<float> Speeds => [0.25f, 0.5f, 1, 2, 4, 8];
    public int SpeedIndex { get; set; } = 2;
    public float Speed => Speeds[SpeedIndex];
    public float Sensitivity { get; set; } = 0.003f;
    public bool FlyAlongView { get; set; }

    public static void ConfigureCamera(ToolStripDropDownButton camera, FirstPersonSettings settings, Action updateControls, Action focus)
    {
        var speedMenu = new ToolStripMenuItem("Movement speed");
        var sensitivityMenu = new ToolStripMenuItem("Mouse sensitivity");
        var fly = new ToolStripMenuItem("Fly in view direction") { CheckOnClick = true,
            ToolTipText = "Turn on to climb or dive with W and S. Turn off to keep movement level." };
        camera.DropDownItems.AddRange(new ToolStripItem[] { speedMenu, sensitivityMenu, fly });
        for (int i = 0; i < FirstPersonSettings.Speeds.Length; i++)
        {
            int index = i;
            var item = new ToolStripMenuItem($"{FirstPersonSettings.Speeds[i]}×");
            item.Click += (_, _) =>
            {
                settings.SpeedIndex = index;
                updateControls();
                focus();
            };
            speedMenu.DropDownItems.Add(item);
        }
        foreach (var (label, sensitivity) in new[] { ("Low", 0.0015f), ("Medium", 0.003f), ("High", 0.005f) })
        {
            var item = new ToolStripMenuItem(label) { Tag = sensitivity };
            item.Click += (_, _) => { settings.Sensitivity = sensitivity; focus(); };
            sensitivityMenu.DropDownItems.Add(item);
        }
        fly.CheckedChanged += (_, _) => { settings.FlyAlongView = fly.Checked; focus(); };
        camera.DropDownOpening += (_, _) =>
        {
            for (int i = 0; i < speedMenu.DropDownItems.Count; i++)
                ((ToolStripMenuItem)speedMenu.DropDownItems[i]).Checked = i == settings.SpeedIndex;
            foreach (ToolStripMenuItem item in sensitivityMenu.DropDownItems)
                item.Checked = item.Tag is float value && value == settings.Sensitivity;
        };
    }
}

internal sealed class FirstPersonMode : ToolStripComboBox
{
    private readonly Func<CollisionMapPreviewControl.CollisionPreview?> _viewport;
    private bool _syncing;

    public FirstPersonMode(Func<CollisionMapPreviewControl.CollisionPreview?> viewport)
    {
        _viewport = viewport;
        AccessibleName = "Movement mode";
        ToolTipText = "Walk on collision surfaces and test barriers, or fly freely through the scene.";
        DropDownStyle = ComboBoxStyle.DropDownList;
        AutoSize = false;
        Width = 74;
        Available = false;
        Items.AddRange(["Fly", "Walk"]);
        SelectedIndex = 0;
        SelectedIndexChanged += (_, _) =>
        {
            if (_syncing || viewport() is not { FirstPerson: { } camera } view) return;
            camera.SetWalking(SelectedIndex == 1);
            view.Focus();
        };
    }

    public void Sync()
    {
        var camera = _viewport()?.FirstPerson;
        Available = camera != null;
        Enabled = camera?.CanWalk == true;
        _syncing = true;
        SelectedIndex = camera?.Walking == true ? 1 : 0;
        _syncing = false;
    }
}

/// <summary>First-person preview in WaW's Z-up coordinate system. Never writes to map entities.</summary>
internal sealed class FirstPersonCamera : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly HashSet<Keys> _held = [];
    private readonly Stopwatch _elapsed = new();
    private readonly Vector3 _start;
    private readonly float _startYaw, _startPitch;
    private readonly Action _redraw;
    private Vector3 _eye;
    private float _yaw, _pitch;
    private int _wheelDelta;
    public FirstPersonSettings Settings { get; }
    private readonly Func<WaWWalkWorld>? _walkWorld;
    public bool CanWalk => _walkWorld != null;
    public bool Walking { get; private set; }
    public event Action? ModeChanged;
    public WaWWalkHit? Hit { get; private set; }
    private Vector3 _blockedDirection;
    public event Action? HitChanged;

    public void ClearHit() => SetHit(null);

    private void SetHit(WaWWalkHit? hit)
    {
        if (Hit == hit) return;
        Hit = hit;
        HitChanged?.Invoke();
    }

    // Explicit inspection across tabs keeps the view of the obstruction. Each
    // camera still owns its settings, spawn, input state and redraw callback.
    public void CopyViewFrom(FirstPersonCamera source)
    {
        Stop();
        ClearHit();
        (_eye, _yaw, _pitch) = (source._eye, source._yaw, source._pitch);
        Walking = source.Walking && CanWalk;
        ModeChanged?.Invoke();
        _redraw();
    }

    public void SetWalking(bool enabled)
    {
        Stop();
        ClearHit();
        var landed = _eye;
        string reason = "No clear standing position here. Fly closer to open ground and select Walk again.";
        try
        {
            Walking = enabled && _walkWorld != null && _walkWorld().TryLand(_eye, out landed);
        }
        catch (InvalidDataException error)
        {
            Walking = false;
            reason = error.Message;
        }
        if (Walking) _eye = landed;
        ModeChanged?.Invoke();
        _redraw();
        if (enabled && !Walking)
            MessageBox.Show(reason, "Stayed in Fly mode", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public FirstPersonCamera(MapEntity? selected, IReadOnlyList<MapEntity> entities,
        WaWMapScene scene, (Vector3 Min, Vector3 Max) bounds, Action redraw, FirstPersonSettings settings,
        Func<WaWWalkWorld>? walkWorld = null)
    {
        _walkWorld = walkWorld;
        Settings = settings;
        _redraw = redraw;
        _timer.Tick += (_, _) => Move();
        var center = bounds.Min / 2 + bounds.Max / 2;
        // Prefer an oriented multiplayer spawn over a spectator start.
        var spawn = selected ?? entities.FirstOrDefault(e => e.ClassName == "mp_dm_spawn" && e.TryGetOrigin(out _))
            ?? entities.FirstOrDefault(e => e.ClassName == "info_player_start" && e.TryGetOrigin(out _))
            ?? entities.FirstOrDefault(e => e.ClassName.StartsWith("mp_", StringComparison.OrdinalIgnoreCase) &&
                e.ClassName.Contains("_spawn", StringComparison.OrdinalIgnoreCase) && e.TryGetOrigin(out _));
        if (spawn != null && spawn.TryGetOrigin(out var position))
        {
            _start = EyeAboveFloor(scene, position);
            string? angle = spawn.Properties.GetValueOrDefault("angles")?
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1)
                ?? spawn.Properties.GetValueOrDefault("angle");
            _startYaw = float.TryParse(angle, NumberStyles.Float, CultureInfo.InvariantCulture, out float degrees)
                && float.IsFinite(degrees) && degrees is not (-1 or -2)
                ? (degrees % 360) * (MathF.PI / 180)
                : MathF.Atan2(center.Y - position.Y, center.X - position.X);
        }
        else
        {
            _start = new Vector3(center.X, bounds.Min.Y, bounds.Max.Z + 60);
            _startYaw = MathF.PI / 2;
            _startPitch = MathF.Atan2(center.Z - _start.Z, center.Y - _start.Y);
        }
        Reset();
    }

    // Spawn origins can float above floors. Find the closest world surface below
    // the start once, then let the user fly freely without collision constraints.
    private static Vector3 EyeAboveFloor(WaWMapScene scene, Vector3 origin)
    {
        const float eyeHeight = WaWWalkWorld.EyeHeight;
        float? floor = null;
        var indices = scene.WorldIndices;
        for (int i = 0; i < indices.Length; i += 3)
        {
            var a = scene.Positions[indices[i]];
            var ab = scene.Positions[indices[i + 1]] - a;
            var ac = scene.Positions[indices[i + 2]] - a;
            float area = ab.X * ac.Y - ab.Y * ac.X;
            if (MathF.Abs(area) < 0.0001f) continue;
            var offset = origin - a;
            float u = (offset.X * ac.Y - offset.Y * ac.X) / area;
            float v = (ab.X * offset.Y - ab.Y * offset.X) / area;
            if (u < 0 || v < 0 || u + v > 1) continue;
            float z = a.Z + u * ab.Z + v * ac.Z;
            if (origin.Z - z is >= 0 and <= 96 && (floor == null || z > floor))
                floor = z;
        }
        return origin with { Z = (floor ?? origin.Z) + eyeHeight };
    }

    public void FocusClip(WaWClipState box, Size viewport)
    {
        Stop();
        var extent = box.Maximum - box.Minimum;
        _yaw = extent.X < extent.Y ? 0.45f : 1.12f;
        _pitch = -0.32f;
        var view = View(viewport, false);
        float shortest = Math.Max(1, Math.Min(viewport.Width, viewport.Height));
        float distance = Math.Max(4, extent.Length() * (0.5f + 1.4f * view.Scale / shortest));
        _eye = (box.Minimum + box.Maximum) * 0.5f - view.Depth * distance;
        if (Walking) SetWalking(false);
        else _redraw();
    }

    public void Reset()
    {
        Stop();
        _eye = _start;
        _yaw = _startYaw;
        _pitch = _startPitch;
        if (Walking) SetWalking(true);
        else _redraw();
    }

    public bool ScrollSpeed(int delta)
    {
        _wheelDelta += delta;
        int steps = _wheelDelta / SystemInformation.MouseWheelScrollDelta;
        _wheelDelta %= SystemInformation.MouseWheelScrollDelta;
        int next = Math.Clamp(Settings.SpeedIndex + steps, 0, FirstPersonSettings.Speeds.Length - 1);
        if (Settings.SpeedIndex == next) return false;
        Settings.SpeedIndex = next;
        return true;
    }

    public void Look(Vector2 delta)
    {
        Turn(delta * Settings.Sensitivity);
        _redraw();
    }

    private void Turn(Vector2 radians)
    {
        _yaw = MathF.IEEERemainder(_yaw - radians.X, MathF.Tau);
        _pitch = Math.Clamp(_pitch - radians.Y, -1.55f, 1.55f);
    }

    private Vector3 Forward(float sin, float cos)
    {
        var (tilt, level) = MathF.SinCos(_pitch);
        return new Vector3(cos * level, sin * level, tilt);
    }

    public PreviewCamera View(Size size, bool moving)
    {
        var (sin, cos) = MathF.SinCos(_yaw);
        var forward = Forward(sin, cos);
        var right = new Vector3(sin, -cos, 0);
        var down = Vector3.Cross(forward, right);
        const float verticalFov = 70 * MathF.PI / 180;
        float focalLength = size.Height / (2 * MathF.Tan(verticalFov / 2));
        return new PreviewCamera(size, Vector2.Zero, new Vector2(size.Width, size.Height) / 2,
            focalLength, right, down, forward, moving, _eye);
    }

    public bool Press(Keys key)
    {
        if (key is not (Keys.W or Keys.A or Keys.S or Keys.D or Keys.Q or Keys.E or Keys.Space or Keys.C
            or Keys.Left or Keys.Right or Keys.Up or Keys.Down))
            return false;
        if (_held.Add(key) && !_timer.Enabled)
        {
            _elapsed.Restart();
            _timer.Start();
        }
        return true;
    }

    public void Release(Keys key)
    {
        if (!_held.Contains(key)) return;
        Move(releasing: true);
        _held.Remove(key);
        if (_held.Count == 0) Stop();
    }

    public void Stop()
    {
        _held.Clear();
        _wheelDelta = 0;
        _timer.Stop();
        _elapsed.Reset();
    }

    private void Move(bool releasing = false)
    {
        float seconds = Math.Min((float)_elapsed.Elapsed.TotalSeconds, 0.08f);
        _elapsed.Restart();
        var turn = new Vector2(Axis(Keys.Right, Keys.Left), Axis(Keys.Down, Keys.Up));
        if (turn != Vector2.Zero) Turn(turn * (1.8f * seconds));
        var (sin, cos) = MathF.SinCos(_yaw);
        var forward = !Walking && Settings.FlyAlongView ? Forward(sin, cos) : new Vector3(cos, sin, 0);
        int vertical = (_held.Contains(Keys.E) || _held.Contains(Keys.Space) ? 1 : 0) -
            (_held.Contains(Keys.Q) || _held.Contains(Keys.C) ? 1 : 0);
        var direction = forward * Axis(Keys.W, Keys.S) +
            new Vector3(sin, -cos, 0) * Axis(Keys.D, Keys.A) + Vector3.UnitZ * (Walking ? 0 : vertical);
        if (direction != Vector3.Zero)
        {
            float speed = (Control.ModifierKeys & Keys.Shift) != 0 ? 720 : 220;
            var delta = Vector3.Normalize(direction) * (speed * Settings.Speed * seconds);
            if (Walking)
            {
                var next = _walkWorld!().Move(_eye, delta, out var hit);
                // Key release can produce a final fraction of a step shorter than the gap to the wall.
                if (hit.HasValue) _blockedDirection = delta;
                if (hit.HasValue || !releasing || Vector3.Dot(delta, _blockedDirection) <= 0) SetHit(hit);
                _eye = next;
            }
            else _eye += delta;
        }
        if (direction != Vector3.Zero || turn != Vector2.Zero) _redraw();

        int Axis(Keys positive, Keys negative) => (_held.Contains(positive) ? 1 : 0) - (_held.Contains(negative) ? 1 : 0);
    }

    public void Dispose() => _timer.Dispose();
}
