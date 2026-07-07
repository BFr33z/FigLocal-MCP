using System.Collections.Concurrent;
using Figma.Fig;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 128L * 1024 * 1024;
});

builder.Services.AddSingleton<FigDocumentStore>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

api.MapPost("/fig", async (IFormFile file, FigDocumentStore store, CancellationToken cancellationToken) =>
{
    if (file.Length == 0) return Results.BadRequest(new { error = "Empty file." });
    if (!file.FileName.EndsWith(".fig", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest(new { error = "Expected .fig file." });

    await using var stream = file.OpenReadStream();
    var fig = await FigFileReader.ReadAsync(stream, cancellationToken);
    var id = store.Add(fig);
    return Results.Ok(FigSummaryDto.From(id, fig));
}).DisableAntiforgery();

api.MapGet("/fig/{id}", (string id, FigDocumentStore store) =>
    store.TryGet(id, out var fig) ? Results.Ok(FigSummaryDto.From(id, fig)) : Results.NotFound());

api.MapGet("/fig/{id}/tree", (string id, FigDocumentStore store, int? maxDepth, int? maxChildren) =>
{
    if (!store.TryGet(id, out var fig)) return Results.NotFound();
    var roots = fig.Document.Roots.Select(root => NodeTreeDto.From(root, 0, maxDepth, maxChildren)).ToArray();
    return Results.Ok(roots);
});

api.MapGet("/fig/{id}/nodes/{nodeId}", (string id, string nodeId, FigDocumentStore store) =>
{
    if (!store.TryGet(id, out var fig)) return Results.NotFound();
    var node = fig.Document.GetNode(nodeId);
    return node is null ? Results.NotFound() : Results.Ok(NodeDetailDto.From(node));
});

api.MapGet("/fig/{id}/search", (string id, FigDocumentStore store, string? q, string? type, int? limit) =>
{
    if (!store.TryGet(id, out var fig)) return Results.NotFound();
    var query = fig.Document.Nodes.Values.AsEnumerable();
    if (!string.IsNullOrWhiteSpace(q)) query = query.Where(node => node.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
    if (!string.IsNullOrWhiteSpace(type)) query = query.Where(node => string.Equals(node.Type, type, StringComparison.OrdinalIgnoreCase));
    var max = Math.Clamp(limit ?? 100, 1, 1000);
    return Results.Ok(query.Take(max).Select(NodeSummaryDto.From).ToArray());
});

api.MapGet("/fig/{id}/thumbnail", (string id, FigDocumentStore store) =>
    store.TryGet(id, out var fig) ? Results.File(fig.ThumbnailBytes, "image/png") : Results.NotFound());

api.MapGet("/fig/{id}/assets/{hash}", (string id, string hash, FigDocumentStore store) =>
{
    if (!store.TryGet(id, out var fig)) return Results.NotFound();
    if (!fig.Assets.ByHash.TryGetValue(hash, out var asset)) return Results.NotFound();
    var contentType = asset.Format switch
    {
        "png" => "image/png",
        "jpeg" => "image/jpeg",
        "webp" => "image/webp",
        _ => "application/octet-stream",
    };
    return Results.File(asset.Bytes, contentType);
});

app.Run();

internal sealed class FigDocumentStore
{
    private readonly ConcurrentDictionary<string, FigFile> _documents = new(StringComparer.Ordinal);

    public string Add(FigFile fig)
    {
        var id = Guid.NewGuid().ToString("N");
        _documents[id] = fig;
        return id;
    }

    public bool TryGet(string id, out FigFile fig) => _documents.TryGetValue(id, out fig!);
}

internal sealed record FigSummaryDto(
    string Id,
    string FileName,
    DateTimeOffset? ExportedAt,
    string Magic,
    uint Version,
    int ChunkCount,
    int SchemaDefinitionCount,
    int AssetCount,
    int NodeCount,
    int RootCount)
{
    public static FigSummaryDto From(string id, FigFile fig) => new(
        id,
        fig.Metadata.FileName,
        fig.Metadata.ExportedAt,
        fig.Canvas.Magic,
        fig.Canvas.Version,
        fig.Canvas.Chunks.Count,
        fig.Canvas.Schema.Definitions.Count,
        fig.Assets.Images.Count,
        fig.Document.Nodes.Count,
        fig.Document.Roots.Count);
}

internal sealed record NodeSummaryDto(string Id, string Name, string Type, int ChildCount)
{
    public static NodeSummaryDto From(FigmaNode node) => new(node.Id.ToString(), node.Name, node.Type, node.Children.Count);
}

internal sealed record NodeTreeDto(string Id, string Name, string Type, int ChildCount, IReadOnlyList<NodeTreeDto> Children)
{
    public static NodeTreeDto From(FigmaNode node, int depth, int? maxDepth, int? maxChildren)
    {
        var includeChildren = maxDepth is null || depth < maxDepth.Value;
        var children = includeChildren
            ? (maxChildren is null ? node.Children : node.Children.Take(maxChildren.Value))
                .Select(child => From(child, depth + 1, maxDepth, maxChildren))
                .ToArray()
            : [];

        return new NodeTreeDto(node.Id.ToString(), node.Name, node.Type, node.Children.Count, children);
    }
}

internal sealed record NodeDetailDto(
    string Id,
    string Name,
    string Type,
    bool Visible,
    string? ParentId,
    string? ParentPosition,
    int ChildCount,
    IReadOnlyList<NodeSummaryDto> Children,
    object? Raw)
{
    public static NodeDetailDto From(FigmaNode node) => new(
        node.Id.ToString(),
        node.Name,
        node.Type,
        node.Visible,
        node.ParentId?.ToString(),
        node.ParentPosition,
        node.Children.Count,
        node.Children.Select(NodeSummaryDto.From).ToArray(),
        KiwiJson.ToJsonValue(node.Raw));
}
