using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text.Json;

namespace Figma.Fig;

public sealed class FigFile
{
    public required FigMetadata Metadata { get; init; }
    public required FigCanvas Canvas { get; init; }
    public required FigAssetStore Assets { get; init; }
    public required byte[] ThumbnailBytes { get; init; }
    public required FigmaDocument Document { get; init; }
}

public sealed record FigMetadata(
    string FileName,
    DateTimeOffset? ExportedAt,
    JsonElement Raw);

public sealed class FigAssetStore
{
    public FigAssetStore(IEnumerable<FigImageAsset> images)
    {
        Images = images.ToArray();
        ByHash = new ReadOnlyDictionary<string, FigImageAsset>(Images.ToDictionary(x => x.Hash));
    }

    public IReadOnlyList<FigImageAsset> Images { get; }
    public IReadOnlyDictionary<string, FigImageAsset> ByHash { get; }
}

public sealed record FigImageAsset(string Hash, byte[] Bytes, string? Format);

public sealed class FigFileReader
{
    public static async Task<FigFile> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        return await ReadAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<FigFile> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

        var metadata = await ReadMetadataAsync(GetRequiredEntry(archive, "meta.json"), cancellationToken).ConfigureAwait(false);
        var thumbnail = await ReadEntryBytesAsync(GetRequiredEntry(archive, "thumbnail.png"), cancellationToken).ConfigureAwait(false);
        var canvasBytes = await ReadEntryBytesAsync(GetRequiredEntry(archive, "canvas.fig"), cancellationToken).ConfigureAwait(false);

        var assets = archive.Entries
            .Where(entry => entry.FullName.StartsWith("images/", StringComparison.Ordinal) && entry.Length > 0)
            .Select(entry =>
            {
                var bytes = ReadEntryBytes(entry);
                return new FigImageAsset(Path.GetFileName(entry.FullName), bytes, DetectImageFormat(bytes));
            })
            .ToArray();

        var canvas = FigCanvasReader.Read(canvasBytes);
        var document = FigmaSceneGraphBuilder.Build(canvas.RawMessage);

        return new FigFile
        {
            Metadata = metadata,
            ThumbnailBytes = thumbnail,
            Assets = new FigAssetStore(assets),
            Canvas = canvas,
            Document = document,
        };
    }

    private static ZipArchiveEntry GetRequiredEntry(ZipArchive archive, string name) =>
        archive.GetEntry(name) ?? throw new FigArchiveException($"Required entry '{name}' was not found.");

    private static async Task<FigMetadata> ReadMetadataAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        await using var stream = entry.Open();
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = document.RootElement.Clone();
        var fileName = root.TryGetProperty("file_name", out var fileNameElement) ? fileNameElement.GetString() ?? string.Empty : string.Empty;
        DateTimeOffset? exportedAt = null;
        if (root.TryGetProperty("exported_at", out var exportedAtElement) && DateTimeOffset.TryParse(exportedAtElement.GetString(), out var parsed))
        {
            exportedAt = parsed;
        }

        return new FigMetadata(fileName, exportedAt, root);
    }

    private static async Task<byte[]> ReadEntryBytesAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        await using var stream = entry.Open();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static string? DetectImageFormat(byte[] bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return "png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "jpeg";
        if (bytes.Length >= 12 && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50) return "webp";
        return null;
    }
}

public class FigException(string message) : Exception(message);
public sealed class FigArchiveException(string message) : FigException(message);
public sealed class FigCanvasException(string message) : FigException(message);
public sealed class KiwiDecodeException(string message) : FigException(message);
