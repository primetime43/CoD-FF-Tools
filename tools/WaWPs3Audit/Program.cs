using FastFileLib;
using System.Numerics;
using System.Security.Cryptography;

// Read-only corpus audit. Keep pool coverage separate from tests of derived preview data.
if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: WaWPs3Audit <FastFile or folder> [...]");
    return 2;
}

var seen = new HashSet<string>();
var totals = new SortedDictionary<string, Counts>(StringComparer.Ordinal);
var probes = new SortedDictionary<string, (int Passed, int Total)>(StringComparer.Ordinal);
int failures = 0, duplicates = 0;
var all = new Counts();
foreach (string input in args)
{
    IEnumerable<string> paths = Directory.Exists(input)
        ? Directory.EnumerateFiles(input, "*.ff", SearchOption.AllDirectories) : [input];
    foreach (string path in paths)
    {
        try
        {
            var info = FastFileInfo.FromFile(path);
            if (info.GameVersion != GameVersion.WaW || info.Platform != "PS3")
                continue;
            using var stream = File.OpenRead(path);
            if (!seen.Add(Convert.ToHexString(SHA256.HashData(stream))))
            {
                duplicates++;
                continue;
            }
            Audit(path, Decompress(path));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{path}  {ex.Message}");
            failures++;
        }
    }
}

Console.WriteLine($"{all.Files} WaW PS3 files, {duplicates} duplicates skipped, files with issues or read failures: {failures}");
Console.WriteLine("Type\tFiles\tTotal\tFull\tFields\tRange only\tReferences\tUnverified\tEditable");
totals.Add("TOTAL", all);
foreach (var (type, c) in totals)
    Console.WriteLine($"{type}\t{c.Files}\t{c.Total}\t{c.Full}\t{c.Fields}\t{c.RangeOnly}\t{c.References}\t{c.Unverified}\t{c.Editable}");
foreach (var (label, result) in probes)
    Console.WriteLine($"{label}\t{result.Passed}/{result.Total}");
return all.Files == 0 || failures != 0 ? 1 : 0;

static byte[] Decompress(string path)
{
    string temp = Path.GetTempFileName();
    try
    {
        FastFileProcessor.Decompress(path, temp);
        return File.ReadAllBytes(temp);
    }
    finally { File.Delete(temp); }
}

void Audit(string path, byte[] zone)
{
    var check = WaWPs3Validator.VerifyStructure(zone, out var refs);
    foreach (var issue in check.Issues)
        Console.Error.WriteLine($"{path}  {issue.Code}  {issue.Message}");
    var catalog = check.Catalog;
    if (refs == null || catalog.Entries.Count != check.DeclaredAssets ||
        !WaWZoneAssetList.TryReadScriptStrings(zone, false, out _, out _, out var strings))
        throw new InvalidDataException("Could not read the asset or script string table.");

    var raw = RawFileScanner.ReadVerified(zone, catalog, GameVersion.WaW, false, includeFooter: true)
        .Select(file => file.HeaderOffset).ToHashSet();
    var rows = catalog.ByType.ToDictionary(t => t.TypeName, t => new Counts { Editable = t.Editable });
    int cursor = catalog.Entries.Count == 0 ? 0 :
        catalog.Entries[0].PoolOffset + catalog.Entries.Count * ZoneAssetPool.RecordSize;
    foreach (var entry in catalog.Entries)
    {
        var row = rows[entry.TypeName];
        if (!entry.Verified) { row.Unverified++; continue; }
        var a = refs.AssetRanges[entry.Index];
        if (a.PoolOffset != entry.PoolOffset || a.TypeId != entry.TypeId || a.StartOffset != cursor ||
            a.EndOffset <= cursor || a.EndOffset > zone.Length ||
            a.StartOffset != entry.Body?.StartOffset || a.EndOffset != entry.Body.EndOffset)
            throw new InvalidDataException($"Inconsistent range at record {entry.Index + 1}.");
        cursor = a.EndOffset;
        if (entry.IsReference) { row.References++; continue; }
        if (entry.Level == AssetParseLevel.Full)
        {
            bool available = entry.TypeName switch
            {
                "rawfile" => raw.Contains(a.StartOffset),
                "localize" => refs.ReadPs3LocalizedText(a) != null,
                "stringtable" when a.StringTable is { } table => TableComplete(refs.ResolveTables([table])[0]),
                "snddriverglobals" => a.SoundDriverGlobals is
                    { ReverbPatches.Count: 64, Buses.Count: 64, Curves.Count: 32, SpeakerMaps.Count: 32, MasterEffects.Count: 16 },
                "image" => a.Image is { } texture && texture.DecodeMip(zone, texture.Mips.Count - 1, texture.FaceCount - 1) != null,
                "font" => a.Font is { } font && font.GlyphCount == font.Glyphs.Count,
                "impactfx" => a.ImpactEffects?.Rows.Sum(row => row.Slots.Count) == 16 * 35,
                "lightdef" => a.LightDefinition is { } light && light.LightmapLookupStart ==
                    System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(a.StartOffset + 12)),
                "com_map" => a.CommonWorld is { } common && common.WaterCount == common.Water.Count &&
                    common.BurnableCount == common.Burnable.Count,
                "game_map_sp" or "game_map_mp" => a.Navigation is { Data: { } paths } nav && paths.NodeCount == nav.Nodes.Count,
                "map_ents" => a.MapEntities?.ReadText(zone) != null,
                "col_map_mp" or "col_map_sp" => a.CollisionMap is { Data: { } bsp } cm &&
                    bsp.Planes.Complete && bsp.Leaves.Complete && cm.StaticModelCount == cm.StaticModels.Count,
                "gfx_map" => a.GraphicsWorld?.Data is { } gfx &&
                    gfx.Planes.Complete && gfx.Cells.All(c => c.Portals.Count == c.PortalCount),
                "menu" or "menufile" => a.MenuList is { } list && list.DeclaredCount == list.Slots.Count &&
                    list.Slots.All(s => s.Pointer == 0 || s.Menu is { } menu && menu.Items.All(i =>
                        i.Slot < menu.ItemPointers.Count && menu.ItemPointers[i.Slot] != 0)),
                "destructibledef" => a.Destructible is { } d && d.DeclaredPieceCount == d.Pieces.Count &&
                    d.Pieces.All(p => p.Stages.Count == 5 && p.Stages.All(s => s.ExtraModels.Count == 3)),
                "xmodel" => a.Model is { } xm && xm.Surfaces.Count == zone[a.StartOffset + 6] &&
                    xm.Lods.All(l => l.PartBits.Word3 == System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(
                        zone.AsSpan(a.StartOffset + 0x3C + 0x18 * l.Index))),
                "xmodelpieces" => a.ModelPieces is { } pieces && pieces.DeclaredCount == pieces.Pieces.Count,
                "packindex" => a.PackIndex is { } pack && pack.DeclaredCount == pack.Entries.Count,
                "weapon" => a.WeaponPreview is { } weapon && weapon.FieldNames.GetValueOrDefault(0) == a.Name &&
                    weapon.Accuracy.All(c => c.Resolved && c.Count == c.Points.Count),
                "sound" => a.Sound is { } sound && sound.Aliases.Count == sound.DeclaredCount &&
                    sound.Aliases.All(alias => alias.FilePointer == 0 || alias.File?.Name != null),
                "loaded_sound" => a.LoadedSound is { } loaded && loaded.Table.Count == loaded.TableCount,
                "physpreset" => a.TopLevelPhysics is WaWPhysicsPreset,
                "physconstraints" => a.TopLevelPhysics is WaWPhysicsConstraints { Slots.Count: 16 },
                "material" => a.Material?.Details is { } mat && mat.Textures.Entries.Count == mat.Textures.DeclaredCount,
                "techset" => refs.TechSets.TryGetValue(entry.Index, out var set) && set.Techniques.Count == 51,
                "pixelshader" or "vertexshader" => a.Shader is { } shader && WaWCgProgram.Read(zone, shader.Program, shader.Stage) != null,
                "fx" => a.Effect is { } fx && fx.Elements.Count == fx.LoopingCount + fx.OneShotCount + fx.EmissionCount,
                "xanim" => a.Animation is { } animation && animation.TrackGroupCounts.Count == 11 &&
                    animation.BoneCount == animation.Bones.Count && animation.NotifyCount == animation.Notifies.Count,
                _ => false
            };
            if (!available)
                throw new InvalidDataException($"Full decode unconfirmed at record {entry.Index + 1}.");
            row.Full++;
            continue;
        }

        if (HasFields(entry, a, refs)) row.Fields++;
        else
        {
            row.RangeOnly++;
            Console.Error.WriteLine($"{path}  range only  {entry.TypeName} #{entry.Index + 1}  [0x{a.StartOffset:X}, 0x{a.EndOffset:X})");
        }
    }

    var fileProbes = new Dictionary<string, (int Passed, int Total)>();
    var sets = WaWTechniqueReferences.EnumerateSets(refs).ToArray();
    var techniques = WaWTechniqueReferences.Create(sets, refs);
    foreach (var material in refs.AssetRanges.SelectMany(a => a.MaterialDetails ?? []))
    {
        if (material.Name?.StartsWith(',') == true) continue;
        Probe("Material state table", material.States.Entries.Count == material.States.DeclaredCount);
        foreach (var state in material.States.Entries)
            Probe("Material state words", state.Words.HasValue);
        foreach (byte index in material.Settings.StateIndices)
            if (index != byte.MaxValue)
                Probe("Material state index", index < material.States.Entries.Count);
    }
    foreach (var technique in sets.SelectMany(set => set.Techniques).Where(t => t.Pointer != 0))
    {
        if (technique.Pointer != uint.MaxValue)
        {
            Probe("Shared technique", techniques.TryResolve(technique.Pointer, out _));
            continue;
        }
        Probe("Technique name", technique.Name != null || techniques.ResolveName(technique.NamePointer) != null);
        foreach (var pass in technique.Passes)
        {
            if (pass.DeclarationPointer != 0)
                Probe("Vertex layout", pass.Declaration != null);
            CheckShader(WaWShaderStage.Vertex, pass.VertexShaderPointer, pass.VertexProgram);
            CheckShader(WaWShaderStage.Pixel, pass.PixelShaderPointer, pass.PixelProgram);
            void CheckShader(WaWShaderStage stage, uint pointer, WaWShaderProgram? inline)
            {
                if (pointer == 0) return;
                var shader = techniques.ResolveShader(stage, pointer, inline);
                Probe($"{stage} shader", shader != null);
                if (shader is not { ProgramSize: > 0 } program) return;
                var cg = WaWCgProgram.Read(zone, program, stage);
                Probe($"{stage} Cg program", cg != null);
                if (cg == null) return;
                foreach (var arg in pass.Arguments)
                    if (arg.Stage == stage)
                        Probe($"{stage} shader parameter", !string.IsNullOrEmpty(cg.ParameterName(arg)));
            }
            Probe("Shader argument count", pass.Arguments.Count == pass.PerPrimitiveCount + pass.PerObjectCount + pass.StableCount);
            foreach (var argument in pass.Arguments)
                if (argument.Type is 1 or 7 && argument.Value != 0)
                    Probe("Shader literal", argument.Literal.HasValue);
        }
    }
    foreach (var entry in catalog.Entries.Where(e => e.Verified && !e.IsReference))
    {
        var a = refs.AssetRanges[entry.Index];
        if (a.ImpactEffects is { } impact)
        {
            Probe("Impact table name resolved", a.Name != null);
            Probe("Impact tables with inline empty names", a.Name == "" && impact.NamePointer == uint.MaxValue);
            Probe("Impact tables with shared empty names", a.Name == "" && impact.NamePointer is > 0 and < uint.MaxValue);
        }
        if (a.Name == null || (a.Name == "" && a.ImpactEffects == null))
            Console.Error.WriteLine($"{path}  unnamed {entry.TypeName} #{entry.Index + 1}");
        Probe("Nonempty definition name", !string.IsNullOrEmpty(a.Name));
        if (a.WeaponPreview is { } weapon)
        {
            var header = WaWWeaponDefinition.Header(zone, a);
            Probe("Weapon name binding", weapon.FieldNames.GetValueOrDefault(0) == a.Name);
            foreach (var curve in weapon.Accuracy)
                Probe("Weapon accuracy arrays", curve.Resolved && curve.Count == curve.Points.Count &&
                    curve.Points.All(point => float.IsFinite(point.X) && float.IsFinite(point.Y)));
            foreach (var flame in weapon.FlameTables)
                Probe("Weapon flame tables", flame.Values.Count == 106 && flame.Values.All(float.IsFinite) &&
                    !string.IsNullOrEmpty(flame.Name));
            foreach (var link in weapon.Links())
                Probe("Weapon named links", link.Name.Length > 0 && !link.Name.StartsWith(','));
            foreach (var field in WaWWeaponDefinition.Fields)
            {
                if (!field.Editable) continue;
                int bits = field.ReadBits(header);
                bool matches = field.TryEncode(field.Format(bits), out int encoded) && encoded == bits;
                Probe("Weapon scalar round trip", matches);
                if (!matches)
                    Console.Error.WriteLine($"{path}  {a.Name}  +0x{field.Offset:X}  {field.Name}  0x{bits:X8}");
            }
        }
        if (a.Animation is { } anim)
        {
            Probe("Animation bone count", anim.Bones.Count == anim.BoneCount);
            Probe("Animation event count", anim.Notifies.Count == anim.NotifyCount);
            var pose = anim.DecodePose(zone, out var error);
            Probe("Animation pose", pose != null);
            if (pose == null) Console.Error.WriteLine($"{path}  {a.Name}  {anim.BoneCount} bones  {error}");
            if (anim.BoneCount == 0)
            {
                Probe("Animation root-only motion", pose?.HasRootMotion == true);
                foreach (var marker in anim.Notifies)
                    Probe("Animation root-only event", marker.Frame(anim.FrameCount).HasValue && marker.Name != null);
                if (pose is { HasRootMotion: true })
                {
                    for (int frame = 0; frame <= anim.FrameCount; frame++)
                    {
                        var sample = pose.SampleRoot(frame);
                        Probe("Animation root-only sample", (sample.Translation is not Vector3 p || float.IsFinite(p.LengthSquared())) &&
                            (sample.Rotation is not Quaternion q || Math.Abs(q.LengthSquared() - 1) < .001f));
                    }
                }
            }
        }
        if (a.Model is { } model)
        {
            Probe("Model has surfaces", model.Surfaces.Count > 0);
            var bones = model.ReadBones(zone, strings);
            bool hasOffsets = bones.Any(b => b.LocalTranslation is Vector3 t && t != Vector3.Zero);
            foreach (var bone in bones)
            {
                Probe("Bone metadata", bone.Classification.HasValue && bone.Info.HasValue);
                if (bone.Index >= model.RootCount)
                {
                    Probe("Bone local transform", bone.LocalRotation.HasValue && bone.LocalTranslation.HasValue);
                    if (bone.Parent is int parent && bones[parent].BindRotation is Quaternion rotation)
                    {
                        if (hasOffsets && bones[parent].Position is Vector3 origin && bone.LocalTranslation is Vector3 translation &&
                            bone.Position is Vector3 position)
                            Probe("Bone bind position", Vector3.Distance(position, origin + Vector3.Transform(translation, rotation)) < .02f);
                        if (bone.LocalRotation is Quaternion local && bone.BindRotation is Quaternion bind)
                            Probe("Bone bind rotation", Math.Abs(Quaternion.Dot(rotation * local, bind)) > .999f);
                    }
                }
                Probe("Bone name slot resolved", bone.Name != null);
                Probe("Nonempty bone name", !string.IsNullOrEmpty(bone.Name));
                if (bone.Name == "")
                    Probe("Empty name belongs to a single root", model.BoneCount == 1 && model.RootCount == 1);
                Probe("Bone script ID available", bone.ScriptStringId.HasValue);
            }
            foreach (var collision in model.CollisionSurfaces)
                Probe("Model collision bone", (uint)collision.Bone < model.BoneCount);
            foreach (var list in new[] { model.PhysicsGeometry, model.CollisionGeometry }.OfType<WaWGeometryList>())
            foreach (var geometry in list.Entries)
            {
                if (geometry.BrushPointer != 0) Probe("Geometry brush", geometry.Brush != null);
                if (geometry.Brush is { } brush)
                {
                    int edges = brush.ReadEdges(zone).Length;
                    foreach (var side in brush.AxialSides)
                        if (side.EdgeCount != 0)
                            Probe("Brush axial edges", side.FirstAdjacentSide >= 0 && side.FirstAdjacentSide + side.EdgeCount <= edges);
                    if (brush.Sides.Count > 0) Probe("Brush plane array", brush.Planes.Count == brush.Sides.Count);
                    foreach (var side in brush.Sides)
                    {
                        if (side.PlanePointer != 0) Probe("Brush side plane", side.Plane.HasValue);
                        if (side.EdgeCount != 0)
                            Probe("Brush side edges", side.FirstAdjacentSide >= 0 && side.FirstAdjacentSide + side.EdgeCount <= edges);
                    }
                }
            }
            foreach (var surface in model.Surfaces)
            {
                bool directions = true;
                for (int v = 0; v < surface.VertexCount; v++)
                    directions &= surface.TryReadVertex(zone, v, out var vertex) &&
                        Math.Abs(vertex.Normal.LengthSquared() - 1) < .03f && Math.Abs(vertex.Tangent.LengthSquared() - 1) < .03f;
                Probe("Surface vertex directions", directions);
                foreach (var group in surface.RigidGroups)
                {
                    Probe("Rigid group range", group.FirstTriangle + group.TriangleCount <= surface.TriangleCount);
                    if (group.TreePointer == 0) continue;
                    Probe("Rigid tree resolved", group.Tree != null);
                    if (group.Tree is not { } tree) continue;
                    for (int n = 0; n < tree.NodeCount; n++)
                    {
                        var node = tree.ReadNode(zone, n);
                        Probe("Tree child range", node.FirstChild + node.ChildCount <= (node.PointsToLeaves ? tree.LeafCount : tree.NodeCount));
                    }
                    int totalTriangles = 0;
                    for (int l = 0; l < tree.LeafCount; l++)
                    {
                        var leaf = tree.ReadLeaf(zone, l);
                        Probe("Tree leaf range", leaf.FirstTriangle >= group.FirstTriangle &&
                            leaf.FirstTriangle + leaf.TriangleCount <= group.FirstTriangle + group.TriangleCount);
                        totalTriangles += leaf.TriangleCount;
                    }
                    Probe("Tree triangle total", totalTriangles == group.TriangleCount);
                }
                Probe("Surface mesh", surface.TryReadMesh(zone, out _, out _));
                Probe("Surface skin", surface.TryReadSkin(zone, model.BoneCount, out _));
                Probe("Secondary vertex offset available", surface.SecondaryVertexOffset >= 0);
                Probe("Surface UV", surface.TryReadTextureCoordinates(zone, out _));
            }
        }
        if (a.Sound is { } sound)
        {
            Probe("Sound alias count", sound.Aliases.Count == sound.DeclaredCount);
            foreach (var alias in sound.Aliases)
            {
                if (alias.FilePointer != 0) Probe("Sound file name", !string.IsNullOrEmpty(alias.File?.Name));
                Probe("Sound alias text", (alias.SubtitleSource.Pointer == 0 || alias.Subtitle != null) &&
                    (alias.ChainSource.Pointer == 0 || alias.ChainAlias != null) &&
                    (alias.SecondarySource.Pointer == 0 || alias.SecondaryAlias != null));
                Probe("Sound distances", float.IsFinite(alias.DistanceMin) && float.IsFinite(alias.DistanceMax) &&
                    float.IsFinite(alias.ReverbDistanceMax));
                if (alias.File?.Loaded is { } loaded)
                    Probe("Loaded sound table", loaded.Table.Count == loaded.TableCount);
            }
        }
        if (a.CommonWorld is { } common)
            Probe("Common world grids", common.Water.Count == common.WaterCount && common.Burnable.Count == common.BurnableCount &&
                common.Burnable.All(cell => cell.SamplesPointer == 0 || cell.Samples.Length == 32));
        if (a.Navigation is { Data: { } data } navigation)
            foreach (var node in data.Tree)
                if (node.Axis < 0)
                    Probe("Path tree leaf", node.NodeIndices.Count == node.First && node.NodeIndices.All(i => i < navigation.Nodes.Count));
                else
                    Probe("Path tree branch", (node.First == 0 || node.LeftIndex.HasValue) &&
                        (node.Second == 0 || node.RightIndex.HasValue));
        if (a.Destructible is { } destructible)
            foreach (var piece in destructible.Pieces)
                Probe("Destructible damage", float.IsFinite(piece.BulletDamageScale) && float.IsFinite(piece.ExplosiveDamageScale) &&
                    piece.Stages.Count == 5 && piece.Stages.All(s => float.IsFinite(s.BreakHealth)));
        foreach (var slot in a.MenuList?.Slots ?? [])
            if (slot.Menu is { } menu)
                foreach (var statement in menu.Statements.Concat(menu.Items.SelectMany(item => item.Statements)))
                    Probe("Menu expression slots", statement.Tokens.All(t => t.Slot < statement.DeclaredCount &&
                        (t.Text.Pointer == 0 || refs.ReadMenuText(t.Text) != null)));
        foreach (var image in a.Images ?? [])
            for (int face = 0; face < image.FaceCount; face++)
                for (int level = 0; level < image.Mips.Count; level++)
                    Probe(image.IsCubemap ? "Cubemap face mip" : "Image mip", image.DecodeMip(zone, level, face) != null);
        if (a.CollisionMap is { } map)
        {
            Probe("Collision geometry", map.TryReadGeometry(zone, out _, out _, out _));
            Probe("Collision instance count", map.StaticModels.Count == map.StaticModelCount);
            foreach (var instance in map.StaticModels)
                Probe("Collision transform", float.IsFinite(instance.Origin.LengthSquared()) && float.IsFinite(instance.InverseAxisX.LengthSquared()));
        }
        foreach (var probe in a.GraphicsWorld?.ReflectionProbes ?? [])
            Probe("Reflection probe", float.IsFinite(probe.Origin.LengthSquared()) && (probe.ImagePointer == 0 || probe.Image != null));
        if (a.CollisionMap?.Data is { } collisionData)
        {
            for (int i = 0; i < collisionData.Planes.Count; i++)
            {
                var plane = collisionData.Planes.Read(zone, i);
                Probe("BSP planes", float.IsFinite(plane.Distance) && float.IsFinite(plane.Normal.LengthSquared()));
            }
            for (int i = 0; i < collisionData.Leaves.Count; i++)
            {
                var leaf = collisionData.Leaves.Read(zone, i);
                Probe("BSP leaves", float.IsFinite(leaf.Min.LengthSquared() + leaf.Max.LengthSquared()));
            }
        }
        if (a.GraphicsWorld is { } world)
        {
            Probe("World mesh", world.ReadMesh(zone) != null);
            foreach (var cell in world.Data?.Cells ?? [])
                foreach (var portal in cell.Portals)
                {
                    Probe("Portal planes", float.IsFinite(portal.Normal.LengthSquared()) && float.IsFinite(portal.Distance));
                    for (int i = 0; i < portal.Vertices.Count; i++)
                        Probe("Portal vertices", float.IsFinite(portal.Vertices.Read(zone, i).LengthSquared()));
                }
            foreach (var region in world.Data?.LightRegions ?? [])
                foreach (var hull in region.Hulls)
                    for (int i = 0; i < hull.Axes.Count; i++)
                    {
                        var axis = hull.Axes.Read(zone, i);
                        Probe("Light region axes", float.IsFinite(axis.Direction.LengthSquared()) &&
                            float.IsFinite(axis.Midpoint) && float.IsFinite(axis.HalfSize));
                    }
        }
        if (a.Effect is { } fx)
        {
            Probe("FX element count", fx.Elements.Count == fx.LoopingCount + fx.OneShotCount + fx.EmissionCount);
            foreach (var e in fx.Elements)
            {
                for (int i = 0; i < e.VelocityCount; i++)
                {
                    var velocity = e.ReadVelocity(zone, i);
                    Probe("FX velocity samples", FiniteVelocity(velocity.Local) && FiniteVelocity(velocity.World));
                }
                for (int i = 0; i < e.AppearanceCount; i++)
                {
                    var (first, second) = e.ReadAppearance(zone, i);
                    Probe("FX appearance samples", FiniteAppearance(first) && FiniteAppearance(second));
                }
                if (e.Trail is not { } trail) continue;
                Probe("FX trail type", e.Type == 4);
                for (int i = 0; i < trail.VertexCount; i++)
                {
                    var v = trail.ReadVertex(zone, i);
                    Probe("FX trail vertex", float.IsFinite(v.Position.LengthSquared()) &&
                        float.IsFinite(v.Normal.LengthSquared()) && float.IsFinite(v.TexCoord));
                }
                for (int i = 0; i < trail.IndexCount; i++)
                    Probe("FX trail index", trail.ReadIndex(zone, i) < trail.VertexCount);
                if (e.Group != WaWEffectElementGroup.Emission)
                {
                    var playback = new WaWEffectPlayback(zone, [e]);
                    var quads = playback.SampleTrails(playback.Duration / 2).ToArray();
                    Probe("FX trail preview geometry", quads.Length > 0 &&
                        quads.All(q => FinitePoint(q.A) && FinitePoint(q.B) && FinitePoint(q.C) && FinitePoint(q.D)) &&
                        quads.Any(q => Vector3.Cross(q.B.Position - q.A.Position, q.D.Position - q.A.Position).LengthSquared() > 0));
                }
            }
        }
        if (a.MenuList is { } menus) Probe("Menu slot count", menus.Slots.Count == menus.DeclaredCount);
        if (a.Font is { } font) Probe("Glyph count", font.Glyphs.Count == font.GlyphCount);
        if (refs.TechSets.TryGetValue(entry.Index, out var set)) Probe("TechSet slot count", set.Techniques.Count == 51);
    }

    // Only merge complete reports so a failed file cannot skew the totals.
    if (check.Issues.Count != 0 || catalog.Total.Verified != check.DeclaredAssets) failures++;
    all.Files++;
    foreach (var (type, row) in rows)
    {
        if (!totals.TryGetValue(type, out var sum)) totals[type] = sum = new Counts();
        sum.Files++;
        sum.Add(row);
        all.Add(row);
    }
    foreach (var (label, result) in fileProbes)
    {
        var (ok, total) = probes.GetValueOrDefault(label);
        probes[label] = (ok + result.Passed, total + result.Total);
    }

    void Probe(string label, bool passed)
    {
        var (ok, total) = fileProbes.GetValueOrDefault(label);
        fileProbes[label] = (ok + (passed ? 1 : 0), total + 1);
    }
}

static bool FiniteVelocity(WaWEffectVelocity sample) =>
    float.IsFinite(sample.Velocity.LengthSquared()) && float.IsFinite(sample.VelocityVariation.LengthSquared()) &&
    float.IsFinite(sample.Displacement.LengthSquared()) && float.IsFinite(sample.DisplacementVariation.LengthSquared());

static bool FinitePoint(WaWTrailPoint p) => float.IsFinite(p.Position.LengthSquared()) &&
    float.IsFinite(p.UV.LengthSquared()) && float.IsFinite(p.Color.LengthSquared());

static bool FiniteAppearance(WaWEffectAppearance sample) => float.IsFinite(sample.RotationDelta) &&
    float.IsFinite(sample.RotationTotal) && float.IsFinite(sample.Size.LengthSquared()) && float.IsFinite(sample.Scale);

static bool TableComplete(WaWStringTable table) =>
    table.Cells.Count == (long)table.RowCount * table.ColumnCount && !table.Cells.Any(cell => cell.IsUnresolved);

// Only count metadata for the root type. Embedded materials or physics alone don't qualify.
static bool HasFields(ZoneAssetEntry entry, WaWAssetRange a, WaWStringReferences refs) => entry.TypeName switch
{
    "xmodelpieces" => a.ModelPieces != null,
    "pixelshader" or "vertexshader" => a.Shader != null,
    "loaded_sound" => a.LoadedSound != null,
    "packindex" => a.PackIndex != null,
    "physpreset" or "physconstraints" => a.TopLevelPhysics != null,
    "destructibledef" => a.Destructible != null,
    "xanim" => a.Animation != null,
    "xmodel" => a.Model != null,
    "material" => a.Material != null,
    "techset" => refs.TechSets.ContainsKey(entry.Index),
    "image" => a.Image != null,
    "sound" => a.Sound != null,
    "snddriverglobals" => a.SoundDriverGlobals != null,
    "col_map_sp" or "col_map_mp" => a.CollisionMap != null,
    "com_map" => a.CommonWorld != null,
    "game_map_mp" or "game_map_sp" => a.Navigation != null,
    "map_ents" => a.MapEntities != null,
    "gfx_map" => a.GraphicsWorld != null,
    "lightdef" => a.LightDefinition != null,
    "font" => a.Font != null,
    "menufile" or "menu" => a.MenuList != null,
    "weapon" => a.WeaponPreview != null,
    "fx" => a.Effect != null,
    "impactfx" => a.ImpactEffects != null,
    "stringtable" => a.StringTable != null,
    _ => false
};

sealed class Counts
{
    public int Files, Full, Fields, RangeOnly, References, Unverified, Editable;
    public int Total => Full + Fields + RangeOnly + References + Unverified;

    public void Add(Counts row)
    {
        Full += row.Full;
        Fields += row.Fields;
        RangeOnly += row.RangeOnly;
        References += row.References;
        Unverified += row.Unverified;
        Editable += row.Editable;
    }
}
