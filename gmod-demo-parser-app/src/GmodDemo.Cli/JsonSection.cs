using System.Buffers;
using System.Text.Json;

namespace GmodDemo.Parser;

/// <summary>
/// A run of top-level properties of the document, written once <c>ready</c> completes. In
/// compact output it is written on another thread into a buffer of its own and copied into the
/// document at its place, behind the comma the writer would have put there: compact output has
/// no indentation, so the bytes are the same as writing it in place. Indented output writes it
/// in place, in turn.
/// </summary>
internal sealed class JsonSection
{
    private readonly Task _ready;
    private readonly Action<Utf8JsonWriter> _write;
    private readonly Task<ArrayBufferWriter<byte>>? _rendered;

    public JsonSection(bool parallel, Task ready, Action<Utf8JsonWriter> write)
    {
        _ready = ready;
        _write = write;
        if (parallel)
        {
            _rendered = Task.Run(async () =>
            {
                await ready.ConfigureAwait(false);
                return Render(write);
            });
        }
    }

    /// <summary>Compact JSON written into a buffer of its own: values or properties, comma-separated.</summary>
    public static ArrayBufferWriter<byte> Render(Action<Utf8JsonWriter> write, ArrayBufferWriter<byte>? buffer = null)
    {
        buffer ??= new ArrayBufferWriter<byte>(1 << 16);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { SkipValidation = true }))
        {
            write(writer);
        }

        return buffer;
    }

    /// <summary>Writes the section at the writer's position, after at least one property of the open object.</summary>
    /// <param name="output">The stream the writer writes to.</param>
    public void WriteTo(Utf8JsonWriter writer, Stream output)
    {
        if (_rendered is null)
        {
            _ready.GetAwaiter().GetResult();
            _write(writer);
            return;
        }

        var buffer = _rendered.GetAwaiter().GetResult();
        if (buffer.WrittenCount == 0)
        {
            return;
        }

        writer.Flush();
        output.WriteByte((byte)',');
        output.Write(buffer.WrittenSpan);
    }
}
