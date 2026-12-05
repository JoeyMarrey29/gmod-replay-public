using System.Buffers;
using System.Collections.Concurrent;

namespace GmodDemo.Parser;

/// <summary>
/// Pieces of output rendered on the thread pool, a bounded number ahead of the one being
/// written, and written to a stream in their order.
/// </summary>
internal static class OrderedPieces
{
    public static void Write(Stream output, IReadOnlyList<Action<ArrayBufferWriter<byte>>> pieces)
    {
        var ahead = Math.Max(8, Environment.ProcessorCount * 3);
        var pending = new Task<ArrayBufferWriter<byte>>?[pieces.Count];
        var free = new ConcurrentBag<ArrayBufferWriter<byte>>();
        var started = 0;
        for (var i = 0; i < pieces.Count; i++)
        {
            for (; started < pieces.Count && started < i + ahead; started++)
            {
                var render = pieces[started];
                pending[started] = Task.Run(() =>
                {
                    var buffer = free.TryTake(out var reused) ? reused : new ArrayBufferWriter<byte>(1 << 16);
                    buffer.ResetWrittenCount();
                    render(buffer);
                    return buffer;
                });
            }

            var rendered = pending[i]!.GetAwaiter().GetResult();
            pending[i] = null;
            output.Write(rendered.WrittenSpan);
            free.Add(rendered);
        }
    }

    /// <summary>Appends one ASCII character.</summary>
    public static void Raw(ArrayBufferWriter<byte> buffer, char c)
    {
        buffer.GetSpan(1)[0] = (byte)c;
        buffer.Advance(1);
    }
}
