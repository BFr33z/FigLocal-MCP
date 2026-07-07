using System.Buffers.Binary;
using System.Text;

namespace Figma.Fig;

public enum KiwiDefinitionKind : byte
{
    Enum = 0,
    Struct = 1,
    Message = 2,
}

public sealed class KiwiSchema
{
    public KiwiSchema(IReadOnlyList<KiwiDefinition> definitions)
    {
        Definitions = definitions;
    }

    public IReadOnlyList<KiwiDefinition> Definitions { get; }

    public KiwiDefinition? FindDefinition(string name) => Definitions.FirstOrDefault(x => x.Name == name);
    public KiwiDefinition GetDefinition(int index) => index >= 0 && index < Definitions.Count ? Definitions[index] : throw new KiwiDecodeException($"Unknown Kiwi definition index {index}.");
}

public sealed record KiwiDefinition(int Index, string Name, KiwiDefinitionKind Kind, IReadOnlyList<KiwiField> Fields)
{
    public KiwiField? FindField(uint tag) => Fields.FirstOrDefault(x => x.Tag == tag);
    public KiwiField? FindField(string name) => Fields.FirstOrDefault(x => x.Name == name);
}

public sealed record KiwiField(string Name, int TypeId, bool IsArray, uint Tag);

public abstract record KiwiValue;
public sealed record KiwiBool(bool Value) : KiwiValue;
public sealed record KiwiByte(byte Value) : KiwiValue;
public sealed record KiwiInt(int Value) : KiwiValue;
public sealed record KiwiUInt(uint Value) : KiwiValue;
public sealed record KiwiFloat(float Value) : KiwiValue;
public sealed record KiwiString(string Value) : KiwiValue;
public sealed record KiwiInt64(long Value) : KiwiValue;
public sealed record KiwiUInt64(ulong Value) : KiwiValue;
public sealed record KiwiEnum(string? Name, uint Value) : KiwiValue;
public sealed record KiwiArray(IReadOnlyList<KiwiValue> Items) : KiwiValue;

public sealed record KiwiObject(string TypeName, IReadOnlyDictionary<string, KiwiValue> Fields) : KiwiValue
{
    public bool TryGet(string name, out KiwiValue value) => Fields.TryGetValue(name, out value!);

    public KiwiArray? GetArray(string name) => TryGet(name, out var value) ? value as KiwiArray : null;
    public KiwiObject? GetObject(string name) => TryGet(name, out var value) ? value as KiwiObject : null;

    public string? GetString(string name) => TryGet(name, out var value) ? value switch
    {
        KiwiString s => s.Value,
        KiwiEnum e => e.Name ?? e.Value.ToString(),
        _ => null,
    } : null;
}

public static class KiwiSchemaReader
{
    public static KiwiSchema Read(byte[] bytes)
    {
        var reader = new KiwiBinaryReader(bytes);
        var count = checked((int)reader.ReadVarUInt());
        var definitions = new List<KiwiDefinition>(count);

        for (var i = 0; i < count; i++)
        {
            var name = reader.ReadNullTerminatedString();
            var kind = (KiwiDefinitionKind)reader.ReadByte();
            var fieldCount = checked((int)reader.ReadVarUInt());
            var fields = new List<KiwiField>(fieldCount);

            for (var j = 0; j < fieldCount; j++)
            {
                fields.Add(new KiwiField(
                    reader.ReadNullTerminatedString(),
                    reader.ReadVarInt(),
                    reader.ReadByte() != 0,
                    reader.ReadVarUInt()));
            }

            definitions.Add(new KiwiDefinition(i, name, kind, fields));
        }

        return new KiwiSchema(definitions);
    }
}

public static class KiwiReader
{
    private const int TypeBool = -1;
    private const int TypeByte = -2;
    private const int TypeInt = -3;
    private const int TypeUInt = -4;
    private const int TypeFloat = -5;
    private const int TypeString = -6;
    private const int TypeInt64 = -7;
    private const int TypeUInt64 = -8;

    public static KiwiValue Decode(KiwiSchema schema, int definitionIndex, byte[] bytes)
    {
        var reader = new KiwiBinaryReader(bytes);
        return DecodeDefinition(schema, schema.GetDefinition(definitionIndex), reader);
    }

    private static KiwiValue DecodeField(KiwiSchema schema, KiwiField field, KiwiBinaryReader reader)
    {
        if (!field.IsArray) return DecodeOne(schema, field.TypeId, reader);

        var count = checked((int)reader.ReadVarUInt());
        var items = new List<KiwiValue>(count);
        for (var i = 0; i < count; i++) items.Add(DecodeOne(schema, field.TypeId, reader));
        return new KiwiArray(items);
    }

    private static KiwiValue DecodeOne(KiwiSchema schema, int typeId, KiwiBinaryReader reader) => typeId switch
    {
        TypeBool => new KiwiBool(reader.ReadByte() != 0),
        TypeByte => new KiwiByte(reader.ReadByte()),
        TypeInt => new KiwiInt(reader.ReadVarInt()),
        TypeUInt => new KiwiUInt(reader.ReadVarUInt()),
        TypeFloat => new KiwiFloat(reader.ReadVarFloat()),
        TypeString => new KiwiString(reader.ReadNullTerminatedString()),
        TypeInt64 => new KiwiInt64(reader.ReadVarInt64()),
        TypeUInt64 => new KiwiUInt64(reader.ReadVarUInt64()),
        >= 0 => DecodeDefinition(schema, schema.GetDefinition(typeId), reader),
        _ => throw new KiwiDecodeException($"Unknown Kiwi primitive type {typeId}.")
    };

    private static KiwiValue DecodeDefinition(KiwiSchema schema, KiwiDefinition definition, KiwiBinaryReader reader)
    {
        return definition.Kind switch
        {
            KiwiDefinitionKind.Enum => DecodeEnum(definition, reader),
            KiwiDefinitionKind.Struct => DecodeStruct(schema, definition, reader),
            KiwiDefinitionKind.Message => DecodeMessage(schema, definition, reader),
            _ => throw new KiwiDecodeException($"Unknown Kiwi definition kind {definition.Kind}.")
        };
    }

    private static KiwiEnum DecodeEnum(KiwiDefinition definition, KiwiBinaryReader reader)
    {
        var value = reader.ReadVarUInt();
        var name = definition.Fields.FirstOrDefault(x => x.Tag == value)?.Name;
        return new KiwiEnum(name, value);
    }

    private static KiwiObject DecodeStruct(KiwiSchema schema, KiwiDefinition definition, KiwiBinaryReader reader)
    {
        var fields = new Dictionary<string, KiwiValue>(StringComparer.Ordinal);
        foreach (var field in definition.Fields)
        {
            fields[field.Name] = DecodeField(schema, field, reader);
        }

        return new KiwiObject(definition.Name, fields);
    }

    private static KiwiObject DecodeMessage(KiwiSchema schema, KiwiDefinition definition, KiwiBinaryReader reader)
    {
        var fields = new Dictionary<string, KiwiValue>(StringComparer.Ordinal);
        while (!reader.End)
        {
            var tag = reader.ReadVarUInt();
            if (tag == 0) break;

            var field = definition.FindField(tag) ?? throw new KiwiDecodeException($"Unknown field tag {tag} on message {definition.Name}.");
            fields[field.Name] = DecodeField(schema, field, reader);
        }

        return new KiwiObject(definition.Name, fields);
    }
}

internal sealed class KiwiBinaryReader
{
    private readonly byte[] _bytes;
    private int _offset;

    public KiwiBinaryReader(byte[] bytes)
    {
        _bytes = bytes;
    }

    public bool End => _offset >= _bytes.Length;

    public byte ReadByte()
    {
        if (_offset >= _bytes.Length) throw new KiwiDecodeException("Unexpected end of Kiwi data.");
        return _bytes[_offset++];
    }

    public uint ReadVarUInt()
    {
        uint result = 0;
        var shift = 0;
        while (true)
        {
            var b = ReadByte();
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0 || shift >= 28) return result;
            shift += 7;
        }
    }

    public int ReadVarInt()
    {
        var value = ReadVarUInt();
        return (value & 1) != 0 ? ~(int)(value >> 1) : (int)(value >> 1);
    }

    public ulong ReadVarUInt64()
    {
        ulong result = 0;
        var shift = 0;
        while (true)
        {
            var b = ReadByte();
            if ((b & 0x80) == 0 || shift >= 56)
            {
                result |= (ulong)b << shift;
                return result;
            }

            result |= (ulong)(b & 0x7F) << shift;
            shift += 7;
        }
    }

    public long ReadVarInt64()
    {
        var value = ReadVarUInt64();
        return (value & 1) != 0 ? ~(long)(value >> 1) : (long)(value >> 1);
    }

    public float ReadVarFloat()
    {
        var first = ReadByte();
        if (first == 0) return 0;
        if (_offset + 3 > _bytes.Length) throw new KiwiDecodeException("Unexpected end of Kiwi float.");

        uint bits = first | ((uint)_bytes[_offset] << 8) | ((uint)_bytes[_offset + 1] << 16) | ((uint)_bytes[_offset + 2] << 24);
        _offset += 3;
        bits = (bits << 23) | (bits >> 9);
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, bits);
        return BitConverter.ToSingle(buffer);
    }

    public string ReadNullTerminatedString()
    {
        var start = _offset;
        while (_offset < _bytes.Length && _bytes[_offset] != 0) _offset++;
        if (_offset >= _bytes.Length) throw new KiwiDecodeException("Unterminated Kiwi string.");
        var value = Encoding.UTF8.GetString(_bytes, start, _offset - start);
        _offset++;
        return value;
    }
}
