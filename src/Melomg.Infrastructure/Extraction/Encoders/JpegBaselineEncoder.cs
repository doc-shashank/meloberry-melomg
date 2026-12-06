namespace Melomg.Infrastructure.Extraction.Encoders;

/// <summary>
/// Pure managed Baseline JFIF JPEG encoder (SOI, APP0 JFIF, DQT, SOF0, DHT, SOS, EOI).
/// </summary>
internal static class JpegBaselineEncoder
{
    private static readonly int[] ZigZag =
    [
         0,  1,  8, 16,  9,  2,  3, 10,
        17, 24, 32, 25, 18, 11,  4,  5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13,  6,  7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63
    ];

    private static readonly byte[] LumQuant =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99
    ];

    private static readonly byte[] ChromQuant =
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99
    ];

    private static readonly byte[] StdDcLumNrcodes = [0, 0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] StdDcLumValues = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] StdDcChromNrcodes = [0, 0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly byte[] StdDcChromValues = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    private static readonly byte[] StdAcLumNrcodes = [0, 0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7d];
    private static readonly byte[] StdAcLumValues =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xa1, 0x08, 0x23, 0x42, 0xb1, 0xc1, 0x15, 0x52, 0xd1, 0xf0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0a, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2a, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7,
        0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3, 0xc4, 0xc5,
        0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda, 0xe1, 0xe2,
        0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa
    ];

    private static readonly byte[] StdAcChromNrcodes = [0, 0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77];
    private static readonly byte[] StdAcChromValues =
    [
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xa1, 0xb1, 0xc1, 0x09, 0x23, 0x33, 0x52, 0xf0,
        0x15, 0x62, 0x72, 0xd1, 0x0a, 0x16, 0x24, 0x34, 0xe1, 0x25, 0xf1, 0x17, 0x18, 0x19, 0x1a, 0x26,
        0x27, 0x28, 0x29, 0x2a, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5,
        0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3,
        0xc4, 0xc5, 0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda,
        0xe2, 0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa
    ];

    private static readonly (ushort Code, int Len)[] DcLumTable = BuildHuffmanTable(StdDcLumNrcodes, StdDcLumValues);
    private static readonly (ushort Code, int Len)[] DcChromTable = BuildHuffmanTable(StdDcChromNrcodes, StdDcChromValues);
    private static readonly (ushort Code, int Len)[] AcLumTable = BuildHuffmanTable(StdAcLumNrcodes, StdAcLumValues);
    private static readonly (ushort Code, int Len)[] AcChromTable = BuildHuffmanTable(StdAcChromNrcodes, StdAcChromValues);
    private static readonly double[,] CosTable = BuildCosTable();

    public static byte[] EncodeRgb(byte[] rgb, int width, int height, int dpi, int quality = 90)
    {
        int clampedQ = Math.Clamp(quality, 1, 100);
        int scale = clampedQ < 50 ? 5000 / clampedQ : 200 - clampedQ * 2;
        byte[] lumQuant = ScaleQuantTable(LumQuant, scale);
        byte[] chromQuant = ScaleQuantTable(ChromQuant, scale);

        using var ms = new MemoryStream();

        ms.Write([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x01]);
        WriteUInt16Be(ms, (ushort)Math.Clamp(dpi, 72, 600));
        WriteUInt16Be(ms, (ushort)Math.Clamp(dpi, 72, 600));
        ms.Write([0x00, 0x00]);

        WriteDqt(ms, 0, lumQuant);
        WriteDqt(ms, 1, chromQuant);

        ms.Write([0xFF, 0xC0, 0x00, 17, 8]);
        WriteUInt16Be(ms, (ushort)height);
        WriteUInt16Be(ms, (ushort)width);
        ms.Write([3, 1, 0x11, 0, 2, 0x11, 1, 3, 0x11, 1]);

        WriteDht(ms, 0x00, StdDcLumNrcodes, StdDcLumValues);
        WriteDht(ms, 0x10, StdAcLumNrcodes, StdAcLumValues);
        WriteDht(ms, 0x01, StdDcChromNrcodes, StdDcChromValues);
        WriteDht(ms, 0x11, StdAcChromNrcodes, StdAcChromValues);

        ms.Write([0xFF, 0xDA, 0x00, 12, 3, 1, 0x00, 2, 0x11, 3, 0x11, 0x00, 0x3F, 0x00]);

        var bitWriter = new BitWriter(ms);
        int prevDcY = 0, prevDcCb = 0, prevDcCr = 0;
        var yBlock = new double[64];
        var cbBlock = new double[64];
        var crBlock = new double[64];

        for (int by = 0; by < height; by += 8)
        {
            for (int bx = 0; bx < width; bx += 8)
            {
                for (int py = 0; py < 8; py++)
                {
                    int sy = Math.Min(height - 1, by + py);
                    for (int px = 0; px < 8; px++)
                    {
                        int sx = Math.Min(width - 1, bx + px);
                        int idx = (sy * width + sx) * 3;
                        double r = rgb[idx];
                        double g = rgb[idx + 1];
                        double b = rgb[idx + 2];

                        int bi = py * 8 + px;
                        yBlock[bi] = (0.299 * r + 0.587 * g + 0.114 * b) - 128.0;
                        cbBlock[bi] = (-0.168736 * r - 0.331264 * g + 0.5 * b);
                        crBlock[bi] = (0.5 * r - 0.418688 * g - 0.081312 * b);
                    }
                }

                prevDcY = EncodeBlock(yBlock, lumQuant, prevDcY, DcLumTable, AcLumTable, bitWriter);
                prevDcCb = EncodeBlock(cbBlock, chromQuant, prevDcCb, DcChromTable, AcChromTable, bitWriter);
                prevDcCr = EncodeBlock(crBlock, chromQuant, prevDcCr, DcChromTable, AcChromTable, bitWriter);
            }
        }

        bitWriter.Flush();
        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }

    private static byte[] ScaleQuantTable(byte[] baseTable, int scale)
    {
        var scaled = new byte[64];
        for (int i = 0; i < 64; i++)
            scaled[i] = (byte)Math.Clamp((baseTable[i] * scale + 50) / 100, 1, 255);
        return scaled;
    }

    private static int EncodeBlock(
        double[] block,
        byte[] quantTable,
        int prevDc,
        (ushort Code, int Len)[] dcTable,
        (ushort Code, int Len)[] acTable,
        BitWriter writer)
    {
        Span<double> temp = stackalloc double[64];
        Span<double> dct = stackalloc double[64];
        Span<int> quant = stackalloc int[64];
        const double invSqrt2 = 0.7071067811865475;

        // Separable 1D DCT along rows
        for (int y = 0; y < 8; y++)
        {
            int rowOff = y * 8;
            for (int u = 0; u < 8; u++)
            {
                double cu = u == 0 ? invSqrt2 : 1.0;
                double sum = 0.0;
                for (int x = 0; x < 8; x++)
                    sum += block[rowOff + x] * CosTable[x, u];
                temp[rowOff + u] = 0.5 * cu * sum;
            }
        }

        // Separable 1D DCT along columns
        for (int u = 0; u < 8; u++)
        {
            for (int v = 0; v < 8; v++)
            {
                double cv = v == 0 ? invSqrt2 : 1.0;
                double sum = 0.0;
                for (int y = 0; y < 8; y++)
                    sum += temp[y * 8 + u] * CosTable[y, v];
                dct[v * 8 + u] = 0.5 * cv * sum;
            }
        }

        for (int k = 0; k < 64; k++)
        {
            int rasterIdx = ZigZag[k];
            quant[k] = (int)Math.Round(dct[rasterIdx] / quantTable[rasterIdx]);
        }

        int dc = quant[0];
        int diff = dc - prevDc;
        WriteSignedValue(writer, diff, dcTable);

        int endPos = 63;
        while (endPos > 0 && quant[endPos] == 0)
            endPos--;

        if (endPos == 0)
        {
            var eob = acTable[0x00];
            writer.WriteBits(eob.Code, eob.Len);
            return dc;
        }

        int iPos = 1;
        while (iPos <= endPos)
        {
            int zeroRun = 0;
            while (quant[iPos] == 0 && iPos <= endPos)
            {
                zeroRun++;
                iPos++;
            }

            while (zeroRun >= 16)
            {
                var zrl = acTable[0xF0];
                writer.WriteBits(zrl.Code, zrl.Len);
                zeroRun -= 16;
            }

            int val = quant[iPos];
            int cat = GetBitLength(Math.Abs(val));
            int symbol = (zeroRun << 4) | cat;
            var huff = acTable[symbol];
            writer.WriteBits(huff.Code, huff.Len);
            WriteAmplitudeBits(writer, val, cat);
            iPos++;
        }

        if (endPos != 63)
        {
            var eob = acTable[0x00];
            writer.WriteBits(eob.Code, eob.Len);
        }

        return dc;
    }

    private static void WriteSignedValue(BitWriter writer, int val, (ushort Code, int Len)[] dcTable)
    {
        int cat = GetBitLength(Math.Abs(val));
        var huff = dcTable[cat];
        writer.WriteBits(huff.Code, huff.Len);
        WriteAmplitudeBits(writer, val, cat);
    }

    private static void WriteAmplitudeBits(BitWriter writer, int val, int cat)
    {
        if (cat == 0) return;
        int encoded = val > 0 ? val : ((1 << cat) - 1 + val);
        writer.WriteBits((ushort)encoded, cat);
    }

    private static int GetBitLength(int absVal)
    {
        int len = 0;
        while (absVal > 0)
        {
            len++;
            absVal >>= 1;
        }
        return len;
    }

    private static (ushort Code, int Len)[] BuildHuffmanTable(byte[] nrcodes, byte[] values)
    {
        var table = new (ushort Code, int Len)[256];
        ushort code = 0;
        int valIdx = 0;
        for (int len = 1; len <= 16; len++)
        {
            int count = nrcodes[len];
            for (int i = 0; i < count; i++)
            {
                table[values[valIdx++]] = (code, len);
                code++;
            }
            code <<= 1;
        }
        return table;
    }

    private static double[,] BuildCosTable()
    {
        var t = new double[8, 8];
        for (int a = 0; a < 8; a++)
            for (int b = 0; b < 8; b++)
                t[a, b] = Math.Cos(((2 * a + 1) * b * Math.PI) / 16.0);
        return t;
    }

    private static void WriteDqt(Stream s, byte id, byte[] table)
    {
        s.Write([0xFF, 0xDB, 0x00, 67, id]);
        var ordered = new byte[64];
        for (int k = 0; k < 64; k++)
            ordered[k] = table[ZigZag[k]];
        s.Write(ordered, 0, 64);
    }

    private static void WriteDht(Stream s, byte info, byte[] nrcodes, byte[] values)
    {
        int len = 2 + 1 + 16 + values.Length;
        s.Write([0xFF, 0xC4]);
        WriteUInt16Be(s, (ushort)len);
        s.WriteByte(info);
        s.Write(nrcodes, 1, 16);
        s.Write(values, 0, values.Length);
    }

    private static void WriteUInt16Be(Stream s, ushort val)
    {
        s.WriteByte((byte)(val >> 8));
        s.WriteByte((byte)val);
    }

    private sealed class BitWriter(Stream stream)
    {
        private int _buffer;
        private int _bitCount;

        public void WriteBits(ushort value, int length)
        {
            for (int i = length - 1; i >= 0; i--)
            {
                _buffer = (_buffer << 1) | ((value >> i) & 1);
                _bitCount++;
                if (_bitCount == 8)
                {
                    EmitByte((byte)_buffer);
                    _buffer = 0;
                    _bitCount = 0;
                }
            }
        }

        public void Flush()
        {
            if (_bitCount > 0)
            {
                int remaining = 8 - _bitCount;
                _buffer = (_buffer << remaining) | ((1 << remaining) - 1);
                EmitByte((byte)_buffer);
                _buffer = 0;
                _bitCount = 0;
            }
        }

        private void EmitByte(byte b)
        {
            stream.WriteByte(b);
            if (b == 0xFF)
                stream.WriteByte(0x00);
        }
    }
}
