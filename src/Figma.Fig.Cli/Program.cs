using Figma.Fig;

if (args.Length == 0)
{
    PrintUsage();
    return 2;
}

var command = args[0];
if (args.Length < 2)
{
    PrintUsage();
    return 2;
}

var fig = await FigFileReader.ReadAsync(args[1]);

switch (command)
{
    case "inspect":
        Inspect(fig);
        return 0;

    case "tree":
        PrintTree(fig, ParseIntOption(args, "--max-depth"), ParseIntOption(args, "--max-children"));
        return 0;

    default:
        PrintUsage();
        return 2;
}

static void Inspect(FigFile fig)
{
    Console.WriteLine($"File: {fig.Metadata.FileName}");
    Console.WriteLine($"Exported: {fig.Metadata.ExportedAt}");
    Console.WriteLine($"Canvas: {fig.Canvas.Magic} v{fig.Canvas.Version}");
    Console.WriteLine($"Chunks: {fig.Canvas.Chunks.Count}");
    Console.WriteLine($"Schema definitions: {fig.Canvas.Schema.Definitions.Count}");
    Console.WriteLine($"Assets: {fig.Assets.Images.Count}");
    Console.WriteLine($"Nodes: {fig.Document.Nodes.Count}");
    Console.WriteLine($"Roots: {fig.Document.Roots.Count}");

    foreach (var root in fig.Document.Roots.Take(10))
    {
        Console.WriteLine($"- {root.Id} {root.Type} {root.Name} children={root.Children.Count}");
    }
}

static void PrintTree(FigFile fig, int? maxDepth, int? maxChildren)
{
    foreach (var root in fig.Document.Roots)
    {
        PrintNode(root, depth: 0, maxDepth, maxChildren);
    }
}

static void PrintNode(FigmaNode node, int depth, int? maxDepth, int? maxChildren)
{
    var indent = new string(' ', depth * 2);
    Console.WriteLine($"{indent}- {node.Id} {node.Type} {Escape(node.Name)} children={node.Children.Count}");

    if (maxDepth is not null && depth >= maxDepth.Value) return;

    var children = maxChildren is null ? node.Children : node.Children.Take(maxChildren.Value);
    foreach (var child in children)
    {
        PrintNode(child, depth + 1, maxDepth, maxChildren);
    }

    if (maxChildren is not null && node.Children.Count > maxChildren.Value)
    {
        var omitted = node.Children.Count - maxChildren.Value;
        Console.WriteLine($"{new string(' ', (depth + 1) * 2)}... {omitted} more");
    }
}

static int? ParseIntOption(string[] args, string name)
{
    for (var i = 2; i < args.Length; i++)
    {
        if (args[i] == name && i + 1 < args.Length && int.TryParse(args[i + 1], out var value))
        {
            return value;
        }
    }

    return null;
}

static string Escape(string value) => value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

static void PrintUsage()
{
    Console.Error.WriteLine("Usage:");
    Console.Error.WriteLine("  fig inspect <file.fig>");
    Console.Error.WriteLine("  fig tree <file.fig> [--max-depth N] [--max-children N]");
}
