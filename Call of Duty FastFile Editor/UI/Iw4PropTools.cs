using FastFileLib;
using FastFileLib.Iw4;
using static Call_of_Duty_FastFile_Editor.UI.CollisionMapPreviewControl;

namespace Call_of_Duty_FastFile_Editor.UI;

// Reuse the map picker, drag handles and pose editor with IW4's original placement indices.
internal sealed class Iw4PropTools
{
    private readonly CollisionPreview _view;
    private WaWMapScene _scene;
    public WaWPropInspector Inspector { get; } = new(true, false) { Dock = DockStyle.Fill };

    public Iw4PropTools(CollisionPreview view, Iw4WorldMesh mesh, GfxWorldHeader world,
        CollisionMap collision, Iw4MapTools tools)
    {
        _view = view;
        _scene = new(mesh.Positions, mesh.Indices[..(mesh.FirstPropTriangle * 3)], mesh.Indices,
            mesh.TextureCoordinates, [], [], [], mesh.PropLighting, mesh.Placements,
            new Dictionary<WaWModelTexture, string>(), mesh.Surfaces);
        var edits = new WaWPropEdits(mesh.Positions, tools.Placements, []);
        var gizmo = view.Gizmo;
        foreach (var prop in mesh.Placements)
        {
            if (!tools.Placements.TryGetValue(prop.ModelIndex, out var pose) ||
                world.Placements[prop.ModelIndex].Pose is not { } original) continue;
            edits.Select(prop.ModelIndex, WaWPropEdits.VertexRange(_scene, prop), original);
            edits.Preview(pose);
        }
        if (edits.Positions != mesh.Positions) view.SetPositions(edits.Positions);
        Inspector.ShowCollision.Visible = false;
        Inspector.SettingsChanged += () =>
        {
            gizmo.Rotate = Inspector.Rotate;
            gizmo.Local = Inspector.Local;
            gizmo.Step = Inspector.Step;
            view.Invalidate();
        };
        view.PropSelected += selection =>
        {
            gizmo.Pose = null;
            if (selection is not { } prop) { Inspector.Inspect(null, -1, null); return; }
            int index = prop.ModelIndex;
            var row = world.Placements[index];
            if (Iw4MapEditor.CanPlace(row, collision) && row.Pose is { } original)
            {
                edits.Select(index, view.SelectedRange, original);
                gizmo.Pose = edits.Current;
            }
            Inspector.Inspect(prop, world.StaticModelOffset + index * 44, gizmo.Pose);
            int? collider = row.Collider is { } paired ? collision.StaticInstances.ToList().IndexOf(paired) : null;
            Inspector.SetCollision(collider, gizmo.Pose == null ? "Unverified placement or ambiguous collision match." :
                "Keep moves local. Visibility cells and lighting are baked.", gizmo.Pose == null);
        };
        void Preview(WaWPropPose pose)
        {
            edits.Preview(pose);
            gizmo.Pose = edits.Current;
            Inspector.ShowPose(pose);
            view.SetPositions(edits.Positions);
        }
        void Commit()
        {
            edits.Commit();
            tools.Changed();
        }
        gizmo.Changed += Preview;
        gizmo.Committed += Commit;
        Inspector.Edited += pose => { Preview(pose); Commit(); };
        Inspector.ResetRequested += () => { Preview(edits.Original); Commit(); };
    }

    public void SetTextures(ModelTextureMapping? mapping) =>
        _scene = _scene with { Textures = mapping?.Triangles ?? [], Layers = mapping?.Layers };

    public void Enable(bool active)
    {
        if (!active && _view.PropScene != null) _view.ClearProp();
        _view.PropScene = active ? () => _scene : null;
        Inspector.Visible = active;
    }
}
