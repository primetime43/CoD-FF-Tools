using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Call_of_Duty_FastFile_Editor.Models;
using FastFileLib;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>A free camera in WaW's Z-up coordinate system. Never writes to map entities.</summary>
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

    public FirstPersonCamera(MapEntity? selected, IReadOnlyList<MapEntity> entities,
        WaWMapScene scene, (Vector3 Min, Vector3 Max) bounds, Action redraw)
    {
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
        const float eyeHeight = 60;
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

    public void Reset()
    {
        Stop();
        _eye = _start;
        _yaw = _startYaw;
        _pitch = _startPitch;
        _redraw();
    }

    public void Look(Vector2 delta)
    {
        _yaw = MathF.IEEERemainder(_yaw - delta.X * 0.005f, MathF.Tau);
        _pitch = Math.Clamp(_pitch - delta.Y * 0.005f, -1.55f, 1.55f);
        _redraw();
    }

    public PreviewCamera View(Size size, bool moving)
    {
        var (sin, cos) = MathF.SinCos(_yaw);
        var (tilt, level) = MathF.SinCos(_pitch);
        var forward = new Vector3(cos * level, sin * level, tilt);
        var right = new Vector3(sin, -cos, 0);
        var down = Vector3.Cross(forward, right);
        const float verticalFov = 70 * MathF.PI / 180;
        float focalLength = size.Height / (2 * MathF.Tan(verticalFov / 2));
        return new PreviewCamera(size, Vector2.Zero, new Vector2(size.Width, size.Height) / 2,
            focalLength, right, down, forward, moving, _eye);
    }

    public bool Press(Keys key)
    {
        if (key is not (Keys.W or Keys.A or Keys.S or Keys.D or Keys.Q or Keys.E))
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
        Move();
        _held.Remove(key);
        if (_held.Count == 0) Stop();
    }

    public void Stop()
    {
        _held.Clear();
        _timer.Stop();
        _elapsed.Reset();
    }

    private void Move()
    {
        float seconds = Math.Min((float)_elapsed.Elapsed.TotalSeconds, 0.08f);
        _elapsed.Restart();
        var (sin, cos) = MathF.SinCos(_yaw);
        var direction = new Vector3(cos, sin, 0) * Axis(Keys.W, Keys.S) +
            new Vector3(sin, -cos, 0) * Axis(Keys.D, Keys.A) + Vector3.UnitZ * Axis(Keys.E, Keys.Q);
        if (direction == Vector3.Zero) return;
        float speed = (Control.ModifierKeys & Keys.Shift) != 0 ? 720 : 220;
        _eye += Vector3.Normalize(direction) * (speed * seconds);
        _redraw();

        int Axis(Keys positive, Keys negative) => (_held.Contains(positive) ? 1 : 0) - (_held.Contains(negative) ? 1 : 0);
    }

    public void Dispose() => _timer.Dispose();
}
