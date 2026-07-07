using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using ZstdSharp;

namespace Figma.Fig;

public sealed class FigCanvas
{
    public required string Magic { get; init; }
    public required uint Version { get; init; }
    public required IReadOnlyList<FigCanvasChunk> Chunks { get; init; }
    public required KiwiSchema Schema { get; init; }
    public required KiwiObject RawMessage { get; init; }
}

public sealed record FigCanvasChunk(int Index, byte[] CompressedBytes, byte[] DecompressedBytes);

public static class FigCanvasReader
{
    public static FigCanvas Read(byte[] bytes)
    {
        if (bytes.Length < 12) throw new FigCanvasException("canvas.fig is too small.");

        var magic = Encoding.ASCII.GetString(bytes, 0, 8);
        if (magic is not "fig-kiwi" and not "fig-jam.")
        {
            throw new FigCanvasException($"Unsupported canvas magic '{magic}'.");
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4));
        var chunks = new List<FigCanvasChunk>();
        var offset = 12;

        while (offset < bytes.Length)
        {
            if (offset + 4 > bytes.Length) throw new FigCanvasException("Truncated chunk length.");
            var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4)));
            offset += 4;
            if (length < 0 || offset + length > bytes.Length) throw new FigCanvasException("Truncated chunk payload.");

            var compressed = bytes.AsSpan(offset, length).ToArray();
            var decompressed = Compression.Decode(compressed);
            chunks.Add(new FigCanvasChunk(chunks.Count, compressed, decompressed));
            offset += length;
        }

        if (chunks.Count < 2) throw new FigCanvasException("canvas.fig does not contain schema and data chunks.");

        var schema = KiwiSchemaReader.Read(chunks[0].DecompressedBytes);
        var messageDefinition = schema.FindDefinition("Message") ?? throw new KiwiDecodeException("Kiwi schema does not contain root Message definition.");
        var raw = KiwiReader.Decode(schema, messageDefinition.Index, chunks[1].DecompressedBytes) as KiwiObject
            ?? throw new KiwiDecodeException("Root Message did not decode to object.");

        return new FigCanvas
        {
            Magic = magic,
            Version = version,
            Chunks = chunks,
            Schema = schema,
            RawMessage = raw,
        };
    }
}

internal static class Compression
{
    public static byte[] Decode(byte[] bytes)
    {
        if (IsZstd(bytes))
        {
            using var decompressor = new Decompressor();
            return decompressor.Unwrap(bytes).ToArray();
        }

        var errors = new List<Exception>();
        foreach (var mode in new[] { "zlib", "deflate" })
        {
            try
            {
                using var input = new MemoryStream(bytes);
                using Stream decoder = mode == "zlib" ? new ZLibStream(input, CompressionMode.Decompress) : new DeflateStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                decoder.CopyTo(output);
                return output.ToArray();
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }

        try
        {
            return ZlibRawInflate.Decompress(bytes);
        }
        catch (Exception ex)
        {
            errors.Add(ex);
        }

        throw new FigCanvasException($"Could not decompress canvas chunk: {string.Join("; ", errors.Select(x => x.Message))}");
    }

    private static bool IsZstd(byte[] bytes) =>
        bytes.Length >= 4 && bytes[0] == 0x28 && bytes[1] == 0xB5 && bytes[2] == 0x2F && bytes[3] == 0xFD;
}

internal static class ZlibRawInflate
{
    private const int ZOk = 0;
    private const int ZStreamEnd = 1;
    private const int ZNoFlush = 0;

    public static byte[] Decompress(byte[] input)
    {
        var stream = new ZStream();
        var init = inflateInit2_(ref stream, -15, zlibVersion(), Marshal.SizeOf<ZStream>());
        if (init != ZOk) throw new FigCanvasException($"libz inflateInit2 failed: {init}");

        var inputHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        try
        {
            stream.next_in = inputHandle.AddrOfPinnedObject();
            stream.avail_in = (uint)input.Length;

            using var output = new MemoryStream();
            var buffer = new byte[8192];
            var bufferHandle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                while (true)
                {
                    stream.next_out = bufferHandle.AddrOfPinnedObject();
                    stream.avail_out = (uint)buffer.Length;
                    var before = stream.total_out;
                    var rc = inflate(ref stream, ZNoFlush);
                    var written = checked((int)(stream.total_out - before));
                    if (written > 0) output.Write(buffer, 0, written);
                    if (rc == ZStreamEnd) return output.ToArray();
                    if (rc != ZOk) throw new FigCanvasException($"libz inflate failed: {rc}");
                    if (written == 0 && stream.avail_in == 0) throw new FigCanvasException("libz raw inflate ended before stream end.");
                }
            }
            finally
            {
                bufferHandle.Free();
            }
        }
        finally
        {
            inputHandle.Free();
            inflateEnd(ref stream);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ZStream
    {
        public IntPtr next_in;
        public uint avail_in;
        public nuint total_in;
        public IntPtr next_out;
        public uint avail_out;
        public nuint total_out;
        public IntPtr msg;
        public IntPtr state;
        public IntPtr zalloc;
        public IntPtr zfree;
        public IntPtr opaque;
        public int data_type;
        public nuint adler;
        public nuint reserved;
    }

    [DllImport("z", CallingConvention = CallingConvention.Cdecl, EntryPoint = "zlibVersion")]
    private static extern IntPtr zlibVersionPtr();

    private static string zlibVersion() => Marshal.PtrToStringAnsi(zlibVersionPtr()) ?? "";

    [DllImport("z", CallingConvention = CallingConvention.Cdecl, EntryPoint = "inflateInit2_")]
    private static extern int inflateInit2_(ref ZStream strm, int windowBits, string version, int streamSize);

    [DllImport("z", CallingConvention = CallingConvention.Cdecl)]
    private static extern int inflate(ref ZStream strm, int flush);

    [DllImport("z", CallingConvention = CallingConvention.Cdecl)]
    private static extern int inflateEnd(ref ZStream strm);
}
