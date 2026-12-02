using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenUsage.Windows;

public sealed record QrCodeMatrix(int Size, bool[] Modules)
{
    public bool this[int x, int y] => Modules[y * Size + x];

    /// <summary>
    /// Renders the matrix into an in-memory black-on-white bitmap with a quiet zone.
    /// Never writes files to disk.
    /// </summary>
    public BitmapSource ToBitmapSource(int modulePixels = 4, int quietModules = 2)
    {
        var totalModules = Size + quietModules * 2;
        var pixelSize = totalModules * modulePixels;
        var stride = (pixelSize + 7) / 8;
        var pixels = new byte[stride * pixelSize];
        Array.Fill(pixels, (byte)0xFF);

        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (!this[x, y]) continue;
                var pxStart = (x + quietModules) * modulePixels;
                var pyStart = (y + quietModules) * modulePixels;
                for (var dy = 0; dy < modulePixels; dy++)
                {
                    var rowOffset = (pyStart + dy) * stride;
                    for (var dx = 0; dx < modulePixels; dx++)
                    {
                        var px = pxStart + dx;
                        pixels[rowOffset + (px >> 3)] &= (byte)~(0x80 >> (px & 7));
                    }
                }
            }
        }

        var bitmap = BitmapSource.Create(pixelSize, pixelSize, 96, 96, PixelFormats.BlackWhite, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}

/// <summary>
/// Dependency-free ISO/IEC 18004 QR Code encoder (Byte mode, Error Correction M, Versions 1..10).
/// </summary>
public static class QrCodeEncoder
{
    private readonly record struct VersionSpec(int DataCodewords, int EcPerBlock, int Group1Blocks, int Group1Data, int Group2Blocks, int Group2Data, int[] Alignment);

    private static readonly VersionSpec[] VersionsM =
    [
        default,
        new(16, 10, 1, 16, 0, 0, []),
        new(28, 16, 1, 28, 0, 0, [6, 18]),
        new(44, 26, 1, 44, 0, 0, [6, 22]),
        new(64, 18, 2, 32, 0, 0, [6, 26]),
        new(86, 24, 2, 43, 0, 0, [6, 30]),
        new(108, 16, 4, 27, 0, 0, [6, 34]),
        new(124, 18, 4, 31, 0, 0, [6, 22, 38]),
        new(154, 22, 2, 38, 2, 39, [6, 24, 42]),
        new(182, 22, 3, 36, 2, 37, [6, 26, 46]),
        new(216, 26, 4, 43, 1, 44, [6, 28, 50]),
    ];

    public static QrCodeMatrix Encode(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var data = Encoding.UTF8.GetBytes(text);
        var version = SelectVersion(data.Length);
        var spec = VersionsM[version];
        var size = 17 + version * 4;

        var codewords = BuildInterleavedCodewords(data, version, spec);
        var functionMask = new bool[size * size];
        var baseModules = new bool[size * size];

        DrawFunctionPatterns(version, size, spec.Alignment, baseModules, functionMask);
        PlaceCodewords(size, codewords, baseModules, functionMask);

        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        var bestModules = baseModules;

        for (var mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[])baseModules.Clone();
            ApplyMask(size, mask, candidate, functionMask);
            DrawFormatBits(size, mask, candidate);
            if (version >= 7) DrawVersionBits(size, version, candidate);
            var penalty = ComputePenalty(size, candidate);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
                bestModules = candidate;
            }
        }

        _ = bestMask;
        return new QrCodeMatrix(size, bestModules);
    }

    private static int SelectVersion(int byteCount)
    {
        for (var v = 1; v < VersionsM.Length; v++)
        {
            var lengthBits = v <= 9 ? 8 : 16;
            var capacityBytes = (VersionsM[v].DataCodewords * 8 - 4 - lengthBits) / 8;
            if (byteCount <= capacityBytes) return v;
        }
        throw new ArgumentOutOfRangeException(nameof(byteCount), "Pairing payload exceeds QR version 10 capacity.");
    }

    private static byte[] BuildInterleavedCodewords(byte[] payload, int version, VersionSpec spec)
    {
        var bits = new List<int>(spec.DataCodewords * 8);
        void AppendBits(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--) bits.Add((value >> i) & 1);
        }

        AppendBits(0b0100, 4); // Byte mode
        AppendBits(payload.Length, version <= 9 ? 8 : 16);
        foreach (var b in payload) AppendBits(b, 8);

        var capacityBits = spec.DataCodewords * 8;
        AppendBits(0, Math.Min(4, capacityBits - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(0);

        var dataBytes = new List<byte>(spec.DataCodewords);
        for (var i = 0; i < bits.Count; i += 8)
        {
            byte value = 0;
            for (var b = 0; b < 8; b++) value = (byte)((value << 1) | bits[i + b]);
            dataBytes.Add(value);
        }

        byte[] pad = [0xEC, 0x11];
        for (var padIndex = 0; dataBytes.Count < spec.DataCodewords; padIndex ^= 1)
            dataBytes.Add(pad[padIndex]);

        var rsDivisor = ReedSolomonDivisor(spec.EcPerBlock);
        var totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
        var dataBlocks = new byte[totalBlocks][];
        var ecBlocks = new byte[totalBlocks][];

        var offset = 0;
        for (var i = 0; i < totalBlocks; i++)
        {
            var len = i < spec.Group1Blocks ? spec.Group1Data : spec.Group2Data;
            var block = dataBytes.GetRange(offset, len).ToArray();
            offset += len;
            dataBlocks[i] = block;
            ecBlocks[i] = ReedSolomonRemainder(block, rsDivisor);
        }

        var result = new List<byte>(spec.DataCodewords + totalBlocks * spec.EcPerBlock);
        var maxDataLen = Math.Max(spec.Group1Data, spec.Group2Data);
        for (var i = 0; i < maxDataLen; i++)
            for (var b = 0; b < totalBlocks; b++)
                if (i < dataBlocks[b].Length) result.Add(dataBlocks[b][i]);

        for (var i = 0; i < spec.EcPerBlock; i++)
            for (var b = 0; b < totalBlocks; b++)
                result.Add(ecBlocks[b][i]);

        return result.ToArray();
    }

    private static void DrawFunctionPatterns(int version, int size, int[] align, bool[] modules, bool[] mask)
    {
        void SetFunc(int x, int y, bool dark)
        {
            modules[y * size + x] = dark;
            mask[y * size + x] = true;
        }

        void DrawFinder(int ox, int oy)
        {
            for (var dy = -1; dy <= 7; dy++)
            {
                for (var dx = -1; dx <= 7; dx++)
                {
                    var x = ox + dx;
                    var y = oy + dy;
                    if (x < 0 || x >= size || y < 0 || y >= size) continue;
                    var dist = Math.Max(Math.Abs(dx - 3), Math.Abs(dy - 3));
                    SetFunc(x, y, dist != 2 && dist != 4);
                }
            }
        }

        DrawFinder(0, 0);
        DrawFinder(size - 7, 0);
        DrawFinder(0, size - 7);

        for (var i = 8; i < size - 8; i++)
        {
            SetFunc(i, 6, i % 2 == 0);
            SetFunc(6, i, i % 2 == 0);
        }

        foreach (var cy in align)
        {
            foreach (var cx in align)
            {
                if ((cx == 6 && cy == 6) || (cx == 6 && cy == size - 7) || (cx == size - 7 && cy == 6)) continue;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                        SetFunc(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        }

        SetFunc(8, 4 * version + 9, true); // Dark module

        for (var i = 0; i < 9; i++)
        {
            if (i != 6) { mask[8 * size + i] = true; mask[i * size + 8] = true; }
            if (i < 8) { mask[8 * size + (size - 1 - i)] = true; }
            if (i < 7) { mask[(size - 1 - i) * size + 8] = true; }
        }

        if (version >= 7)
        {
            for (var i = 0; i < 6; i++)
                for (var j = 0; j < 3; j++)
                {
                    mask[i * size + (size - 11 + j)] = true;
                    mask[(size - 11 + j) * size + i] = true;
                }
        }
    }

    private static void PlaceCodewords(int size, byte[] codewords, bool[] modules, bool[] mask)
    {
        var bitIndex = 0;
        var totalBits = codewords.Length * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            var upward = ((size - 1 - right) / 2) % 2 == 0;
            for (var step = 0; step < size; step++)
            {
                var y = upward ? size - 1 - step : step;
                for (var dx = 0; dx < 2; dx++)
                {
                    var x = right - dx;
                    if (mask[y * size + x]) continue;
                    var dark = bitIndex < totalBits && ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                    modules[y * size + x] = dark;
                    bitIndex++;
                }
            }
        }
    }

    private static void ApplyMask(int size, int pattern, bool[] modules, bool[] functionMask)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (functionMask[y * size + x]) continue;
                var invert = pattern switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => (x * y) % 2 + (x * y) % 3 == 0,
                    6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                    7 => ((x + y) % 2 + (x * y) % 3) % 2 == 0,
                    _ => false,
                };
                if (invert) modules[y * size + x] = !modules[y * size + x];
            }
        }
    }

    private static void DrawFormatBits(int size, int mask, bool[] modules)
    {
        var data = (0b00 << 3) | mask; // EC level M = 00
        var rem = data << 10;
        for (var i = 4; i >= 0; i--)
            if (((rem >> (i + 10)) & 1) != 0) rem ^= 0x537 << i;
        var bits = ((data << 10) | rem) ^ 0x5412;

        for (var i = 0; i <= 5; i++) modules[8 * size + i] = ((bits >> (14 - i)) & 1) != 0;
        modules[8 * size + 7] = ((bits >> 8) & 1) != 0;
        modules[8 * size + 8] = ((bits >> 7) & 1) != 0;
        modules[7 * size + 8] = ((bits >> 6) & 1) != 0;
        for (var i = 9; i < 15; i++) modules[(14 - i) * size + 8] = ((bits >> (14 - i)) & 1) != 0;

        for (var i = 0; i < 8; i++) modules[8 * size + (size - 1 - i)] = ((bits >> i) & 1) != 0;
        for (var i = 8; i < 15; i++) modules[(size - 15 + i) * size + 8] = ((bits >> i) & 1) != 0;
    }

    private static void DrawVersionBits(int size, int version, bool[] modules)
    {
        var rem = version << 12;
        for (var i = 5; i >= 0; i--)
            if (((rem >> (i + 12)) & 1) != 0) rem ^= 0x1F25 << i;
        var bits = (version << 12) | rem;
        for (var i = 0; i < 18; i++)
        {
            var dark = ((bits >> i) & 1) != 0;
            var a = size - 11 + i % 3;
            var b = i / 3;
            modules[b * size + a] = dark;
            modules[a * size + b] = dark;
        }
    }

    private static int ComputePenalty(int size, bool[] modules)
    {
        var penalty = 0;
        for (var y = 0; y < size; y++)
        {
            var runColor = false;
            var runLen = 0;
            for (var x = 0; x < size; x++)
            {
                var c = modules[y * size + x];
                if (x == 0 || c != runColor) { runColor = c; runLen = 1; }
                else { runLen++; if (runLen == 5) penalty += 3; else if (runLen > 5) penalty++; }
            }
        }
        for (var x = 0; x < size; x++)
        {
            var runColor = false;
            var runLen = 0;
            for (var y = 0; y < size; y++)
            {
                var c = modules[y * size + x];
                if (y == 0 || c != runColor) { runColor = c; runLen = 1; }
                else { runLen++; if (runLen == 5) penalty += 3; else if (runLen > 5) penalty++; }
            }
        }
        for (var y = 0; y < size - 1; y++)
            for (var x = 0; x < size - 1; x++)
            {
                var c = modules[y * size + x];
                if (c == modules[y * size + x + 1] && c == modules[(y + 1) * size + x] && c == modules[(y + 1) * size + x + 1])
                    penalty += 3;
            }
        var darkCount = 0;
        foreach (var m in modules) if (m) darkCount++;
        var total = modules.Length;
        var k = Math.Abs(darkCount * 20 - total * 10) / total;
        penalty += k * 10;
        return penalty;
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = MultiplyGf(result[j], (byte)root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = MultiplyGf((byte)root, 0x02);
        }
        return result;
    }

    private static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < divisor.Length; i++)
                result[i] ^= MultiplyGf(divisor[i], factor);
        }
        return result;
    }

    private static byte MultiplyGf(byte x, byte y)
    {
        var z = 0;
        for (var bit = 7; bit >= 0; bit--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> bit) & 1) * x;
        }
        return (byte)z;
    }
}
