using System.IO.Compression;

namespace Melomg.Infrastructure.Extraction.Encoders;

/// <summary>
/// Pure managed IEEE/RFC 2083 PNG RGB encoder.
/// </summary>
internal static class PngRgbEncoder
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] EncodeRgb(byte[] rgb, int width, int height, int dpi = 150, int quality = 90)
    {
        using var output = new MemoryStream();
        output.Write(PngSignature, 0, PngSignature.Length);

        var ihdr = new byte[13];
        WriteUInt32BigEndian(ihdr, 0, (uint)width);
        WriteUInt32BigEndian(ihdr, 4, (uint)height);
        ihdr[8] = 8;
        ihdr[9] = 2;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(output, "IHDR"u8, ihdr);

        uint pixelsPerMeter = (uint)Math.Max(1, Math.Round(dpi / 0.0254));
        var phys = new byte[9];
        WriteUInt32BigEndian(phys, 0, pixelsPerMeter);
        WriteUInt32BigEndian(phys, 4, pixelsPerMeter);
        phys[8] = 1; // meter unit
        WriteChunk(output, "pHYs"u8, phys);

        int stride = width * 3;
        var rawScanlines = new byte[(stride + 1) * height];
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * (stride + 1);
            rawScanlines[dstRow] = 0;
            Buffer.BlockCopy(rgb, y * stride, rawScanlines, dstRow + 1, stride);
        }

        CompressionLevel compression = quality >= 90
            ? CompressionLevel.SmallestSize
            : quality >= 40
                ? CompressionLevel.Optimal
                : CompressionLevel.Fastest;

        byte[] compressedIdat;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(ms, compression, leaveOpen: true))
                zlib.Write(rawScanlines, 0, rawScanlines.Length);
            compressedIdat = ms.ToArray();
        }

        WriteChunk(output, "IDAT"u8, compressedIdat);
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, byte[] data)
    {
        var lenBuf = new byte[4];
        WriteUInt32BigEndian(lenBuf, 0, (uint)data.Length);
        stream.Write(lenBuf, 0, 4);
        stream.Write(type);
        if (data.Length > 0)
            stream.Write(data, 0, data.Length);

        uint crc = 0xFFFFFFFFu;
        foreach (byte b in type)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        crc ^= 0xFFFFFFFFu;

        var crcBuf = new byte[4];
        WriteUInt32BigEndian(crcBuf, 0, crc);
        stream.Write(crcBuf, 0, 4);
    }

    private static void WriteUInt32BigEndian(byte[] buf, int offset, uint val)
    {
        buf[offset] = (byte)(val >> 24);
        buf[offset + 1] = (byte)(val >> 16);
        buf[offset + 2] = (byte)(val >> 8);
        buf[offset + 3] = (byte)val;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
            table[n] = c;
        }
        return table;
    }
}
