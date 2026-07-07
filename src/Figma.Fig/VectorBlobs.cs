using System.Buffers.Binary;
using System.Globalization;

namespace Figma.Fig;

public abstract record FigmaPathCommand;
public sealed record MoveToCommand(float X, float Y) : FigmaPathCommand;
public sealed record LineToCommand(float X, float Y) : FigmaPathCommand;
public sealed record CubicBezierCommand(float X1, float Y1, float X2, float Y2, float X, float Y) : FigmaPathCommand;
public sealed record ClosePathCommand : FigmaPathCommand;
public sealed record PathSeparatorCommand : FigmaPathCommand;

public static class FigmaCommandsBlobReader
{
    public static IReadOnlyList<FigmaPathCommand> Read(ReadOnlySpan<byte> bytes)
    {
        var commands = new List<FigmaPathCommand>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            var opcode = bytes[offset++];
            commands.Add(opcode switch
            {
                0x00 => new PathSeparatorCommand(),
                0x01 => new MoveToCommand(ReadFloat(bytes, ref offset), ReadFloat(bytes, ref offset)),
                0x02 => new LineToCommand(ReadFloat(bytes, ref offset), ReadFloat(bytes, ref offset)),
                0x03 => new ClosePathCommand(),
                0x04 => new CubicBezierCommand(ReadFloat(bytes, ref offset), ReadFloat(bytes, ref offset), ReadFloat(bytes, ref offset), ReadFloat(bytes, ref offset), ReadFloat(bytes, ref offset), ReadFloat(bytes, ref offset)),
                _ => throw new FigCanvasException($"Unknown commandsBlob opcode 0x{opcode:X2}.")
            });
        }

        return commands;
    }

    private static float ReadFloat(ReadOnlySpan<byte> bytes, ref int offset)
    {
        if (offset + 4 > bytes.Length) throw new FigCanvasException("Truncated commandsBlob float.");
        var value = BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..(offset + 4)]);
        offset += 4;
        return value;
    }
}

public static class SvgPathBuilder
{
    public static string Build(IEnumerable<FigmaPathCommand> commands)
    {
        static string F(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        return string.Join(" ", commands.Select(command => command switch
        {
            MoveToCommand c => $"M {F(c.X)} {F(c.Y)}",
            LineToCommand c => $"L {F(c.X)} {F(c.Y)}",
            CubicBezierCommand c => $"C {F(c.X1)} {F(c.Y1)} {F(c.X2)} {F(c.Y2)} {F(c.X)} {F(c.Y)}",
            ClosePathCommand => "Z",
            PathSeparatorCommand => string.Empty,
            _ => string.Empty,
        }).Where(x => x.Length > 0));
    }
}
