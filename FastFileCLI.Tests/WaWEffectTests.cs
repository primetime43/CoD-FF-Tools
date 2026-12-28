using System.Buffers.Binary;
using System.Numerics;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWEffectTests
{
    private static byte[] SpriteZone(bool loop = false)
    {
        var zone = new byte[0x64 + 0x100 + 2 * 0x60 + 2 * 0x30];
        WriteWord(zone, 0, (uint)zone.Length - 0x24);
        WriteWord(zone, 8, 0x10B0);
        WriteWord(zone, 0x18, 556);
        WriteWord(zone, 0x2C, 1);
        WriteWord(zone, 0x30, uint.MaxValue);
        WriteWord(zone, 0x34, 0x1C);
        WriteWord(zone, 0x38, uint.MaxValue);
        WriteWord(zone, 0x3C, uint.MaxValue);
        WriteWord(zone, 0x48, loop ? 80u : 0);
        WriteWord(zone, loop ? 0x4C : 0x50, 1);
        WriteWord(zone, 0x5C, uint.MaxValue);
        "fx1\0"u8.CopyTo(zone.AsSpan(0x60));
        const int p = 0x64;
        WriteWord(zone, p + 4, loop ? 40u : 1);
        WriteWord(zone, p + 8, loop ? 3u : 0);
        WriteWord(zone, p + 0x28, 10);
        WriteWord(zone, p + 0x30, 100);
        zone[p + 0xB5] = zone[p + 0xB6] = zone[p + 0xB7] = 1;
        WriteWord(zone, p + 0xB8, uint.MaxValue);
        WriteWord(zone, p + 0xBC, uint.MaxValue);
        const int velocity = p + 0x100, appearance = velocity + 0xC0;
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(velocity + 0x60 + 24), 0.1f);
        for (int i = 0; i < 2; i++)
        {
            int sample = appearance + i * 0x30;
            WriteWord(zone, sample, i == 0 ? 0xFF0000FF : 0x0000FFFF);
            WriteWord(zone, sample + 24, i == 0 ? 0xFF0000FF : 0x0000FFFF);
            BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(sample + 12), 2 + 4 * i);
            BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(sample + 16), 1);
        }
        return zone;
    }

    private static WaWAssetRange Read(byte[] zone)
    {
        var structure = WaWPs3Validator.VerifyStructure(zone, out var references);
        Assert.DoesNotContain(structure.Issues, i => i.Severity != WaWValidationSeverity.Warning);
        return Assert.Single(references!.AssetRanges);
    }

    [Fact]
    public void CurvesPreviewWithoutMutatingTheZoneAndSurviveVerifiedSave()
    {
        using var dir = new TempDir();
        var zone = SpriteZone();
        var original = zone.ToArray();
        var asset = Read(zone);
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", zone),
            WaWPs3Validator.VerifyStructure(zone).Catalog, new Dictionary<int, byte[]>());
        var edit = new WaWEffectCurves(zone, asset, 0);
        var stale = new WaWEffectCurves(zone, asset, 0);
        edit.Set(WaWCurveChannel.Width, false, 0, 6);
        edit.Set(WaWCurveChannel.Green, false, 0, 128);
        edit.Set(WaWCurveChannel.Alpha, true, 1, 0);
        edit.Set(WaWCurveChannel.LocalY, false, 1, .2f);
        edit.Set(WaWCurveChannel.WorldZ, true, 0, -.4f);
        var particle = Assert.Single(new WaWEffectPlayback(zone, [edit.Preview]).Sample(60));
        Assert.Equal(6, particle.Radius.X);
        Assert.Equal(5, particle.Position.Y, 4);
        Assert.InRange(particle.Color.W, .5f, 1f);
        Assert.Equal(original, zone);
        var change = edit.Apply(zone);
        plan.ExpectBytes(change.Offset, zone.AsSpan(change.Offset, change.Size));
        var details = WaWEffectCurves.Compare(change.OriginalBytes, zone.AsSpan(change.Offset, change.Size).ToArray(), 2).ToArray();
        Assert.Equal(7, details.Length);
        Assert.Contains(details, d => d.After == "#FF8000FF");
        string output = Path.Combine(dir.Path, "result.ff");
        WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "result.zone"), output, plan);
        var (saved, read) = WaWEffectEditor.ReadCompanion(output);
        Assert.Equal(zone, saved);
        var emitter = read.AssetRanges[0].Effect!.Elements[0];
        Assert.Equal(-.2f, emitter.ReadVelocity(saved, 1).World.DisplacementVariation.Z);
        Assert.Equal(0x0000FF00u, emitter.ReadAppearance(saved, 1).Variation.Rgba);
        Assert.Equal(particle, Assert.Single(new WaWEffectPlayback(saved, [emitter]).Sample(60)));
        stale.Set(WaWCurveChannel.Red, false, 1, 111);
        Assert.Throws<InvalidDataException>(() => stale.Apply(zone));
        Assert.Equal(saved, zone);
    }

    [Fact]
    public void EditingInteriorVelocitySampleUpdatesBothAdjacentIntervalsOnlyOnSelectedAxis()
    {
        const int velocity = 0x164;
        var source = SpriteZone();
        byte[] zone = [.. source.AsSpan(0, velocity + 0x60), .. new byte[0x60], .. source.AsSpan(velocity + 0x60)];
        WriteWord(zone, 0, (uint)zone.Length - 0x24);
        WriteWord(zone, 0x18, 556 + 0x60);
        zone[0x64 + 0xB6] = 2;
        var edit = new WaWEffectCurves(zone, Read(zone), 0);
        var expected = zone.ToArray();
        edit.Set(WaWCurveChannel.WorldZ, true, 1, .5f);
        const int z = velocity + 0x30 + 12 + 8;
        BinaryPrimitives.WriteSingleBigEndian(expected.AsSpan(z + 0x60), .5f);
        BinaryPrimitives.WriteSingleBigEndian(expected.AsSpan(z + 0x60 + 24), .25f);
        BinaryPrimitives.WriteSingleBigEndian(expected.AsSpan(z + 0xC0 + 24), .5f);
        edit.Apply(zone);
        Assert.Equal(expected, zone);
    }

    [Fact]
    public void CurveResetInvalidInputAndDisplacementIntegration()
    {
        var zone = SpriteZone();
        var edit = new WaWEffectCurves(zone, Read(zone), 0);
        Assert.Throws<InvalidDataException>(() => edit.Set(WaWCurveChannel.Alpha, false, 0, 256));
        Assert.Throws<InvalidDataException>(() => edit.Set(WaWCurveChannel.Height, false, 0, -1));
        Assert.Throws<InvalidDataException>(() => edit.Set(WaWCurveChannel.LocalX, true, 0, float.NaN));
        Assert.False(edit.Changed);
        edit.Set(WaWCurveChannel.LocalX, false, 0, .25f);
        edit.Set(WaWCurveChannel.LocalX, false, 1, .75f);
        Assert.Equal(.6f, edit.Preview.ReadVelocity(zone, 1).Local.Displacement.X, 5);
        edit.Set(WaWCurveChannel.LocalX, false, 0, 0);
        edit.Set(WaWCurveChannel.LocalX, false, 1, 0);
        Assert.False(edit.Changed);
        edit.Set(WaWCurveChannel.Height, true, 1, -.5f);
        edit.Reset();
        Assert.False(edit.Changed);
        Assert.Throws<InvalidDataException>(() => edit.Apply(zone));
    }

    [Fact]
    public void SamplesSerializedDisplacementColorAndSizeAtAnyTime()
    {
        var zone = SpriteZone();
        var elements = Read(zone).Effect!.Elements;
        var clip = new WaWEffectPlayback(zone, elements);
        Assert.Equal(110, clip.Duration);
        Assert.Empty(clip.Sample(9));
        var particle = Assert.Single(clip.Sample(60));
        Assert.Equal(5f, particle.Position.X, 3);
        Assert.Equal(4f, particle.Radius.X);
        Assert.Equal(0.5f, particle.Color.X);
        Assert.Equal(0.5f, particle.Color.Z);
        Assert.Empty(clip.Sample(110));
        Assert.Equal(particle, Assert.Single(clip.Sample(60)));
        Assert.Empty(new WaWEffectPlayback(zone, [elements[0] with { Group = WaWEffectElementGroup.Emission }]).Sample(60));
    }

    [Fact]
    public void ReadsEffectSettingsAndSamplePairsInStreamOrder()
    {
        var zone = SpriteZone();
        const int p = 0x64, velocity = p + 0x100, appearance = velocity + 0xC0;
        WriteWord(zone, 0x40, 0x100);
        WriteWord(zone, 0x44, 700);
        zone[0x58] = 3;
        void Float(int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(offset), value);
        Float(p + 0x14, 2);
        Float(p + 0x18, 5);
        Float(p + 0x48, 7);
        Float(p + 0x84, -1.5f);
        Float(p + 0xB0, .25f);
        Float(p + 0xD8, 12);
        Float(p + 0xF4, .125f);
        WriteWord(zone, p + 0xA8, 0x00011402);
        WriteWord(zone, p + 0xAC, 0x02010008);
        WriteWord(zone, p + 0xFC, 0x01800100);
        Float(velocity + 0x30 + 4, 4);
        Float(velocity + 0x30 + 36, 3);
        Float(appearance + 24 + 20, .5f);

        var effect = Read(zone).Effect!;
        Assert.Equal(0x100u, effect.Flags);
        Assert.Equal(700u, effect.TotalSize);
        Assert.Equal(3, effect.Priority);
        var emitter = Assert.Single(effect.Elements);
        Assert.Equal(new WaWEffectRange(2, 5), emitter.FadeIn);
        Assert.Equal(7, emitter.Origin.Z.Base);
        Assert.Equal(-1.5f, emitter.AngularVelocity.Y.Amplitude);
        Assert.Equal(new WaWEffectAtlas(0, 1, 20, 2, 2, 1, 8), emitter.Atlas);
        Assert.Equal(.25f, emitter.WindInfluence);
        Assert.Equal(12, emitter.CollisionMax.Z);
        Assert.Equal(.125f, emitter.EmissionVariance.Amplitude);
        Assert.Equal(128, emitter.LightingFraction);
        Assert.Equal(2, emitter.VelocityCount);
        Assert.Equal(2, emitter.AppearanceCount);
        Assert.Equal(4, emitter.ReadVelocity(zone, 0).World.Velocity.Y);
        Assert.Equal(3, emitter.ReadVelocity(zone, 0).World.DisplacementVariation.X);
        Assert.Equal(.1f, emitter.ReadVelocity(zone, 1).Local.Displacement.X);
        Assert.Equal(.5f, emitter.ReadAppearance(zone, 0).Variation.Scale);
        Assert.Equal(0x0000FFFFu, emitter.ReadAppearance(zone, 1).Base.Rgba);
        Assert.Throws<ArgumentOutOfRangeException>(() => emitter.ReadVelocity(zone, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => emitter.ReadAppearance(zone, -1));
        var particle = Assert.Single(new WaWEffectPlayback(zone, effect.Elements).Sample(60));
        Assert.Equal(7, particle.Position.Z);
        Assert.Equal(2, particle.Frame);
    }

    private static byte[] TrailZone()
    {
        var sprite = SpriteZone();
        int trail = sprite.Length;
        byte[] zone = [.. sprite, .. new byte[0x1C + 2 * 0x14 + 4]];
        WriteWord(zone, 0, (uint)zone.Length - 0x24);
        WriteWord(zone, 0x18, 556 + 72);
        zone[0x64 + 0xB4] = 4;
        WriteWord(zone, 0x64 + 0xF8, uint.MaxValue);
        WriteWord(zone, trail, unchecked((uint)-10000));
        WriteWord(zone, trail + 4, 256);
        WriteWord(zone, trail + 8, 512);
        WriteWord(zone, trail + 12, 2);
        WriteWord(zone, trail + 16, uint.MaxValue);
        WriteWord(zone, trail + 20, 2);
        WriteWord(zone, trail + 24, uint.MaxValue);
        int second = trail + 0x1C + 0x14;
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(second), -1);
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(second + 12), 1);
        BinaryPrimitives.WriteSingleBigEndian(zone.AsSpan(second + 16), .5f);
        zone[^1] = 1;
        return zone;
    }

    [Fact]
    public void TrailPreservesSignedScrollAndIndexedCrossSection()
    {
        var zone = TrailZone();
        var asset = Read(zone);
        Assert.Equal(zone.Length, asset.EndOffset);
        var trail = Assert.IsType<WaWEffectTrail>(Assert.Single(asset.Effect!.Elements).Trail);
        Assert.Equal(-10000, trail.ScrollMilliseconds);
        Assert.Equal(256, trail.RepeatDistance);
        Assert.Equal(512, trail.SplitDistance);
        Assert.Equal(2, trail.VertexCount);
        Assert.Equal(2, trail.IndexCount);
        Assert.Equal(1, trail.ReadIndex(zone, 1));
        Assert.Equal(new WaWTrailVertex(-Vector2.UnitX, Vector2.UnitY, .5f), trail.ReadVertex(zone, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => trail.ReadIndex(zone, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => trail.ReadVertex(zone, -1));
    }

    [Fact]
    public void TrailSweepsIndexedProfileWithSignedScrollAndInterpolatedCurves()
    {
        var zone = TrailZone();
        var element = Assert.Single(Read(zone).Effect!.Elements);
        var clip = new WaWEffectPlayback(zone, [element]);
        Assert.True(clip.HasPreview);
        Assert.Equal(1, clip.TrailEmitters);
        Assert.Equal(0, clip.SpriteEmitters);
        Assert.Empty(clip.Sample(60));
        Assert.Empty(clip.SampleTrails(10));
        Assert.Empty(clip.SampleTrails(110));

        var quad = Assert.Single(clip.SampleTrails(60, 1000));
        Assert.Equal(Vector3.Zero, quad.A.Position);
        Assert.Equal(new Vector3(0, -2, 0), quad.B.Position);
        // 50 units of travel, plus 5 units of integrated displacement.
        Assert.Equal(new Vector3(-45, -4, 0), quad.C.Position);
        Assert.Equal(new Vector4(.5f, 0, .5f, 1), quad.C.Color);
        Assert.Equal(50f / 256 - .005f, quad.A.UV.X, 5);
        Assert.Equal(new Vector2(-.005f, .5f), quad.C.UV);
        Assert.Null(quad.Image);
        Assert.Equal(-20, Assert.Single(clip.SampleTrails(60, 500)).C.Position.X);
        Assert.Equal(quad, Assert.Single(clip.SampleTrails(60, 1000)));
    }

    [Fact]
    public void TrailUsesDistanceSplitsAndLeavesCapacityForSprites()
    {
        var zone = TrailZone();
        var element = Assert.Single(Read(zone).Effect!.Elements);
        var looping = element with
        {
            Group = WaWEffectElementGroup.Looping, LoopInterval = 1, RepeatCount = int.MaxValue,
            Trail = element.Trail! with { SplitDistance = 20, ScrollMilliseconds = 0 }
        };
        var sprite = element with { Type = 0, Trail = null };
        var clip = new WaWEffectPlayback(zone, [looping, sprite]);
        Assert.Single(clip.Sample(60));
        var quads = clip.SampleTrails(60, 1000).ToArray();
        Assert.Equal(3, quads.Length);
        Assert.Equal(40f / 256, quads[0].D.UV.X);
        Assert.Equal(quads[0].D, quads[1].A);
        Assert.Equal(quads[1].C, quads[2].B);
        Assert.Equal(0, quads[2].D.UV.X);
        Assert.Equal(5, clip.SampleTrails(210, 1000).Count());
        Assert.Equal(quads, clip.SampleTrails(60, 1000));

        var finite = new WaWEffectPlayback(zone, [looping with { RepeatCount = 41 }]);
        Assert.Equal(150, finite.Duration);
        Assert.Equal(-9, finite.SampleTrails(60, 1000).First().A.Position.X);
        Assert.Empty(finite.SampleTrails(150));
    }

    [Fact]
    public void TrailRespectsIndexOrderAndDrawsMatchingBackFacesOnce()
    {
        var zone = TrailZone();
        var element = Assert.Single(Read(zone).Effect!.Elements);
        byte[] bothSides = [.. zone[..^4], 0, 1, 0, 0, 0, 0, 0, 1];
        var profile = element.Trail! with { IndexCount = 4 };
        var clip = new WaWEffectPlayback(bothSides, [element with { Trail = profile }]);
        var quad = Assert.Single(clip.SampleTrails(60));
        Assert.Equal(-2, quad.A.Position.Y);
        Assert.Equal(0, quad.B.Position.Y);
        Assert.Equal(.5f, quad.A.UV.Y);
    }

    [Fact]
    public void TrailBoundsWorkAndSkipsUnusableProfiles()
    {
        var zone = TrailZone();
        var element = Assert.Single(Read(zone).Effect!.Elements);
        var dense = element with { Trail = element.Trail! with { SplitDistance = 1 }, Lifetime = new(5000, 0) };
        var clip = new WaWEffectPlayback(zone, [dense]);
        Assert.Equal(WaWEffectPlayback.MaxTrailQuads, clip.SampleTrails(4500, 1000).Count());
        Assert.Throws<ArgumentOutOfRangeException>(() => clip.SampleTrails(60, 0).ToArray());
        foreach (var trail in new[] { null, dense.Trail with { SplitDistance = 0 },
            dense.Trail with { RepeatDistance = 0 }, dense.Trail with { IndexCount = 1 } })
            Assert.False(new WaWEffectPlayback(zone, [element with { Trail = trail }]).HasPreview);
        Assert.False(new WaWEffectPlayback(zone[..^1], [element]).HasPreview);
    }

    [Fact]
    public void InvalidTrailDataStopsTheStructuralRead()
    {
        var zone = TrailZone();
        int trail = zone.Length - 72;
        Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
        zone[^1] = 2;
        Assert.Contains(WaWPs3Validator.VerifyStructure(zone).Issues, i => i.Message.Contains("FX trail index 1"));
        WriteWord(zone, trail + 16, 0);
        Assert.Contains(WaWPs3Validator.VerifyStructure(zone).Issues, i => i.Message.Contains("without a vertex array"));
        WriteWord(zone, 0x5C, 0);
        Assert.Contains(WaWPs3Validator.VerifyStructure(zone).Issues, i => i.Message.Contains("without an element array"));
    }

    [Fact]
    public void BurstEditsSurviveFastFileSaveAndStaleEditsAreRejected()
    {
        using var dir = new TempDir();
        var zone = SpriteZone();
        var asset = Read(zone);
        var plan = new WaWPs3SavePlan(dir.Write("original.zone", zone),
            WaWPs3Validator.VerifyStructure(zone).Catalog, new Dictionary<int, byte[]>());
        var original = asset.Effect!.Elements[0];
        var edit = original with
        {
            Delay = new(20, 0), Lifetime = new(200, 10), SpawnCount = 3, CullRadius = 8,
            Origin = new(new(-3, 1), new(5, 2), new(4, 3)), Gravity = new(-1, 0.25f),
            OffsetRadius = new(4, 2), OffsetHeight = new(-2, 7), InitialRotation = new(0.25f, 0.5f), WindInfluence = 0.75f
        };
        var baseline = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWEffectEditor.Apply(zone, asset, edit with { CullRadius = -1 }));
        Assert.Throws<InvalidDataException>(() => WaWEffectEditor.Apply(zone, asset, edit with { Gravity = new(float.NaN, 0) }));
        Assert.Throws<InvalidDataException>(() => WaWEffectEditor.Apply(zone, asset, edit with { WindInfluence = float.PositiveInfinity }));
        Assert.Throws<InvalidDataException>(() => WaWEffectEditor.Apply(zone, asset, edit with { InitialRotation = new(float.MaxValue, float.MaxValue) }));
        Assert.Equal(baseline, zone);
        WaWEffectEditor.Apply(zone, asset, edit);
        var updated = zone.ToArray();
        Assert.Throws<InvalidDataException>(() => WaWEffectEditor.Apply(zone, asset, edit));
        Assert.Equal(updated, zone);
        plan.ExpectBytes(asset.StartOffset, zone.AsSpan(asset.StartOffset));
        string output = Path.Combine(dir.Path, "result.ff");
        WaWPs3VerifiedSave.Save(zone, Path.Combine(dir.Path, "result.zone"), output, plan);
        var (saved, references) = WaWEffectEditor.ReadCompanion(output);
        Assert.Equal(updated, saved);
        var elements = Assert.Single(references.AssetRanges).Effect!.Elements;
        Assert.Equal(edit.Lifetime, elements[0].Lifetime);
        Assert.Equal(edit.Origin, elements[0].Origin);
        Assert.Equal(edit.Gravity, elements[0].Gravity);
        Assert.Equal(edit.OffsetRadius, elements[0].OffsetRadius);
        Assert.Equal(edit.OffsetHeight, elements[0].OffsetHeight);
        Assert.Equal(edit.InitialRotation, elements[0].InitialRotation);
        Assert.Equal(edit.WindInfluence, elements[0].WindInfluence);
        Assert.Equal(edit.CullRadius, elements[0].CullRadius);
        Assert.Equal(3, new WaWEffectPlayback(saved, elements).Sample(30).Count());
    }

    [Fact]
    public void LoopEditRecomputesLastSpawnAndRejectsOverflowWithoutPartialWrites()
    {
        var zone = SpriteZone(loop: true);
        var asset = Read(zone);
        var edit = asset.Effect!.Elements[0] with { LoopInterval = 35, RepeatCount = 4 };
        WaWEffectEditor.Apply(zone, asset, edit);
        Assert.Equal(105, BinaryPrimitives.ReadInt32BigEndian(zone.AsSpan(0x48)));
        var original = zone.ToArray();
        foreach (var invalid in new[] { edit with { Lifetime = new(0, 0) }, edit with { Delay = new(1, -1) },
                     edit with { LoopInterval = int.MaxValue, Delay = new(5, 0) }, edit with { Offset = 0 } })
        {
            Assert.Throws<InvalidDataException>(() => WaWEffectEditor.Apply(zone, Read(zone), invalid));
            Assert.Equal(original, zone);
        }
    }

    [Fact]
    public void Reader_CollectsEmitterGroupsTimingAndSharedNames()
    {
        var prefix = new byte[0x3C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 1);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x1C);
        WriteWord(prefix, 0x38, uint.MaxValue);
        var header = new byte[0x24];
        WriteWord(header, 0, uint.MaxValue);
        WriteWord(header, 0x10, 1);
        WriteWord(header, 0x14, 1);
        WriteWord(header, 0x18, 1);
        WriteWord(header, 0x20, uint.MaxValue);
        var elements = new byte[3 * 0x100];
        WriteWord(elements, 0, 0x01000000);
        WriteWord(elements, 4, 40);
        WriteWord(elements, 8, 3);
        WriteWord(elements, 0x28, 16);
        WriteWord(elements, 0x2C, 8);
        WriteWord(elements, 0x30, 120);
        WriteWord(elements, 0x34, 30);
        elements[0xB4] = 9;
        elements[0xB5] = 1;
        WriteWord(elements, 0xC0, uint.MaxValue);
        WriteWord(elements, 0xDC, uint.MaxValue);
        elements[0x1B4] = 11;
        elements[0x1B5] = 1;
        // Block 4 contains eight pool bytes, the padded effect name, three elements, then "alias\0".
        WriteWord(elements, 0x1C0, 0x8000031B);
        WriteWord(elements, 0x2E4, 0x80000ABC);
        byte[] zone = [.. prefix, .. header, .. "fx/parent\0"u8, .. elements, .. "alias\0fx/child\0"u8];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        Assert.Equal("fx/parent", range.Name);
        Assert.Equal(zone.Length, range.EndOffset);
        var effect = Assert.IsType<WaWEffect>(range.Effect);
        Assert.Equal((1, 1, 1), (effect.LoopingCount, effect.OneShotCount, effect.EmissionCount));
        Assert.Collection(effect.Elements,
            loop =>
            {
                Assert.Equal(WaWEffectElementGroup.Looping, loop.Group);
                Assert.Equal(40, loop.LoopInterval);
                Assert.Equal(3, loop.RepeatCount);
                Assert.Equal(0x01000000u, loop.Flags);
                Assert.Equal(new WaWEffectTimeRange(16, 8), loop.Delay);
                Assert.Equal(150, loop.Lifetime.End);
                Assert.Equal(WaWEffectReferenceKind.SoundAlias, loop.References[0].Kind);
                Assert.Equal("alias", loop.References[0].Name);
                Assert.Equal("fx/child", loop.References[1].Name);
            },
            oneShot =>
            {
                Assert.Equal(WaWEffectElementGroup.OneShot, oneShot.Group);
                Assert.Null(oneShot.LoopInterval);
                var runner = Assert.Single(oneShot.References);
                Assert.Equal(WaWEffectReferenceKind.Effect, runner.Kind);
                Assert.Equal("fx/child", runner.Name);
                Assert.Equal(oneShot.Offset + 0xC0, runner.Offset);
            },
            emission =>
            {
                Assert.Equal(WaWEffectElementGroup.Emission, emission.Group);
                var unresolved = Assert.Single(emission.References);
                Assert.Equal(0x80000ABCu, unresolved.Pointer);
                Assert.Null(unresolved.Name);
            });
        Assert.Empty(WaWStringReferences.Create(zone[..^1], false, [], collectAssetRanges: true).AssetRanges);
    }

    [Fact]
    public void Reader_ResolvesVisualSlotsAcrossScalarAndArrayReferences()
    {
        var prefix = new byte[0x3C];
        WriteWord(prefix, 0x18, 0x1000);
        WriteWord(prefix, 0x2C, 1);
        WriteWord(prefix, 0x30, uint.MaxValue);
        WriteWord(prefix, 0x34, 0x1C);
        WriteWord(prefix, 0x38, uint.MaxValue);
        var header = new byte[0x24];
        WriteWord(header, 0, uint.MaxValue);
        WriteWord(header, 0x14, 3);
        WriteWord(header, 0x20, uint.MaxValue);
        var elements = new byte[3 * 0x100];
        elements[0xB5] = 1;
        elements[0x1B5] = 2;
        elements[0x2B4] = 10;
        elements[0x2B5] = 1;
        WriteWord(elements, 0xC0, uint.MaxValue);
        WriteWord(elements, 0x1C0, uint.MaxValue);
        WriteWord(elements, 0x2C0, uint.MaxValue);
        var material = new byte[0xD0];
        WriteWord(material, 0, uint.MaxValue);
        var arrays = new byte[16];
        WriteWord(arrays, 0, 0x80000325); // Forward reference to the next visual slot.
        WriteWord(arrays, 4, 0x800000D5); // Scalar material slot in the first element.
        WriteWord(arrays, 8, 0x80000329); // Cyclic reference to this decal slot.
        WriteWord(arrays, 12, 0x80000321); // First visual slot in the previous array.
        byte[] zone = [.. prefix, .. header, .. "fx/resource\0"u8, .. elements, .. material, .. "m/shared\0"u8, .. arrays];

        var range = Assert.Single(WaWStringReferences.Create(zone, false, [], collectAssetRanges: true).AssetRanges);
        var effect = Assert.IsType<WaWEffect>(range.Effect);
        Assert.Equal(zone.Length, range.EndOffset);
        Assert.Equal("m/shared", Assert.Single(effect.Elements[0].References).Name);
        Assert.Equal(2, effect.Elements[1].References.Count);
        Assert.All(effect.Elements[1].References, visual => Assert.Equal("m/shared", visual.Name));
        Assert.Collection(effect.Elements[2].References,
            cyclic => Assert.Null(cyclic.Name),
            shared => Assert.Equal("m/shared", shared.Name));
    }

    private static void WriteWord(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
