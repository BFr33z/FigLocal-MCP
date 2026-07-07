using System.Collections.Concurrent;
using System.ComponentModel;
using Figma.Fig;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton<FigStore>();
builder.Services.AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly();
await builder.Build().RunAsync();

[McpServerToolType]
public sealed class FigTools
{
    private readonly FigStore _store;

    public FigTools(FigStore store)
    {
        _store = store;
    }

    [McpServerTool(Name = "load", ReadOnly = true), Description("Load local .fig file. Returns compact doc summary.")]
    public async Task<DocDto> Load([Description("Absolute or relative .fig path.")] string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        var fig = await FigFileReader.ReadAsync(fullPath, cancellationToken).ConfigureAwait(false);
        return _store.Add(fullPath, fig).Dto;
    }

    [McpServerTool(Name = "docs", ReadOnly = true), Description("List loaded docs.")]
    public IReadOnlyList<DocDto> Docs() => _store.List().Select(x => x.Dto).ToArray();

    [McpServerTool(Name = "tree", ReadOnly = true), Description("Return compact tree. Use depth/children to avoid huge responses.")]
    public IReadOnlyList<TreeDto> Tree(
        [Description("Doc id from load/docs.")] string doc,
        [Description("Max depth. Null means full tree.")] int? depth = 3,
        [Description("Max children per node. Null means all children.")] int? children = 80)
    {
        var loaded = _store.Get(doc);
        return loaded.Roots.Select(root => TreeDto.From(root, 0, depth, children)).ToArray();
    }

    [McpServerTool(Name = "node", ReadOnly = true), Description("Return node by id in O(1). Compact by default; raw is optional and large.")]
    public NodeDto Node(
        [Description("Doc id from load/docs.")] string doc,
        [Description("Node id, e.g. 3:5123.")] string id,
        [Description("Include raw decoded Kiwi fields.")] bool raw = false,
        [Description("Include direct children compact list.")] bool includeChildren = true)
    {
        var loaded = _store.Get(doc);
        var node = loaded.Get(id) ?? throw new KeyNotFoundException($"Node '{id}' not found in doc '{doc}'.");
        return NodeDto.From(node, raw, includeChildren);
    }

    [McpServerTool(Name = "search", ReadOnly = true), Description("Search nodes by name substring and/or exact type. Returns compact nodes.")]
    public IReadOnlyList<NodeRefDto> Search(
        [Description("Doc id from load/docs.")] string doc,
        [Description("Case-insensitive name substring.")] string? q = null,
        [Description("Exact node type, e.g. FRAME, TEXT, VECTOR.")] string? type = null,
        [Description("Max results, capped at 1000.")] int limit = 100)
    {
        var loaded = _store.Get(doc);
        var nodes = loaded.Nodes.Values.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(q)) nodes = nodes.Where(x => x.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(type)) nodes = nodes.Where(x => x.Type.Equals(type, StringComparison.OrdinalIgnoreCase));
        return nodes.Take(Math.Clamp(limit, 1, 1000)).Select(NodeRefDto.From).ToArray();
    }

    [McpServerTool(Name = "types", ReadOnly = true), Description("Return node type counts for fast structure overview.")]
    public IReadOnlyDictionary<string, int> Types([Description("Doc id from load/docs.")] string doc)
    {
        var loaded = _store.Get(doc);
        return loaded.Nodes.Values
            .GroupBy(x => x.Type, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x.Count())
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
    }

}

public sealed class FigStore
{
    private readonly ConcurrentDictionary<string, LoadedDoc> _docs = new(StringComparer.Ordinal);

    public LoadedDoc Add(string path, FigFile fig)
    {
        var id = UniqueId(Path.GetFileNameWithoutExtension(path));
        var doc = LoadedDoc.Create(id, path, fig);
        _docs[id] = doc;
        return doc;
    }

    public LoadedDoc Get(string id) => _docs.TryGetValue(id, out var doc) ? doc : throw new KeyNotFoundException($"Doc '{id}' not loaded.");
    public IReadOnlyList<LoadedDoc> List() => _docs.Values.OrderBy(x => x.Dto.id, StringComparer.Ordinal).ToArray();

    private string UniqueId(string? baseId)
    {
        var safe = string.IsNullOrWhiteSpace(baseId) ? "fig" : new string(baseId.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray()).Trim('-');
        if (safe.Length == 0) safe = "fig";
        var id = safe;
        var n = 2;
        while (_docs.ContainsKey(id)) id = $"{safe}-{n++}";
        return id;
    }
}

public sealed class LoadedDoc
{
    private LoadedDoc(DocDto dto, IReadOnlyDictionary<string, FigmaNode> nodes, IReadOnlyList<FigmaNode> roots)
    {
        Dto = dto;
        Nodes = nodes;
        Roots = roots;
    }

    public DocDto Dto { get; }
    public IReadOnlyDictionary<string, FigmaNode> Nodes { get; }
    public IReadOnlyList<FigmaNode> Roots { get; }
    public FigmaNode? Get(string id) => Nodes.TryGetValue(id, out var node) ? node : null;

    public static LoadedDoc Create(string id, string path, FigFile fig)
    {
        var nodes = fig.Document.Nodes.Values.ToDictionary(x => x.Id.ToString(), StringComparer.Ordinal);
        var dto = new DocDto(
            id,
            path,
            fig.Metadata.FileName,
            fig.Canvas.Magic,
            fig.Canvas.Version,
            fig.Canvas.Schema.Definitions.Count,
            fig.Assets.Images.Count,
            nodes.Count,
            fig.Document.Roots.Count);
        return new LoadedDoc(dto, nodes, fig.Document.Roots);
    }
}

public sealed record DocDto(string id, string path, string name, string magic, uint ver, int schema, int assets, int nodes, int roots);
public sealed record NodeRefDto(string id, string t, string n, int c)
{
    public static NodeRefDto From(FigmaNode node) => new(node.Id.ToString(), node.Type, node.Name, node.Children.Count);
}

public sealed record TreeDto(string id, string t, string n, int c, IReadOnlyList<TreeDto> ch)
{
    public static TreeDto From(FigmaNode node, int level, int? maxDepth, int? maxChildren)
    {
        var include = maxDepth is null || level < maxDepth.Value;
        var children = include
            ? (maxChildren is null ? node.Children : node.Children.Take(maxChildren.Value)).Select(x => From(x, level + 1, maxDepth, maxChildren)).ToArray()
            : [];
        return new TreeDto(node.Id.ToString(), node.Type, node.Name, node.Children.Count, children);
    }
}

public sealed record NodeDto(string id, string t, string n, bool v, string? p, int c, IReadOnlyList<NodeRefDto>? ch, object? raw)
{
    public static NodeDto From(FigmaNode node, bool includeRaw, bool includeChildren) => new(
        node.Id.ToString(),
        node.Type,
        node.Name,
        node.Visible,
        node.ParentId?.ToString(),
        node.Children.Count,
        includeChildren ? node.Children.Select(NodeRefDto.From).ToArray() : null,
        includeRaw ? KiwiJson.ToJsonValue(node.Raw) : null);
}
