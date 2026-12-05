using System.Collections.Concurrent;

namespace GmodDemo.Parser;

/// <summary>
/// A write-only stream that copies what it is given into megabyte chunks and writes them to
/// the stream beneath on a thread of its own, in order, so the caller never waits on the disk.
/// <see cref="Flush"/> only hands over the chunk being filled; disposing waits until everything
/// is written (and reports a failure of the writing thread).
/// </summary>
internal sealed class BackgroundWriteStream : Stream
{
    private const int ChunkSize = 1 << 20;

    // At most this many chunks wait to be written; past it the caller waits for the disk.
    private const int MaxQueued = 256;

    private readonly Stream _inner;
    private readonly BlockingCollection<(byte[] Buffer, int Count)> _queue = new(MaxQueued);
    private readonly ConcurrentBag<byte[]> _free = [];
    private readonly CancellationTokenSource _failed = new();
    private readonly Task _writer;
    private byte[] _chunk = new byte[ChunkSize];
    private int _used;
    private long _position;
    private bool _disposed;

    public BackgroundWriteStream(Stream inner)
    {
        _inner = inner;
        _writer = Task.Factory.StartNew(
            () =>
            {
                try
                {
                    foreach (var (buffer, count) in _queue.GetConsumingEnumerable())
                    {
                        _inner.Write(buffer, 0, count);
                        _free.Add(buffer);
                    }
                }
                catch
                {
                    _failed.Cancel();
                    throw;
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => !_disposed;

    public override long Length => _position;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _position += buffer.Length;
        while (buffer.Length > 0)
        {
            var count = Math.Min(buffer.Length, ChunkSize - _used);
            buffer[..count].CopyTo(_chunk.AsSpan(_used));
            _used += count;
            buffer = buffer[count..];
            if (_used == ChunkSize)
            {
                HandOver();
            }
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void WriteByte(byte value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _position++;
        _chunk[_used++] = value;
        if (_used == ChunkSize)
        {
            HandOver();
        }
    }

    public override void Flush() => HandOver();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private void HandOver()
    {
        if (_used == 0)
        {
            return;
        }

        try
        {
            _queue.Add((_chunk, _used), _failed.Token);
        }
        catch (OperationCanceledException)
        {
            _writer.GetAwaiter().GetResult();
            throw;
        }

        _chunk = _free.TryTake(out var reused) ? reused : new byte[ChunkSize];
        _used = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            try
            {
                HandOver();
            }
            finally
            {
                _disposed = true;
                _queue.CompleteAdding();
                _writer.GetAwaiter().GetResult();
                _inner.Flush();
            }
        }

        base.Dispose(disposing);
    }
}
