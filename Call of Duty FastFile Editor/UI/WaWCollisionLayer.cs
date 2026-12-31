using FastFileLib;
using System.Numerics;

namespace Call_of_Duty_FastFile_Editor.UI;

/// <summary>Material-colored collision triangles projected with the scene camera.</summary>
internal sealed class WaWCollisionLayer : IDisposable
{
    private readonly GpuPreviewRenderer _gpu = new();
    private readonly PreviewMesh _mesh;
    private CollisionSurfaceRenderer? _software;
    private Vector3[]? _projected;
    private (Vector3 Right, Vector3 Down, Vector3 Depth) _basis;
    public float Opacity { get; set; }

    private static readonly int[] Amounts = [0, 15, 35, 60, 85];
    public static ToolStripComboBox CreatePicker(bool available)
    {
        var picker = new ToolStripComboBox
        {
            AccessibleName = "Collision overlay", DropDownStyle = ComboBoxStyle.DropDownList,
            AutoSize = false, Width = 132, Available = available,
            ToolTipText = "Blend material-colored collision triangles over the scene."
        };
        foreach (int amount in Amounts) picker.Items.Add(amount == 0 ? "Collision mesh off" : $"Collision {amount}%");
        picker.SelectedIndex = 0;
        return picker;
    }

    public void SetOpacity(int index) => Opacity = Amounts[index] / 100f;

    public WaWCollisionLayer(byte[] zone, ICollisionMapPreview map, Vector3[] positions, ushort[] indices)
    {
        var materials = map.ReadMaterials(zone);
        var palette = materials.Select(m => CollisionMapPreviewControl.ColorForMaterial(m.Name).ToArgb()).ToArray();
        var assignments = map.ReadTriangleMaterialIndices(zone);
        var colors = Array.ConvertAll(assignments, i => (uint)i < palette.Length ? palette[i] : 0);
        _mesh = new(positions, Array.ConvertAll(indices, i => (int)i), colors, null, null, null);
    }

    public void Draw(Graphics graphics, PreviewCamera camera)
    {
        if (Opacity <= 0 || _mesh.Indices.Length == 0) return;
        if (_gpu.Render(_mesh, camera) is { } image)
        {
            CollisionSurfaceRenderer.DrawImage(graphics, image, camera.Size, Opacity);
            return;
        }
        if (camera.Eye.HasValue) return;
        _software ??= new CollisionSurfaceRenderer(_mesh.Positions.Length);
        _projected ??= new Vector3[_mesh.Positions.Length];
        if (_basis != (camera.Right, camera.Down, camera.Depth))
        {
            _basis = (camera.Right, camera.Down, camera.Depth);
            for (int i = 0; i < _projected.Length; i++)
            {
                var p = _mesh.Positions[i];
                _projected[i] = new(camera.Plane(p), Vector3.Dot(camera.Depth, p));
            }
            _software.InvalidateProjection();
        }
        _software.Draw(graphics, _projected, _mesh.Indices, _mesh.Colors, camera.Size, camera.Center,
            camera.Origin, camera.Scale, null, null, null, camera.Moving, opacity: Opacity);
    }

    public void Dispose()
    {
        _gpu.Dispose();
        _software?.Dispose();
    }
}
