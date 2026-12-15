using System.Buffers.Binary;
using System.IO.Compression;
using Xunit;
using ZipPostLookup.CountryDataTools.Export;
using ZipPostLookup.CountryDataTools.Export.ZpImage;

namespace ZipPostLookup.Tests.Cdt;

/// <summary>
/// Rebuilds each shipped ZP image from the shipped CSV with the real CDT builder and compares it
/// with the shipped image. Proves (a) the builder's strict timezone/admin table lookups never fire
/// on real data, and (b) writer and shipped artifact agree byte-for-byte.
/// </summary>
public sealed class ShippedImageRebuildTests
{
    [Theory]
    [InlineData("us")]
    [InlineData("ca")]
    [InlineData("mx")]
    public void RebuildFromShippedCsv_MatchesShippedImage(string cc)
    {
        var dataDir = LocateDataDir(cc);
        var (rows, meta) = OptimisedCsvSource.Read(Path.Combine(dataDir, $"{cc}.csv"));

        var rebuilt = ZpImageBuilder.Build(cc.ToUpperInvariant(), rows, meta);

        var shippedPath = Directory.GetFiles(dataDir, $"{cc}.u*.zpi.br").Single();
        Assert.Equal(Decompress(shippedPath), rebuilt.Bytes);
    }

    private static byte[] Decompress(string path)
    {
        using var s = File.OpenRead(path);
        Span<byte> sizeBuf = stackalloc byte[4];
        s.ReadExactly(sizeBuf);
        var raw = new byte[BinaryPrimitives.ReadUInt32LittleEndian(sizeBuf)];
        using var brotli = new BrotliStream(s, CompressionMode.Decompress);
        brotli.ReadExactly(raw);
        return raw;
    }

    private static string LocateDataDir(string cc)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "ZipPostLookup", "Data", cc);
            if (File.Exists(Path.Combine(candidate, $"{cc}.csv")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate ZipPostLookup/Data/{cc} above the test directory.");
    }
}
