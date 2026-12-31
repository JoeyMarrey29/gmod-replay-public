using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace GmodDemo.Parser;

public sealed partial class EventCollector
{
    private void QueueEntityPacket(PacketCommand packet)
    {
        var work = new EntityWork(packet, _precache.InstanceBaselines, _precache.NetworkStrings, _events.Count);
        if (_entitiesOnThread)
        {
            (_entityThread ??= new EntityThread(DecodeEntityWork, ApplyEntityWork, ConvertEntityWork)).Add(work);
        }
        else
        {
            _entities.InstanceBaselines = work.InstanceBaselines;
            _entityNetworkNames = work.NetworkNames;
            _entities.ClassNamesVersion = work.NetworkNames;
            AddEntityPacket(work.Packet, _events, null);
        }
    }

    // Entity thread, first stage: reads the packet's updates.
    private EntityWorld.DecodedPacket DecodeEntityWork(EntityWork work)
    {
        _entities.InstanceBaselines = work.InstanceBaselines;
        return _entities.DecodePacket(work.Packet.Payload);
    }

    // Entity thread, second stage: applies them.
    private AppliedEntityPacket ApplyEntityWork(EntityWork work, EntityWorld.DecodedPacket decoded)
    {
        _entityNetworkNames = work.NetworkNames;
        _entities.ClassNamesVersion = work.NetworkNames;
        var applied = ApplyEntityPacket(work.Packet, decoded);
        _entities.Recycle(decoded);
        return applied;
    }

    // Entity thread, third stage: turns the changes into events.
    private void ConvertEntityWork(EntityWork work, AppliedEntityPacket applied)
    {
        var start = _entityEvents.Count;
        ConvertEntityChanges(applied, _entityEvents);
        if (_entityEvents.Count > start)
        {
            _entityRuns.Add((work.EventsBefore, start, _entityEvents.Count));
        }
    }

    private readonly record struct EntityWork(
        PacketCommand Packet,
        IReadOnlyDictionary<int, byte[]> InstanceBaselines,
        IReadOnlyDictionary<int, string> NetworkNames,
        int EventsBefore);

    /// <summary>
    /// Three threads in a line, fed in batches and kept in order: one reads each packet's entity
    /// updates, the next applies them, the last turns the changes into events. The queues after
    /// the first are bounded, so reading stays at most a few thousand packets ahead.
    /// </summary>
    private sealed class EntityThread
    {
        private const int BatchSize = 64;
        private readonly BlockingCollection<List<EntityWork>> _queue = [];
        private readonly BlockingCollection<List<(EntityWork, EntityWorld.DecodedPacket)>> _decoded = new(boundedCapacity: 32);
        private readonly BlockingCollection<List<(EntityWork, AppliedEntityPacket)>> _applied = new(boundedCapacity: 32);
        private readonly Task _decodeTask;
        private readonly Task _applyTask;
        private readonly Task _convertTask;
        private readonly CancellationTokenSource _applyFailed = new();
        private readonly CancellationTokenSource _convertFailed = new();
        private List<EntityWork> _batch = new(BatchSize);

        public EntityThread(
            Func<EntityWork, EntityWorld.DecodedPacket> decode,
            Func<EntityWork, EntityWorld.DecodedPacket, AppliedEntityPacket> apply,
            Action<EntityWork, AppliedEntityPacket> convert)
        {
            _decodeTask = Task.Factory.StartNew(
                () =>
                {
                    try
                    {
                        foreach (var batch in _queue.GetConsumingEnumerable())
                        {
                            var mark = Profiler.Now();
                            var decoded = new List<(EntityWork, EntityWorld.DecodedPacket)>(batch.Count);
                            foreach (var work in batch)
                            {
                                decoded.Add((work, decode(work)));
                            }

                            Profiler.Add("entity_decode_thread", mark);
                            _decoded.Add(decoded, _applyFailed.Token);
                        }
                    }
                    finally
                    {
                        _decoded.CompleteAdding();
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            _applyTask = Task.Factory.StartNew(
                () =>
                {
                    try
                    {
                        foreach (var batch in _decoded.GetConsumingEnumerable())
                        {
                            var mark = Profiler.Now();
                            var applied = new List<(EntityWork, AppliedEntityPacket)>(batch.Count);
                            foreach (var (work, decoded) in batch)
                            {
                                applied.Add((work, apply(work, decoded)));
                            }

                            Profiler.Add("entity_apply_thread", mark);
                            _applied.Add(applied, _convertFailed.Token);
                        }
                    }
                    catch
                    {
                        // Stops the reading thread waiting on a full queue.
                        _applyFailed.Cancel();
                        throw;
                    }
                    finally
                    {
                        _applied.CompleteAdding();
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            _convertTask = Task.Factory.StartNew(
                () =>
                {
                    try
                    {
                        foreach (var batch in _applied.GetConsumingEnumerable())
                        {
                            var mark = Profiler.Now();
                            foreach (var (work, applied) in batch)
                            {
                                convert(work, applied);
                            }

                            Profiler.Add("entity_convert_thread", mark);
                        }
                    }
                    catch
                    {
                        // Stops the applying thread waiting on a full queue.
                        _convertFailed.Cancel();
                        throw;
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        public void Add(EntityWork work)
        {
            _batch.Add(work);
            if (_batch.Count == BatchSize)
            {
                _queue.Add(_batch);
                _batch = new List<EntityWork>(BatchSize);
            }
        }

        public void Finish()
        {
            if (_batch.Count > 0)
            {
                _queue.Add(_batch);
            }

            _queue.CompleteAdding();
            // Every thread is waited for. The failure reported is the last stage's that failed
            // (the stages before it then stop at their next hand-over).
            try
            {
                _convertTask.Wait();
            }
            catch (AggregateException)
            {
            }

            try
            {
                _applyTask.Wait();
            }
            catch (AggregateException)
            {
            }

            try
            {
                _decodeTask.Wait();
            }
            catch (AggregateException)
            {
            }

            if (_convertTask.IsFaulted)
            {
                _convertTask.GetAwaiter().GetResult();
            }

            if (_applyTask.IsFaulted)
            {
                _applyTask.GetAwaiter().GetResult();
            }

            _decodeTask.GetAwaiter().GetResult();
        }
    }
}
