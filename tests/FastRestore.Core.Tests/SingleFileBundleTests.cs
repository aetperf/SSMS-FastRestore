using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FastRestore.Core.FastTransfer;
using Xunit;

namespace FastRestore.Core.Tests;

public sealed class SingleFileBundleTests : IDisposable
{
    private static readonly byte[] Marker =
    {
        0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
        0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae,
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "FastRestoreTests", Guid.NewGuid().ToString("N"));

    public SingleFileBundleTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// A file laid out as the .NET host writes a single-file bundle (version 6): the host with the header offset and
    /// the marker, the files, then the header.
    /// </summary>
    private string Bundle(string bundleId, int markerAt, params (string Path, byte[] Content, bool Compress)[] files)
    {
        using var stream = new MemoryStream();
        var host = new byte[markerAt + Marker.Length + 64];
        Buffer.BlockCopy(Marker, 0, host, markerAt, Marker.Length);
        stream.Write(host, 0, host.Length);

        var placed = files.Select(file =>
        {
            byte[] stored = file.Content;
            if (file.Compress)
            {
                using var compressed = new MemoryStream();
                using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(file.Content, 0, file.Content.Length);
                stored = compressed.ToArray();
            }

            long offset = stream.Position;
            stream.Write(stored, 0, stored.Length);
            return (file.Path, Offset: offset, Size: (long)file.Content.Length, Compressed: file.Compress ? (long)stored.Length : 0L);
        }).ToList();

        long header = stream.Position;
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(6u);
            writer.Write(0u);
            writer.Write(placed.Count);
            writer.Write(bundleId);
            for (int i = 0; i < 4; i++) writer.Write(0L);
            writer.Write(0UL);
            foreach (var file in placed)
            {
                writer.Write(file.Offset);
                writer.Write(file.Size);
                writer.Write(file.Compressed);
                writer.Write((byte)2);
                writer.Write(file.Path);
            }
        }

        byte[] bytes = stream.ToArray();
        Buffer.BlockCopy(BitConverter.GetBytes(header), 0, bytes, markerAt - 8, 8);
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Content(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    [Theory]
    [InlineData(4096, false)]
    [InlineData(4096, true)]
    [InlineData(1024 * 1024 - 20, false)] // the marker across two blocks of the search
    public void The_driver_is_taken_out(int markerAt, bool compress)
    {
        byte[] driver = Content(300_000, 1);
        string exe = Bundle("Z9InHszQwBNL", markerAt, ("other.dll", Content(1000, 2), false), ("arpemsbackup_adbc_driver.dll", driver, compress));
        string cache = Path.Combine(_root, "cache");

        string? path = SingleFileBundle.Extract(exe, "arpemsbackup_adbc_driver.dll", cache);

        Assert.Equal(Path.Combine(cache, "Z9InHszQwBNL", "arpemsbackup_adbc_driver.dll"), path);
        Assert.Equal(driver, File.ReadAllBytes(path!));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void A_file_already_taken_out_is_kept_when_it_is_the_same_and_replaced_otherwise()
    {
        byte[] driver = Content(50_000, 3);
        string exe = Bundle("id/1", 4096, ("arpemsbackup_adbc_driver.dll", driver, false));
        string cache = Path.Combine(_root, "cache");
        string path = SingleFileBundle.Extract(exe, "arpemsbackup_adbc_driver.dll", cache)!;
        Assert.Equal(Path.Combine(cache, "id_1", "arpemsbackup_adbc_driver.dll"), path);

        // Same bytes, open as a loaded driver would be: not rewritten.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(path, SingleFileBundle.Extract(exe, "arpemsbackup_adbc_driver.dll", cache));

        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        Assert.Equal(path, SingleFileBundle.Extract(exe, "arpemsbackup_adbc_driver.dll", cache));
        Assert.Equal(driver, File.ReadAllBytes(path));
    }

    [Fact]
    public void Not_a_bundle_or_not_in_it()
    {
        string plain = Path.Combine(_root, "plain.exe");
        File.WriteAllBytes(plain, Content(200_000, 4));
        Assert.Null(SingleFileBundle.Extract(plain, "arpemsbackup_adbc_driver.dll", _root));

        string exe = Bundle("id", 4096, ("other.dll", Content(100, 5), false));
        Assert.Null(SingleFileBundle.Extract(exe, "arpemsbackup_adbc_driver.dll", _root));
    }
}
