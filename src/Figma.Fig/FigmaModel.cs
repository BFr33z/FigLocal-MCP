namespace Figma.Fig;

public sealed class FigmaDocument
{
    public FigmaDocument(IReadOnlyDictionary<FigmaNodeId, FigmaNode> nodes, IReadOnlyList<FigmaNode> roots)
    {
        Nodes = nodes;
        Roots = roots;
    }

    public IReadOnlyDictionary<FigmaNodeId, FigmaNode> Nodes { get; }
    public IReadOnlyList<FigmaNode> Roots { get; }

    public FigmaNode? GetNode(FigmaNodeId id) => Nodes.TryGetValue(id, out var node) ? node : null;
    public FigmaNode? GetNode(string id) => FigmaNodeId.TryParse(id, out var nodeId) ? GetNode(nodeId) : null;
    public IEnumerable<FigmaNode> FindNodesByName(string name) => Nodes.Values.Where(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
    public IEnumerable<FigmaNode> FindNodesByType(string type) => Nodes.Values.Where(x => string.Equals(x.Type, type, StringComparison.OrdinalIgnoreCase));
}

public readonly record struct FigmaNodeId(uint SessionId, uint LocalId)
{
    public override string ToString() => $"{SessionId}:{LocalId}";

    public static bool TryParse(string value, out FigmaNodeId id)
    {
        id = default;
        var parts = value.Split(':', 2);
        if (parts.Length != 2) return false;
        if (!uint.TryParse(parts[0], out var sessionId)) return false;
        if (!uint.TryParse(parts[1], out var localId)) return false;
        id = new FigmaNodeId(sessionId, localId);
        return true;
    }
}

public sealed class FigmaNode
{
    public required FigmaNodeId Id { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public bool Visible { get; init; } = true;
    public FigmaNodeId? ParentId { get; init; }
    public string? ParentPosition { get; init; }
    public required KiwiObject Raw { get; init; }
    public List<FigmaNode> Children { get; } = [];
}

public static class FigmaSceneGraphBuilder
{
    public static FigmaDocument Build(KiwiObject rawMessage)
    {
        var nodeChanges = FindNodeChanges(rawMessage).ToArray();
        var nodes = new Dictionary<FigmaNodeId, FigmaNode>();

        foreach (var rawNode in nodeChanges)
        {
            if (!TryReadGuid(rawNode.GetObject("guid"), out var id)) continue;
            var (parentId, parentPosition) = ReadParent(rawNode.GetObject("parentIndex"));

            nodes[id] = new FigmaNode
            {
                Id = id,
                Name = ReadString(rawNode, "name") ?? string.Empty,
                Type = ReadString(rawNode, "type") ?? rawNode.TypeName,
                Visible = ReadBool(rawNode, "visible") ?? true,
                ParentId = parentId,
                ParentPosition = parentPosition,
                Raw = rawNode,
            };
        }

        foreach (var node in nodes.Values)
        {
            if (node.ParentId is { } parentId && nodes.TryGetValue(parentId, out var parent) && parent.Id != node.Id)
            {
                parent.Children.Add(node);
            }
        }

        foreach (var node in nodes.Values)
        {
            node.Children.Sort((a, b) => string.CompareOrdinal(a.ParentPosition, b.ParentPosition));
        }

        var roots = nodes.Values.Where(x => x.ParentId is null || !nodes.ContainsKey(x.ParentId.Value)).ToArray();
        return new FigmaDocument(nodes, roots);
    }

    private static IEnumerable<KiwiObject> FindNodeChanges(KiwiObject rawMessage)
    {
        if (rawMessage.GetArray("nodeChanges") is { } direct)
        {
            foreach (var item in direct.Items.OfType<KiwiObject>()) yield return item;
            yield break;
        }

        foreach (var item in Walk(rawMessage))
        {
            if (item.GetObject("guid") is not null && (item.GetString("name") is not null || item.GetString("type") is not null))
            {
                yield return item;
            }
        }
    }

    private static IEnumerable<KiwiObject> Walk(KiwiValue value)
    {
        if (value is KiwiObject obj)
        {
            yield return obj;
            foreach (var child in obj.Fields.Values.SelectMany(Walk)) yield return child;
        }
        else if (value is KiwiArray array)
        {
            foreach (var child in array.Items.SelectMany(Walk)) yield return child;
        }
    }

    private static (FigmaNodeId? ParentId, string? Position) ReadParent(KiwiObject? parentIndex)
    {
        if (parentIndex is null) return (null, null);
        var position = ReadString(parentIndex, "position");
        if (TryReadGuid(parentIndex.GetObject("guid"), out var id)) return (id, position);
        return (null, position);
    }

    private static bool TryReadGuid(KiwiObject? guid, out FigmaNodeId id)
    {
        id = default;
        if (guid is null) return false;

        var sessionId = ReadUInt(guid, "sessionID") ?? ReadUInt(guid, "sessionId") ?? ReadUInt(guid, "session_id");
        var localId = ReadUInt(guid, "localID") ?? ReadUInt(guid, "localId") ?? ReadUInt(guid, "local_id");
        if (sessionId is null || localId is null) return false;

        id = new FigmaNodeId(sessionId.Value, localId.Value);
        return true;
    }

    private static string? ReadString(KiwiObject obj, string name) => obj.TryGet(name, out var value) ? value switch
    {
        KiwiString s => s.Value,
        KiwiEnum e => e.Name ?? e.Value.ToString(),
        _ => null,
    } : null;

    private static uint? ReadUInt(KiwiObject obj, string name) => obj.TryGet(name, out var value) ? value switch
    {
        KiwiUInt u => u.Value,
        KiwiInt i when i.Value >= 0 => (uint)i.Value,
        KiwiUInt64 u64 when u64.Value <= uint.MaxValue => (uint)u64.Value,
        KiwiInt64 i64 when i64.Value >= 0 && i64.Value <= uint.MaxValue => (uint)i64.Value,
        _ => null,
    } : null;

    private static bool? ReadBool(KiwiObject obj, string name) => obj.TryGet(name, out var value) && value is KiwiBool b ? b.Value : null;
}
