namespace Figma.Fig;

public static class KiwiJson
{
    public static object? ToJsonValue(KiwiValue value) => value switch
    {
        KiwiBool v => v.Value,
        KiwiByte v => v.Value,
        KiwiInt v => v.Value,
        KiwiUInt v => v.Value,
        KiwiFloat v => v.Value,
        KiwiString v => v.Value,
        KiwiInt64 v => v.Value,
        KiwiUInt64 v => v.Value,
        KiwiEnum v => v.Name is null ? v.Value : new { name = v.Name, value = v.Value },
        KiwiArray v => v.Items.Select(ToJsonValue).ToArray(),
        KiwiObject v => v.Fields.ToDictionary(x => x.Key, x => ToJsonValue(x.Value)),
        _ => null,
    };
}
