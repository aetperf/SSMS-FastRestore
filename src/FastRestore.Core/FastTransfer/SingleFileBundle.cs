using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace FastRestore.Core.FastTransfer;

/// <summary>
/// The files packed into a .NET single-file executable. A FastTransfer release is one <c>FastTransfer.exe</c>
/// with its ADBC drivers inside: FastRestore takes the backup driver out of it, into a cache folder.
/// </summary>
/// <remarks>
/// The format is the one of the .NET host (Microsoft.NET.HostModel, bundle version 6 since .NET 6): the host holds
/// the offset of the bundle header, followed by a fixed 32-byte signature; the header lists the files with their
/// offset, size and compressed size.
/// </remarks>
public static class SingleFileBundle
{
    /// <summary>SHA-256 of ".net core bundle": the marker that follows the header offset in the host.</summary>
    private static readonly byte[] Signature =
    {
        0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
        0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae,
    };

    /// <summary>The host is at the start of the file: the marker is not searched beyond.</summary>
    private const int MaxHostSize = 64 * 1024 * 1024;

    public sealed class Entry
    {
        public Entry(string relativePath, long offset, long size, long compressedSize)
        {
            RelativePath = relativePath;
            Offset = offset;
            Size = size;
            CompressedSize = compressedSize;
        }

        public string RelativePath { get; }

        public long Offset { get; }

        public long Size { get; }

        /// <summary>0 when the file is stored as is.</summary>
        public long CompressedSize { get; }
    }

    /// <summary>The bundle id (unique per build) and the files; null when the file is not a single-file bundle.</summary>
    public static (string BundleId, IReadOnlyList<Entry> Files)? ReadManifest(Stream stream)
    {
        long headerOffset = FindHeaderOffset(stream);
        if (headerOffset <= 0 || headerOffset >= stream.Length) return null;

        stream.Position = headerOffset;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        uint major = reader.ReadUInt32();
        reader.ReadUInt32(); // minor
        int count = reader.ReadInt32();
        if (major is < 1 or > 20 || count is < 0 or > 100_000) return null;

        string bundleId = reader.ReadString();
        if (major >= 2)
        {
            // deps.json and runtimeconfig.json offsets and sizes, flags.
            for (int i = 0; i < 4; i++) reader.ReadInt64();
            reader.ReadUInt64();
        }

        var files = new List<Entry>(count);
        for (int i = 0; i < count; i++)
        {
            long offset = reader.ReadInt64();
            long size = reader.ReadInt64();
            long compressed = major >= 6 ? reader.ReadInt64() : 0;
            reader.ReadByte(); // file type
            string path = reader.ReadString();
            if (offset < 0 || size < 0 || compressed < 0 || offset + Math.Max(size, compressed) > stream.Length) return null;
            files.Add(new Entry(path, offset, size, compressed));
        }

        return (bundleId, files);
    }

    /// <summary>The content of a file of the bundle.</summary>
    public static byte[] Read(Stream stream, Entry entry)
    {
        var content = new byte[entry.Size];
        stream.Position = entry.Offset;
        Stream source = entry.CompressedSize == 0 ? stream : new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
        try
        {
            int read = 0;
            while (read < content.Length)
            {
                int n = source.Read(content, read, content.Length - read);
                if (n == 0) throw new InvalidDataException($"{entry.RelativePath} is truncated in the bundle.");
                read += n;
            }
        }
        finally
        {
            if (!ReferenceEquals(source, stream)) source.Dispose();
        }

        return content;
    }

    /// <summary>
    /// Writes <paramref name="fileName"/>, packed at the root of the single-file <paramref name="executable"/>, to
    /// <c>&lt;cacheRoot&gt;\&lt;bundle id&gt;\&lt;fileName&gt;</c>, unless the same bytes are already there.
    /// </summary>
    /// <returns>The path of the file; null when the executable is not a bundle or does not hold the file.</returns>
    public static string? Extract(string executable, string fileName, string cacheRoot)
    {
        using var stream = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (ReadManifest(stream) is not { } manifest) return null;

        Entry? entry = manifest.Files.FirstOrDefault(f => string.Equals(f.RelativePath, fileName, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        byte[] content = Read(stream, entry);
        string directory = Path.Combine(cacheRoot, SafeName(manifest.BundleId));
        string path = Path.Combine(directory, fileName);

        // Already there, maybe loaded by a running engine: compare, never rewrite the same bytes.
        if (File.Exists(path) && SameContent(path, content)) return path;

        Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temporary, content);
        try
        {
            if (File.Exists(path)) File.Delete(path);
            File.Move(temporary, path);
        }
        catch (Exception) when (File.Exists(path) && SameContent(path, content))
        {
            // Written at the same time by another wizard.
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }

        return path;
    }

    private static long FindHeaderOffset(Stream stream)
    {
        stream.Position = 0;
        int length = (int)Math.Min(stream.Length, MaxHostSize);
        var buffer = new byte[1024 * 1024];
        int kept = 0; // bytes of the previous block kept in front, so that a marker across two blocks is found
        long blockStart = 0;
        while (blockStart + kept < length)
        {
            int read = stream.Read(buffer, kept, Math.Min(buffer.Length - kept, length - (int)(blockStart + kept)));
            if (read <= 0) break;
            int available = kept + read;
            for (int i = 8; i <= available - Signature.Length; i++)
            {
                if (buffer[i] != Signature[0] || !Matches(buffer, i)) continue;
                return BitConverter.ToInt64(buffer, i - 8);
            }

            kept = Math.Min(available, Signature.Length + 8);
            Buffer.BlockCopy(buffer, available - kept, buffer, 0, kept);
            blockStart += available - kept;
        }

        return -1;
    }

    private static bool Matches(byte[] buffer, int index)
    {
        for (int k = 0; k < Signature.Length; k++)
        {
            if (buffer[index + k] != Signature[k]) return false;
        }

        return true;
    }

    private static bool SameContent(string path, byte[] content)
    {
        try
        {
            if (new FileInfo(path).Length != content.Length) return false;
            using var sha = SHA256.Create();
            byte[] expected = sha.ComputeHash(content);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return sha.ComputeHash(file).SequenceEqual(expected);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string SafeName(string bundleId)
    {
        var name = new StringBuilder();
        foreach (char c in bundleId) name.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        return name.Length == 0 ? "bundle" : name.ToString();
    }
}
