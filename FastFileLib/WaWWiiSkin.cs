using System.Buffers.Binary;
using System.Numerics;

namespace FastFileLib;

// Type 4 descriptors carry a separate skin program for the deduplicated GX positions.
// Its instruction stream ends at opcode 10. The remainder of its last 64-byte block is padding.
internal readonly record struct WaWWiiSkin(int Descriptor, int Weights, int Program)
{
    private static int Word(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);

    internal bool TryRead(ReadOnlySpan<byte> zone, int positions, int bones, out WaWVertexSkin[] result)
    {
        result = [];
        if (bones <= 0 || positions <= 0 || !WaWModel.Contains(zone, Descriptor, 1, 32) ||
            Word(zone, Descriptor) != 4 || Word(zone, Descriptor + 2) != positions)
            return false;
        int bytes = zone[Descriptor + 26] * 64, words = Word(zone, Descriptor + 24);
        uint stored = BinaryPrimitives.ReadUInt32BigEndian(zone[(Descriptor + 28)..]);
        if (!WaWModel.Contains(zone, Program, bytes, 1) ||
            words != 0 && !WaWModel.Contains(zone, Weights, words, 2)) return false;

        var skin = new WaWVertexSkin[positions];
        var loads = new Queue<int>();
        // A and B hold the current joints across runs and batches.
        int a = -1, b = -1, weight = Weights, end = Program + bytes, weightEnd = Weights + words * 2;
        int written = 0, extra = 0, batch = 0, output = 0, additions = 0;
        bool flushed = false;
        for (int cursor = Program; cursor < end;)
        {
            int op = Word(zone, cursor);
            cursor += 2;
            if (op == 10)
            {
                // The last pair can contain one unused position. A draw must never index it.
                if (batch != 0 || loads.Count != 0 || written == 0 || weight != weightEnd ||
                    positions - written > 1 || stored != positions + extra) return false;
                for (int i = 0; i < written; i++)
                {
                    var w = skin[i].Weights;
                    float sum = w.X + w.Y + w.Z + w.W;
                    if (sum is < 254 or > 256) return false;
                    skin[i] = skin[i] with { Weights = w / sum };
                }
                result = skin;
                return true;
            }
            if (op == 13)
            {
                if (batch == 0 || output + additions < batch - 1 || output + additions > batch ||
                    (output > 0) != flushed) return false;
                batch = output = additions = 0;
                flushed = false;
                continue;
            }
            if (cursor == end) return false;
            int n = Word(zone, cursor);
            cursor += 2;
            switch (op)
            {
                case 11: // Queue pairs of 16-byte records.
                    if (n is 0 or > 128 || loads.Count >= 3) return false;
                    loads.Enqueue(n * 2);
                    continue;
                case 15: // Start the next queued batch. The operand's purpose is unconfirmed.
                    if (batch != 0 || n > 4 || !loads.TryDequeue(out batch)) return false;
                    continue;
                case 12:
                    if (flushed || output == 0 || batch != 2 * n) return false;
                    flushed = true;
                    continue;
            }
            if (batch == 0 || flushed) return false;
            switch (op)
            {
                case 1: a = n >> 8; b = n & 255; break;
                case 2: a = n; break;
                case 3: b = n; break;
                case 4:
                case 5:
                case 6:
                    if (additions != 0 || n > positions - written || n > batch - output ||
                        op != 5 && (uint)a >= bones || op != 4 && (uint)b >= bones) return false;
                    output += n;
                    if (op == 6)
                    {
                        if (n > (weightEnd - weight) / 2 || a == b) return false;
                        for (int i = 0; i < n; i++, weight += 2)
                        {
                            if (zone[weight] == 0 || zone[weight + 1] == 0) return false;
                            skin[written++] = new(a, b, 0, 0, new Vector4(zone[weight], zone[weight + 1], 0, 0));
                        }
                    }
                    else
                    {
                        skin.AsSpan(written, n).Fill(new(op == 4 ? a : b, 0, 0, 0, new Vector4(255, 0, 0, 0)));
                        written += n;
                    }
                    break;
                case 7:
                case 8:
                case 9:
                    // Extra influences target an earlier two-joint output by position index.
                    if (output != 0 || n > batch - additions || n > (weightEnd - weight) / 4) return false;
                    additions += n;
                    extra += n;
                    for (int i = 0; i < n; i++, weight += 4)
                    {
                        int target = Word(zone, weight + 2);
                        if (target >= written) return false;
                        var pair = skin[target];
                        int third = op == 8 ? b : a, fourth = op == 9 ? b : 0;
                        int z = op == 9 ? zone[weight] : zone[weight + 1];
                        int w = op == 9 ? zone[weight + 1] : 0;
                        if (pair.Weights.Y == 0 || pair.Weights.Z != 0 || z == 0 ||
                            (uint)third >= bones || third == pair.Bone0 || third == pair.Bone1 ||
                            (op == 9 ? w == 0 || (uint)fourth >= bones || fourth == pair.Bone0 ||
                                fourth == pair.Bone1 || fourth == third : zone[weight] != 0)) return false;
                        skin[target] = new(pair.Bone0, pair.Bone1, third, fourth,
                            new Vector4(pair.Weights.X, pair.Weights.Y, z, w));
                    }
                    break;
                default:
                    return false;
            }
        }
        return false;
    }
}
