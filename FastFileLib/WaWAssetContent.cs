namespace FastFileLib;

/// <summary>Checks the local data exposed to consumers after the PS3 reader has resolved shared slots.
/// References to other assets require an identity here. Provider loading belongs to dependency validation.</summary>
internal sealed class WaWAssetContent(byte[] zone, WaWStringReferences references)
{
    private WaWTechniqueReferences? _techniques;
    private readonly Dictionary<(WaWShaderStage, int, uint), bool> _programs = [];

    public bool Complete(WaWAssetRange asset, int index)
    {
        if (asset.ImpactEffects is { } impacts)
            return impacts.Rows.Count == WaWImpactEffects.RowCount && impacts.Rows.All(row =>
                row.Slots.Count == WaWImpactEffects.SlotsPerRow && row.Slots.All(slot =>
                    slot.Pointer == 0 || slot.EffectOffset.HasValue && slot.EffectName != null));
        if (asset.Font is { } font)
            return font.GlyphCount == font.Glyphs.Count && MaterialLink(font.Material) && MaterialLink(font.GlowMaterial);
        if (asset.LightDefinition is { } light)
            return light.AttenuationPointer == 0 || light.AttenuationName != null || light.AttenuationImage?.Name != null;
        if (asset.TopLevelPhysics is WaWPhysicsPreset preset)
            return Text(preset.SoundAliasPrefix);
        if (asset.TopLevelPhysics is WaWPhysicsConstraints constraints)
            return constraints.DeclaredCount <= constraints.Slots.Count && constraints.Slots.Count == 16 &&
                constraints.Slots.All(Constraint);
        if (asset.CommonWorld is { } world)
            return (asset.PrimaryLights?.Count ?? 0) == world.LightCount &&
                asset.PrimaryLights?.All(l => l.DefinitionNamePointer == 0 || l.DefinitionName != null) != false &&
                world.Water.Count == world.WaterCount && world.Burnable.Count == world.BurnableCount &&
                world.Burnable.All(c => c.SamplesPointer == 0 || c.Samples.Length == 32);
        if (asset.Navigation is { Data: { } data } graph)
            return data.NodeCount == graph.Nodes.Count &&
                (Word(asset.StartOffset + 0x14) == 0 || data.ChainForNode.Count == data.NodeCount) &&
                (Word(asset.StartOffset + 0x18) == 0 || data.NodeForChain.Count == data.NodeCount) &&
                graph.Nodes.All(n => n.Links.Count(l => !l.IsRemoved) == n.DeclaredLinks) &&
                data.Visibility.Length + 12L * graph.Nodes.Sum(n => n.Links.Count(l => l.IsRemoved)) == data.VisibilityByteCount &&
                data.Tree.Select(node => node.RootIndex).Distinct().Count() == data.TreeCount &&
                data.Tree.All(n => n.Axis < 0 ? n.First == n.NodeIndices.Count && n.NodeIndices.All(i => i < data.NodeCount)
                    : n.Axis <= 2 && (n.First == 0 || n.LeftIndex.HasValue) && (n.Second == 0 || n.RightIndex.HasValue));
        if (asset.Animation is { } animation)
            return AnimationComplete(animation, zone);
        if (asset.CollisionMap is { } collision)
            return Collision(asset.StartOffset, collision);
        if (asset.GraphicsWorld is { } graphics)
            return World(asset.StartOffset, graphics);
        if (asset.MapEntities is { } entities)
            return entities.TextOffset >= 0 && entities.DeclaredLength == entities.TextLength;
        if (asset.PackIndex is { } pack)
            return pack.Entries.Count == pack.DeclaredCount;
        if (asset.MenuList is { } menus)
            return menus.DeclaredCount == menus.Slots.Count && menus.Slots.All(s =>
                s.Pointer == 0 || s.Menu is { } menu && Menu(menu));
        if (asset.Destructible is { } d)
            return d.DeclaredPieceCount == d.Pieces.Count && (d.PristineModelPointer == 0 || d.PristineModel != null) &&
                d.Pieces.All(p => p.Stages.Count == 5 && Text(p.Name) && Link(p.PrimarySoundPointer, p.DamageSound) &&
                    Link(p.SecondarySoundPointer, p.BurnSound) && Link(p.EffectPointer, p.BurnEffect) &&
                    p.Stages.All(s => Text(s.BreakNotify) && Text(s.LoopSound) && Link(s.SoundPointer, s.BreakSound) &&
                        Link(s.EffectPointer, s.BreakEffect) && (s.ModelPointer == 0 || s.Model != null) &&
                        s.ExtraModels.Count == 3 && (s.ExtraModel1Pointer == 0 || s.ExtraModels[0] != null) &&
                        (s.ExtraModel2Pointer == 0 || s.ExtraModels[1] != null) &&
                        (s.ExtraModel3Pointer == 0 || s.ExtraModels[2] != null)));
        if (asset.LoadedSound is { } sound)
            return Loaded(sound);
        if (asset.Sound is { } aliases)
            return aliases.Aliases.Count == aliases.DeclaredCount && aliases.Aliases.All(Alias);
        if (asset.WeaponPreview is { } weapon)
            return Weapon(asset, weapon);
        if (asset.Model is { } model)
            return Model(model);
        if (asset.ModelPieces is { } pieces)
            return pieces.DeclaredCount == pieces.Pieces.Count &&
                pieces.Pieces.All(p => p.ModelPointer == 0 || p.Model?.AssetName != null);
        if (asset.Image is { } image)
            return image.CanDecodeAllLevels(zone);
        if (asset.Material?.Details is { } m)
            return (m.TechniqueSetPointer == 0 || m.TechniqueSetName != null) &&
                m.Constants.Entries.Count == m.Constants.DeclaredCount &&
                m.States.Entries.Count == m.States.DeclaredCount && m.States.Entries.All(s => s.Words.HasValue) &&
                m.Settings.StateIndices.All(i => i == byte.MaxValue || i < m.States.DeclaredCount) &&
                m.Textures.Entries.Count == m.Textures.DeclaredCount &&
                m.Textures.Entries.All(t => !t.IsWater && (t.ResourcePointer == 0 || t.ImageName != null || t.Image?.Name != null));
        if (asset.Effect is { } fx)
            return fx.LoopingCount + fx.OneShotCount + fx.EmissionCount == fx.Elements.Count &&
                fx.Elements.All(e => e.Type <= 11 && (e.Type != 4 || e.Trail != null) &&
                    (e.Type is 7 or 8 || e.VisualSlotCount == e.VisualCount * (e.Type == 10 ? 2 : 1)) &&
                    e.References.All(r => r.Pointer == 0 || r.Name != null));
        if (asset.Shader is { } shader)
            return Program(shader.Stage, shader.Program);
        if (references.TechSets.TryGetValue(index, out var set))
        {
            _techniques ??= WaWTechniqueReferences.Create(WaWTechniqueReferences.EnumerateSets(references), references);
            return set.Techniques.Count == WaWTechSetReader.TechniqueCount && set.Techniques.All(Technique);
        }
        return false;
    }

    internal static bool AnimationComplete(WaWXAnim animation, byte[] bytes) =>
        animation.Bones.Count == animation.BoneCount && animation.Notifies.Count == animation.NotifyCount &&
        animation.Bones.All(b => b.ScriptString == 0 || b.Name != null) &&
        animation.Notifies.All(n => n.ScriptString == 0 || n.Name != null) &&
        animation.DecodePose(bytes, out _) != null;

    private uint Word(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(zone.AsSpan(offset));
    private ushort Half(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(zone.AsSpan(offset));

    private bool Collision(int start, WaWCollisionMap map) =>
        map.Data is { } d && d.Planes.Complete && d.Sides.Complete && d.Edges.Complete && d.Nodes.Complete &&
        d.Leaves.Complete && d.BrushNodes.Complete && d.LeafBrushes.Complete && d.LeafSurfaces.Complete &&
        d.Normals.Complete && d.Indices.Complete && d.Walkable.Complete && d.Borders.Complete && d.Submodels.Complete &&
        d.Visibility.Complete && (ulong)d.ClusterCount * d.ClusterBytes == (uint)d.Visibility.Count &&
        map.MaterialCount == Word(start + 0x18) && map.VertexCount == Word(start + 0x58) &&
        map.TriangleCount == Word(start + 0x70) && map.PartitionCount == Word(start + 0x84) &&
        map.TreeCount == Word(start + 0x8C) && map.BrushCount == Half(start + 0x9C) &&
        map.StaticModels.Count == map.StaticModelCount && map.DynamicEntities0.Count == Half(start + 0x106) &&
        map.DynamicEntities1.Count == Half(start + 0x108) && d.Constraints.Count == Word(start + 0x140) &&
        d.Constraints.All(Constraint) &&
        (map.MapEntitiesPointer == 0 || map.MapEntities is { TextOffset: >= 0 } ents && ents.TextLength == ents.DeclaredLength);

    private bool World(int start, WaWGraphicsWorld world) =>
        world.Data is { } d && d.Planes.Complete && d.Nodes.Complete && d.SkySurfaces.Complete &&
        (Word(start + 0x30) == 0 || d.SkyImage != null) && Text(d.SkyBoxModel) &&
        d.Brushes.Complete && d.LodChains.Complete && d.Lods.Complete && d.LodSurfaces.Complete &&
        world.IndexCount == Word(start + 0x10) && world.VertexCount == Word(start + 0x3C) &&
        world.LayerSize == Word(start + 0x4C) && world.Surfaces.Count == Word(start + 0x20) &&
        world.Models.Count == Word(start + 0x26C) && world.Lightmaps.Count == Word(start + 0x130) &&
        world.ReflectionProbes.Count == Word(start + 0x104) && world.ReflectionProbes.All(p => p.ImagePointer == 0 || p.Image != null) &&
        d.Cells.Count >= Word(start + 0x118) && d.Cells.All(c => c.Trees.Complete && c.PortalCount == c.Portals.Count &&
            c.Portals.All(p => p.Vertices.Complete) && c.CullGroups.Complete && c.ProbeIndices.Complete) &&
        (Word(start + 0x264) == 0 || d.Shadows.Count == Word(start + 0xFC)) &&
        d.Shadows.All(s => s.Models.Complete && s.Surfaces.Complete) &&
        (Word(start + 0x268) == 0 || d.LightRegions.Count == Word(start + 0xFC)) &&
        d.LightRegions.All(r => r.HullCount == r.Hulls.Count && r.Hulls.All(h => h.Axes.Complete));

    private static bool Text(WaWPhysicsText text) => text.Pointer == 0 || text.Value != null;
    private static bool Constraint(WaWPhysicsConstraint s) =>
        Text(s.First.Name) && Text(s.Second.Name) && MaterialLink(s.Material);
    private static bool MaterialLink(WaWModelMaterial link) => link.Pointer == 0 || link.Name != null;
    private bool Text(WaWMenuText text) => text.Pointer == 0 || references.ReadMenuText(text) != null;
    private bool Link(uint pointer, WaWMenuText text) => pointer == 0 || references.ReadMenuText(text) != null;

    private bool Menu(WaWMenu menu)
    {
        bool Statements(IReadOnlyList<WaWMenuStatement> statements) =>
            statements.All(s => Word(s.FieldOffset + 4) != 0 &&
                s.Tokens.All(t => t.Slot < s.DeclaredCount && Text(t.Text)));
        return menu.DeclaredItems == menu.ItemPointers.Count && menu.Items.Count == menu.ItemPointers.Count(p => p != 0) &&
            MaterialLink(menu.Background) && Text(menu.Name) && Text(menu.Group) && Text(menu.Font) && Text(menu.OnOpen) &&
            Text(menu.OnFocus) && Text(menu.OnClose) && Text(menu.OnEscape) && Text(menu.AllowedBinding) && Text(menu.SoundName) &&
            menu.Keys.All(k => Text(k.Script)) && Statements(menu.Statements) && menu.Items.All(i =>
                Text(i.Name) && Text(i.Group) && Text(i.Text) && Text(i.Dvar) && Text(i.DvarTest) && Text(i.EnableDvar) &&
                Text(i.EnumDvar) && Text(i.Action) && Text(i.OnFocus) && Text(i.LeaveFocus) && Text(i.OnAccept) &&
                Text(i.MouseEnter) && Text(i.MouseExit) && Text(i.MouseEnterText) && Text(i.MouseExitText) &&
                Text(i.OnSelectionChange) && MaterialLink(i.Background) && i.Keys.All(k => Text(k.Script)) && Statements(i.Statements) &&
                (i.Choices is not { } choices || choices.Count is >= 0 and <= 32 &&
                    choices.Slots.All(c => Text(c.Label) && Text(c.Text))) &&
                (i.ListBox is not { } box || box.ColumnCount is >= 0 and <= 16 && Text(box.OnDoubleClick) &&
                    MaterialLink(box.SelectIcon) && MaterialLink(box.Highlight) && MaterialLink(box.Background)));
    }

    private static bool Loaded(WaWLoadedSound sound) => sound.Name != null && sound.TableCount == sound.Table.Count &&
        sound.HeaderWords.Count == 5 && (sound.DataSize == 0 || sound.EmbeddedBytes == sound.DataSize && sound.EmbeddedOffset.HasValue);

    private static bool Alias(WaWSoundAlias alias)
    {
        if (alias.NamePointer != 0 && alias.Name == null || alias.SubtitleSource.Pointer != 0 && alias.Subtitle == null ||
            alias.SecondarySource.Pointer != 0 && alias.SecondaryAlias == null || alias.ChainSource.Pointer != 0 && alias.ChainAlias == null)
            return false;
        if (alias.FilePointer == 0) return true;
        if (alias.File is not { Name: not null } file) return false;
        if (file.Type == 1) return file.Loaded != null && Loaded(file.Loaded);
        if (file.Type is not (2 or 3) || file.DirectoryPointer != 0 && file.Directory == null) return false;
        if (file.PrimePointer == 0) return file.Type == 2;
        return file.Prime is { } prime && (prime.NamePointer == 0 || prime.Name != null) &&
            (prime.Size == 0 || prime.Offset.HasValue);
    }

    private bool Weapon(WaWAssetRange asset, WaWWeaponPreview weapon)
    {
        var header = WaWWeaponDefinition.Header(zone, asset);
        foreach (var field in WaWWeaponDefinition.Fields)
        {
            if (field.Kind is not (WaWWeaponKind.Reference or WaWWeaponKind.ScriptId) || field.ReadBits(header) == 0)
                continue;
            if (field.Offset is >= 0x888 and <= 0x894) continue; // Accuracy arrays are checked below.
            if (field.Offset == 0x270 && weapon.BounceSounds.Count > 0) continue;
            if (field.Offset is 0x99C or 0x9A0 && weapon.FlameTables.Any(t =>
                t.FirstPerson == (field.Offset == 0x99C) && t.Values.Count == 106)) continue;
            if (!weapon.FieldNames.ContainsKey(field.Offset) && !weapon.EmptyStringOffsets.Contains(field.Offset)) return false;
        }
        return weapon.Accuracy.All(c => c.Resolved && c.Points.Count == c.Count);
    }

    private WaWScriptString[]? _scripts;

    private bool Model(WaWModel model)
    {
        if (model.DeclaredSurfaces != model.Surfaces.Count || model.Surfaces.Count != model.Materials.Count ||
            model.DeclaredCollisionSurfaces != model.CollisionSurfaces.Count || model.DeclaredLods != model.Lods.Count ||
            model.Lods.Sum(l => l.SurfaceCount) != model.Surfaces.Count || !model.Materials.All(MaterialLink) ||
            model.CollisionSurfaces.Any(c => (uint)c.Bone >= model.BoneCount)) return false;
        int nextSurface = 0;
        foreach (var lod in model.Lods)
        {
            if (lod.FirstSurface != nextSurface) return false;
            nextSurface += lod.SurfaceCount;
        }
        if (_scripts == null && !WaWZoneAssetList.TryReadScriptStrings(zone, false, out _, out _, out _scripts)) return false;
        if (model.ReadBones(zone, _scripts).Any(b => b.Name == null || b.Info == null || b.Classification == null ||
            b.Position == null || b.BindRotation == null || b.Index >= model.RootCount &&
            (b.Parent == null || b.LocalRotation == null || b.LocalTranslation == null))) return false;
        // Check the spans here. The audit also decodes every mesh, UV and vertex weight.
        foreach (var s in model.Surfaces)
        {
            if (!WaWModel.Contains(zone, s.PositionOffset, s.VertexCount, 16) ||
                !WaWModel.Contains(zone, s.SecondaryVertexOffset, s.VertexCount, 16) ||
                !WaWModel.Contains(zone, s.IndexOffset, s.TriangleCount, 6) ||
                s.Skin is not { } skin || skin.RigidCount != s.RigidGroups.Count ||
                s.RigidGroups.Any(g => g.TreePointer != 0 && g.Tree == null)) return false;
            int words = skin.One + 3 * skin.Two + 5 * skin.Three + 7 * skin.Four;
            if (words > 0 && !WaWModel.Contains(zone, skin.BlendOffset, words, 2)) return false;
        }
        return true;
    }

    private bool Technique(WaWTechnique technique)
    {
        if (technique.Pointer == 0) return true;
        var links = _techniques!;
        if (technique.Pointer != uint.MaxValue && !links.TryResolve(technique.Pointer, out technique)) return false;
        if (technique.Name == null && links.ResolveName(technique.NamePointer) == null) return false;
        foreach (var pass in technique.Passes)
        {
            if (pass.DeclarationPointer != 0 && pass.Declaration == null ||
                pass.Arguments.Count != pass.PerPrimitiveCount + pass.PerObjectCount + pass.StableCount ||
                pass.Arguments.Any(a => a.Stage == null || a.Type is 1 or 7 && a.Value != 0 && a.Literal == null) ||
                pass.VertexShaderPointer != 0 && !Program(WaWShaderStage.Vertex,
                    links.ResolveShader(WaWShaderStage.Vertex, pass.VertexShaderPointer, pass.VertexProgram)) ||
                pass.PixelShaderPointer != 0 && !Program(WaWShaderStage.Pixel,
                    links.ResolveShader(WaWShaderStage.Pixel, pass.PixelShaderPointer, pass.PixelProgram))) return false;
        }
        return true;
    }

    private bool Program(WaWShaderStage stage, WaWShaderProgram? shader)
    {
        if (shader is not { } p) return false;
        if (p.ProgramSize == 0)
        {
            // A named shader reference has a complete local identity but no local program.
            return p.Name is { Length: > 1 } name ? zone[name.FileOffset] == (byte)','
                : _techniques?.ResolveName(p.NamePointer)?.StartsWith(',') == true;
        }
        if (p.ProgramOffset is not int offset) return false;
        var key = (stage, offset, p.ProgramSize);
        if (!_programs.TryGetValue(key, out bool ok))
            _programs[key] = ok = WaWCgProgram.Read(zone, p, stage) != null;
        return ok;
    }
}
