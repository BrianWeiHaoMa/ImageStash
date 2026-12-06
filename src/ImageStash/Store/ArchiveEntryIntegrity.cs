using System.IO.Compression;

namespace ImageStash.Store;

/// <summary>
/// Table-driven IEEE 802.3 CRC-32 and byte-length verification for consumed ZIP entries (G29, G35, G36):
/// <see cref="ZipArchiveEntry.Open"/> verifies CRC-32 only on Deflate streams and returns an unchecked substream for
/// <see cref="CompressionLevel.NoCompression"/> entries (every picture <see cref="StashExport"/> writes).
/// </summary>
internal static class ArchiveEntryIntegrity
{
    public const uint Initial = 0xFFFF_FFFFu;

    private static readonly uint[] Table = BuildTable();

    public static uint Update(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    public static uint Finish(uint crc) => ~crc;

    /// <summary>
    /// Reads <paramref name="entry"/> to memory while verifying its IEEE CRC-32 and uncompressed byte length against
    /// the central directory header; throws <see cref="InvalidDataException"/> on mismatch.
    /// </summary>
    public static byte[] ReadVerifiedBytes(ZipArchiveEntry entry)
    {
        using var copy = new MemoryStream();
        if (!CopyVerified(entry, copy, new byte[8192], static () => { }))
        {
            throw new InvalidDataException("The archive entry failed CRC-32 or length verification.");
        }

        return copy.ToArray();
    }

    /// <summary>
    /// Copies <paramref name="entry"/> into <paramref name="destination"/> using <paramref name="buffer"/>, invoking
    /// <paramref name="afterChunk"/> after each chunk, and returns whether the copied bytes matched the entry's header
    /// length and IEEE CRC-32.
    /// </summary>
    public static bool CopyVerified(ZipArchiveEntry entry, Stream destination, byte[] buffer, Action afterChunk)
    {
        using var from = entry.Open();
        var crc = Initial;
        long total = 0;
        int length;
        while ((length = from.Read(buffer)) > 0)
        {
            crc = Update(crc, buffer.AsSpan(0, length));
            total += length;
            destination.Write(buffer, 0, length);
            afterChunk();
        }

        return total == entry.Length && Finish(crc) == entry.Crc32;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? (value >> 1) ^ 0xEDB8_8320u : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }
}
