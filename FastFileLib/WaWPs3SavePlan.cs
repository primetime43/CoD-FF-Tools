using System.Buffers.Binary;
using FastFileLib.GameDefinitions;

namespace FastFileLib;

/// <summary>Independent expectations for an editor save, in the original zone's coordinates.</summary>
public sealed class WaWPs3SavePlan
{
    private readonly byte[] _expected;
    private HashSet<(int Offset, int Size)>? _streamedFaces;
    private readonly ZoneAssetCatalog _original;
    private readonly IReadOnlyDictionary<int, byte[]> _rawFiles;
    private readonly Dictionary<int, Dictionary<int, string>> _weaponLinks = [];
    private readonly Dictionary<int, string[]> _weaponTables = [];
    private readonly List<WaWPropPlacementEdit> _placements = [];
    private readonly Dictionary<int, WaWPropCollision> _collisionPairs = [];
    private byte[]? _removalDigest;
    private byte[]? _tableDigest;
    private int _remainingDraws, _remainingColliders;

    // Table text is spliced last, when earlier edits may already have moved its file offsets.
    public byte[] EditStringTables(byte[] data, IReadOnlyCollection<WaWStringTableEdit> edits)
    {
        if (_tableDigest != null) throw new InvalidDataException("Apply all table edits together.");
        var structure = WaWPs3Validator.VerifyStructure(data, out var refs);
        Verify(data, structure, refs);
        byte[] result = WaWStringTableEditor.Replace(data, edits);
        _tableDigest = System.Security.Cryptography.SHA256.HashData(result);
        return result;
    }

    /// <summary>Last operation after fixed edits and rawfile relocation. Re-read the candidate at its new offsets.</summary>
    public byte[] RemovePlacements(byte[] data, int pool, IReadOnlyCollection<int> indices)
    {
        if (_removalDigest != null || _placements.Any(p => p.Pool == pool && indices.Contains(p.Index)))
            throw new InvalidDataException("Apply all removals together and omit pose edits for removed instances.");
        var structure = WaWPs3Validator.VerifyStructure(data, out var refs);
        Verify(data, structure, refs);
        var world = refs?.AssetRanges.FirstOrDefault(r => r.PoolOffset == pool).GraphicsWorld
            ?? throw new InvalidDataException("Missing graphics world for placement removal.");
        var removal = new WaWPropRemoval(data, refs.AssetRanges, world, indices);
        var result = removal.Rebuild();
        _remainingDraws = world.Models.Count - indices.Count;
        _remainingColliders = refs.AssetRanges.Single(r => r.CollisionMap.HasValue).CollisionMap!.Value.StaticModels.Count - indices.Count;
        _removalDigest = System.Security.Cryptography.SHA256.HashData(result);
        return result;
    }

    /// <summary>Apply to the save candidate before any rawfile relocation. Keep the open zone unchanged.</summary>
    public void ApplyPlacement(byte[] data, WaWAssetRange world, int index, WaWPropPose pose) =>
        ApplyPlacement(data, world, index, pose, null);

    /// <summary>Returns true when the draw and its matching static collider were both updated.</summary>
    public bool ApplyPlacement(byte[] data, WaWAssetRange world, int index, WaWPropPose pose,
        IReadOnlyList<WaWAssetRange>? ranges)
    {
        if (data.Length != _expected.Length || _removalDigest != null)
            throw new InvalidDataException("Apply placement edits before raw file resizing or removal.");
        if (world.GraphicsWorld is { GeometryOnly: true })
            throw new InvalidDataException("Use a native fixed-layout save for this graphics world.");
        var edit = WaWPropPlacementEdit.Create(data, world, index, pose);
        if (!_collisionPairs.TryGetValue(world.PoolOffset, out var pairs))
        {
            if (ranges == null)
            {
                WaWPs3Validator.VerifyStructure(_expected, out var source);
                ranges = source?.AssetRanges ?? throw new InvalidDataException("Missing placement metadata.");
            }
            var original = ranges.FirstOrDefault(r => r.PoolOffset == world.PoolOffset).GraphicsWorld
                ?? throw new InvalidDataException("Missing original graphics world.");
            pairs = new WaWPropCollision(_expected, ranges, original);
            _collisionPairs.Add(world.PoolOffset, pairs);
        }
        var collision = WaWPropCollisionEdit.Create(data, pairs, world.GraphicsWorld!.Models[index], edit);
        if (!Matches(edit.TransformOffset - 4, 0x3C) ||
            edit.Bounds != null && !Matches(edit.BoundsOffset, 0x1C) ||
            collision != null && !Matches(collision.Offset, 0x50))
            throw new InvalidDataException($"XModel instance {index} has changed since the map was opened. Reload the original file.");

        ExpectBytes(edit.TransformOffset, edit.Transform);
        if (edit.Bounds != null) ExpectBytes(edit.BoundsOffset, edit.Bounds);
        if (collision != null)
        {
            ExpectBytes(collision.Offset + 8, collision.Bytes);
            collision.Bytes.CopyTo(data, collision.Offset + 8);
        }
        edit.Transform.CopyTo(data, edit.TransformOffset);
        edit.Bounds?.CopyTo(data, edit.BoundsOffset);
        _placements.Add(edit with { Collision = collision });
        return collision != null;

        bool Matches(int offset, int size) => data.AsSpan(offset, size).SequenceEqual(_expected.AsSpan(offset, size));
    }

    public void ExpectWeaponLinks(WaWAssetRange weapon)
    {
        if (!WaWWeaponDefinition.CanEdit(weapon))
            throw new InvalidDataException("Expected a local PS3 weapon definition.");
        _weaponLinks[weapon.PoolOffset] = weapon.WeaponPreview!.Links()
            .Where(link => link.HeaderOffset.HasValue).ToDictionary(link => link.HeaderOffset!.Value, link => link.Name);
        _weaponTables[weapon.PoolOffset] = TableValues(weapon).ToArray();
    }

    // Raw file resizes can move child arrays. Compare logical slots after relocation.
    private static IEnumerable<string> TableValues(WaWAssetRange weapon) =>
        WaWWeaponTableEditor.Rows(weapon).Select(row => $"{row.Parent}/{row.Name}/{row.Value}");

    private readonly Dictionary<(int Pool, int Field), string> _providers = [];

    public void ExpectWeaponProvider(int pool, int field, string path) =>
        _providers[(pool, field)] = Path.GetFullPath(path);

    internal bool NeedsAssetMetadata => _weaponLinks.Count != 0 || _providers.Count != 0 || _placements.Count != 0 || _removalDigest != null;

    internal void VerifyProviders(WaWStringReferences? references, string zonePath, string? fastFilePath)
    {
        if (_providers.Count == 0) return;
        if (references == null) throw new InvalidDataException("Missing weapon metadata.");
        var dependencies = WaWAssetDependencies.Read(references);
        foreach (var group in _providers.GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key.Equals(Path.GetFullPath(zonePath), StringComparison.OrdinalIgnoreCase) ||
                fastFilePath != null && group.Key.Equals(Path.GetFullPath(fastFilePath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a different destination. A weapon depends on this companion file.");
            var provider = WaWWeaponProvider.Load(group.Key);
            foreach (var ((pool, field), _) in group)
            {
                var weapon = references.AssetRanges.FirstOrDefault(r => r.PoolOffset == pool);
                var link = weapon.WeaponPreview?.Links().FirstOrDefault(l => l.HeaderOffset == field);
                if (link == null || !provider.Supplies(link) ||
                    !dependencies.ReferencesExternal(weapon.StartOffset, new(link.Type, link.Name)))
                    throw new InvalidDataException($"Could not verify '{link?.Name}' at pool 0x{pool:X}, field +0x{field:X} against {group.Key}.");
            }
        }
    }

    public WaWPs3SavePlan(string originalZonePath, ZoneAssetCatalog original, IReadOnlyDictionary<int, byte[]> rawFiles)
    {
        _expected = File.ReadAllBytes(originalZonePath);
        _original = original;
        _rawFiles = rawFiles;
    }

    // Save As can repair a raw-only file even when there are no payload edits.
    // Verify the original independently before allowing this single header change.
    public void RepairWholeZoneBlock4(byte[] data)
    {
        var original = WaWPs3Validator.VerifyStructure(_expected);
        if (_rawFiles.Count != 0 || !original.UsesWholeZoneBlock4 || !_expected.AsSpan().SequenceEqual(data))
            throw new InvalidDataException("Block 4 repair requires the unchanged rawfile-only zone with a whole-zone allocation.");

        const int offset = FastFileConstants.BlockSizeLargeOffset;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), (uint)original.VerifiedBlock4);
        BinaryPrimitives.WriteUInt32BigEndian(_expected.AsSpan(offset), (uint)original.VerifiedBlock4);
    }

    public void ExpectBytes(int offset, ReadOnlySpan<byte> bytes)
    {
        var asset = _original.Entries.FirstOrDefault(a => a.Body is { Verified: true } body &&
            offset >= body.StartOffset && offset < body.EndOffset);
        // Delayed image streams follow the last asset. Only a complete face, without
        // its alignment padding, can be a save expectation in that region.
        if (asset == null && _original.Entries.LastOrDefault()?.Body is { Verified: true } last &&
            offset >= last.EndOffset && offset <= _expected.Length - bytes.Length)
        {
            _streamedFaces ??= WaWImageReplacement.VerifiedImages(_expected)
                .Where(i => i.IsStreamed && i.CanReplace(_expected))
                .SelectMany(i => Enumerable.Range(0, i.FaceCount).Select(face => (i.GetMipOffset(0, face), i.ChainSize)))
                .ToHashSet();
            if (!_streamedFaces.Contains((offset, bytes.Length)))
                throw new InvalidDataException($"Edit at 0x{offset:X} must match a verified streamed image face.");
            bytes.CopyTo(_expected.AsSpan(offset));
            return;
        }
        if (asset?.Body is not { } range || bytes.Length > range.EndOffset - offset ||
            range.TypeId == (uint)CoD5AssetTypePS3.rawfile || offset > _expected.Length - bytes.Length)
            throw new InvalidDataException($"Edit at 0x{offset:X} must fit in one verified, non-raw asset.");
        bytes.CopyTo(_expected.AsSpan(offset));
    }

    internal void Verify(byte[] saved, WaWZoneValidation structure, WaWStringReferences? references = null)
    {
        if (_tableDigest != null)
        {
            if (!System.Security.Cryptography.SHA256.HashData(saved).AsSpan().SequenceEqual(_tableDigest))
                throw new InvalidDataException("The reopened zone differs from the verified string table edits.");
            return;
        }
        if (_removalDigest != null)
        {
            if (references?.AssetRanges.SingleOrDefault(r => r.GraphicsWorld != null).GraphicsWorld?.Models.Count != _remainingDraws ||
                references.AssetRanges.SingleOrDefault(r => r.CollisionMap.HasValue).CollisionMap?.StaticModels.Count != _remainingColliders ||
                !System.Security.Cryptography.SHA256.HashData(saved).AsSpan().SequenceEqual(_removalDigest))
                throw new InvalidDataException("The reopened zone does not match the requested placement removals.");
            return;
        }
        foreach (var group in _placements.GroupBy(edit => edit.Pool))
        {
            var ranges = references?.AssetRanges ?? throw new InvalidDataException("Missing placement metadata.");
            var world = ranges.FirstOrDefault(asset => asset.PoolOffset == group.Key);
            var graphics = world.GraphicsWorld
                ?? throw new InvalidDataException("Missing graphics world metadata.");
            var pairs = new WaWPropCollision(saved, ranges, graphics);
            foreach (var edit in group)
            {
                edit.Verify(saved, world);
                if (pairs.Copies(edit.Index) is { Count: > 1 } copies &&
                    copies.Except(_collisionPairs[group.Key].Copies(edit.Index)).Any())
                    throw new InvalidDataException($"XModel #{edit.Index} would create a new stack of identical placements. Move it away from the other copy.");
                if (pairs.Find(edit.Index) != edit.Collision?.Index)
                    throw new InvalidDataException($"The collision link changed for XModel #{edit.Index}.");
                edit.Collision?.Verify(saved, graphics.Models[edit.Index], ranges);
            }
        }
        foreach (var (pool, links) in _weaponLinks)
        {
            WaWWeaponLinkEditor.CheckLinks(references ?? throw new InvalidDataException("Missing weapon metadata."), pool, links);
            var weapon = references.AssetRanges.FirstOrDefault(r => r.PoolOffset == pool);
            if (weapon.WeaponPreview == null || !_weaponTables[pool].SequenceEqual(TableValues(weapon)))
                throw new InvalidDataException($"Weapon tables at pool 0x{pool:X} changed during save.");
        }
        var entries = structure.Catalog.Entries;
        if (entries.Count != _original.Entries.Count || _expected.Length < FastFileConstants.ZoneHeaderSize_PS3)
            throw new InvalidDataException("The original zone header or asset count changed.");

        // Resizes can change only these two allocation words before the first asset.
        int delta = saved.Length - _expected.Length;
        int block4 = FastFileConstants.BlockSizeLargeOffset;
        if (_rawFiles.Count > 0)
        {
            long expectedSize = (long)BinaryPrimitives.ReadUInt32BigEndian(_expected) + delta;
            if (BinaryPrimitives.ReadUInt32BigEndian(saved) != expectedSize)
                throw new InvalidDataException("The saved zone size does not reflect the requested raw file edits.");
            Check(_expected.AsSpan(4, block4 - 4), saved.AsSpan(4, block4 - 4), 4, "zone header");
            if (structure.DeclaredBlock4 != structure.VerifiedBlock4 &&
                !saved.AsSpan(block4, 4).SequenceEqual(_expected.AsSpan(block4, 4)))
                throw new InvalidDataException("Unexpected block 4 allocation after saving.");
        }

        int source = _rawFiles.Count == 0 ? 0 : block4 + 4;
        var expected = _expected;
        if (_rawFiles.Keys.Any(offset => offset < 0 || offset > _expected.Length - 12))
            throw new InvalidDataException("A requested raw file header is outside the original zone.");
        if (_rawFiles.Any(edit => edit.Value.Length != BinaryPrimitives.ReadInt32BigEndian(_expected.AsSpan(edit.Key + 4))))
        {
            var relocation = WaWBlock4Relocation.Prepare(_expected, _rawFiles, out expected);
            if (structure.VerifiedBlock4 != relocation.RequiredSize)
                throw new InvalidDataException("The saved allocation does not match the requested resizes.");
        }
        int destination = source;
        int edits = 0;
        foreach (var old in _original.Entries)
        {
            var current = entries[old.Index];
            string name = $"asset #{old.Index + 1} ({old.TypeName} {old.DisplayName})";
            if (old.PoolOffset != current.PoolOffset || old.TypeId != current.TypeId ||
                old.Body is not { Verified: true } before || current.Body is not { Verified: true } after ||
                before.EndOffset > _expected.Length || before.StartOffset < source || after.StartOffset < destination)
                throw new InvalidDataException($"Could not match the original {name} to a verified saved range.");

            Check(_expected.AsSpan(source, before.StartOffset - source),
                saved.AsSpan(destination, after.StartOffset - destination), destination, $"data before {name}");
            if (_rawFiles.TryGetValue(before.StartOffset, out var content))
            {
                CheckRawFile(expected, saved, before, after, content, name);
                edits++;
            }
            else
            {
                Check(expected.AsSpan(before.StartOffset, before.EndOffset - before.StartOffset),
                    saved.AsSpan(after.StartOffset, after.EndOffset - after.StartOffset), after.StartOffset, name);
            }
            source = before.EndOffset;
            destination = after.EndOffset;
        }
        if (edits != _rawFiles.Count)
            throw new InvalidDataException("A requested raw file edit has no verified original asset.");
        Check(_expected.AsSpan(source), saved.AsSpan(destination), destination, "trailing zone data");
    }

    private static void CheckRawFile(byte[] expected, byte[] saved, ZoneAssetBody before, ZoneAssetBody after, byte[] content, string name)
    {
        int old = before.StartOffset, current = after.StartOffset;
        if (before.TypeId != (uint)CoD5AssetTypePS3.rawfile || before.Name != after.Name ||
            !RawFileScanner.TryReadWaWRawFile(expected, old, out _, out int oldData, out int oldSize) ||
            !RawFileScanner.TryReadWaWRawFile(saved, current, out _, out int data, out int size) ||
            oldData + oldSize > before.EndOffset || data + size > after.EndOffset)
            throw new InvalidDataException($"Could not reopen the edited {name}.");

        // The length word at +4 and the payload are the only changeable parts.
        Check(expected.AsSpan(old, 4), saved.AsSpan(current, 4), current, name);
        Check(expected.AsSpan(old + 8, oldData - old - 8), saved.AsSpan(current + 8, data - current - 8), current + 8, name);
        Check(content, saved.AsSpan(data, size), data, name);
        Check(expected.AsSpan(oldData + oldSize, before.EndOffset - oldData - oldSize),
            saved.AsSpan(data + size, after.EndOffset - data - size), data + size, name);
    }

    private static void Check(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> saved, int offset, string label)
    {
        if (!expected.SequenceEqual(saved))
            throw new InvalidDataException($"Save verification failed for {label} at zone offset 0x{offset + expected.CommonPrefixLength(saved):X}.");
    }
}
