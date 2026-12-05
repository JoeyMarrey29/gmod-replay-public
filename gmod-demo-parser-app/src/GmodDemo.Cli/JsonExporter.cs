using System.Text.Json;
using System.Threading.Channels;

namespace GmodDemo.Parser;

/// <summary>
/// Streams a demo's container structure to JSON. Commands are written as they are read so that
/// output size is not bounded by memory.
/// </summary>
public sealed class JsonExporter(
    bool includeCommands = false,
    bool includeRawPayloads = false,
    int maxCommands = int.MaxValue,
    bool indent = false)
{
    /// <summary>
    /// Writes the document and returns the summary accumulated during the same pass.
    /// </summary>
    /// <summary>
    /// Writes the writer's pending bytes to its stream once they pass a megabyte. Without it
    /// the writer keeps the whole document in one buffer, regrown and copied as it doubles.
    /// </summary>
    internal static void FlushIfFull(Utf8JsonWriter writer)
    {
        if (writer.BytesPending >= 1 << 20)
        {
            writer.Flush();
        }
    }

    public DemoSummary Write(
        Stream output,
        DemoReader reader,
        long? fileLength = null,
        Action<long>? progress = null,
        string? outputPath = null,
        Func<Gluapack, string?, string?>? choosePackFile = null,
        Action<EventCollector>? afterWalk = null,
        bool sidecars = true)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(reader);

        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = indent });
        var builder = new DemoSummaryBuilder();

        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", PlaybackDocument.SchemaVersion);

        WriteHeader(writer, reader.Header);

        if (includeCommands)
        {
            writer.WriteStartArray("commands");
        }

        Profiler.Phase("start");
        var written = 0;

        // Reading the stream is the first part of the progress bar; the sections written after
        // it take the rest, in roughly their measured shares, so the bar keeps moving.
        const double ReadShare = 0.6;
        void Phase(double fraction)
        {
            if (fileLength is { } total)
            {
                progress?.Invoke((long)(total * fraction));
            }
        }

        var players = new PlayerDirectory();
        // The player directory scans every packet for player records. It shares nothing with
        // the event collector and is only read once the stream ends, so it works on its own
        // thread, fed in stream order.
        var playerFeed = Channel.CreateUnbounded<List<(byte[] Payload, bool StringTablesDump)>>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var playerBatch = new List<(byte[] Payload, bool StringTablesDump)>(256);
        void FeedPlayers(byte[] payload, bool stringTablesDump)
        {
            playerBatch.Add((payload, stringTablesDump));
            if (playerBatch.Count == 256)
            {
                playerFeed.Writer.TryWrite(playerBatch);
                playerBatch = new List<(byte[] Payload, bool StringTablesDump)>(256);
            }
        }
        var playerScan = Task.Run(async () =>
        {
            await foreach (var batch in playerFeed.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                var scanMark = Profiler.Now();
                foreach (var (payload, dump) in batch)
                {
                    if (dump)
                    {
                        players.AddStringTablesDump(payload);
                    }
                    else
                    {
                        players.AddPacket(payload);
                    }
                }
                Profiler.Add("players_thread", scanMark);
            }
        });
        var events = new EventCollector();
        events.DecodeEntitiesOnThread();
        var npcGui = new NpcGuiReplay();
        events.SetRecorderName(reader.Header.ClientName);
        using var commands = reader.ReadCommands().GetEnumerator();
        while (true)
        {
            var mark = Profiler.Now();
            if (!commands.MoveNext())
            {
                break;
            }

            Profiler.Add("read", mark);
            var command = commands.Current;
            mark = Profiler.Now();
            progress?.Invoke((long)(reader.Position * ReadShare));
            builder.Add(command, reader.Position);
            Profiler.Add("summary", mark);

            mark = Profiler.Now();
            switch (command)
            {
                case PacketCommand packet:
                    FeedPlayers(packet.Payload, false);
                    Profiler.Add("player_feed", mark);
                    mark = Profiler.Now();
                    events.AddPacket(packet);
                    Profiler.Add("events", mark);
                    break;
                case ConsoleCommand console:
                    events.AddConsole(console);
                    Profiler.Add("console", mark);
                    break;
                case UserCommand input:
                    npcGui.Add(input);
                    Profiler.Add("npcgui", mark);
                    break;
                case DataTablesCommand dataTables:
                    events.AddDataTables(dataTables);
                    Profiler.Add("datatables", mark);
                    break;
                case StringTablesCommand stringTables:
                    FeedPlayers(stringTables.Payload, true);
                    events.Precache.AddPayload(stringTables.Payload, stringTables.Tick);
                    Profiler.Add("stringtables", mark);
                    break;
            }

            if (includeCommands && written < maxCommands)
            {
                WriteCommand(writer, command);
                written++;
            }
        }

        if (includeCommands)
        {
            writer.WriteEndArray();
        }

        Profiler.Phase("stream");
        var post = Profiler.Now();
        // Every voice packet is in; the speech decodes while the entity threads finish.
        if (outputPath is { Length: > 0 })
        {
            events.Voice.PrepareDecoding();
        }

        events.FinishStream();
        Profiler.Add("entity_wait", post);
        Profiler.Phase("entity_wait");
        post = Profiler.Now();
        if (playerBatch.Count > 0)
        {
            playerFeed.Writer.TryWrite(playerBatch);
        }
        playerFeed.Writer.Complete();
        playerScan.GetAwaiter().GetResult();
        Profiler.Add("player_scan_wait", post);
        Profiler.Phase("player_scan_wait");
        post = Profiler.Now();
        var snapshot = players.Snapshot();
        snapshot = events.BindPlayers(snapshot);
        Profiler.Add("bind_players", post);
        Profiler.Phase("bind_players"); FlushIfFull(writer);
        Phase(0.64);
        var tickRate = reader.Header.TickRate ?? 66.6666666667;

        // The voice is decoded on other threads while the playback document is built; only
        // writing the document needs its clips.
        var voice = Task.FromResult<IReadOnlyList<VoiceClip>>([]);
        if (outputPath is { Length: > 0 })
        {
            voice = Task.Run(() => events.Voice.WriteSidecars(outputPath, snapshot, tickRate, events.PlayerAtSlot));
            Phase(0.72);
            var dir = Path.GetDirectoryName(outputPath);
            var stem = Path.GetFileNameWithoutExtension(outputPath);
            if (dir is { Length: > 0 } && stem is { Length: > 0 })
            {
                post = Profiler.Now();
                if (sidecars)
                {
                    events.NetLog.WriteJsonl(Path.Combine(dir, stem + ".net.jsonl"));
                }
                Profiler.Add("netlog", post);
                Profiler.Phase("netlog");
                post = Profiler.Now();
                events.Gluapack.CollectFromDemo(events.Precache);
                if (events.Gluapack.Detected && !events.Gluapack.HasPack)
                {
                    var chosen = choosePackFile?.Invoke(events.Gluapack, Path.GetDirectoryName(reader.SourcePath));
                    if (chosen is { Length: > 0 })
                    {
                        if (!events.Gluapack.TryLoadFile(chosen))
                        {
                            events.Gluapack.MarkSkipped();
                        }
                        else
                        {
                            events.Gluapack.BindAfterLoad(events.Precache);
                        }
                    }
                    else
                    {
                        events.Gluapack.MarkSkipped();
                    }
                }

                if (sidecars)
                {
                    LuaExporter.Write(Path.Combine(dir, stem + ".lua"), events.Precache, events.Gluapack);
                }
                Profiler.Add("lua", post);
                Profiler.Phase("lua"); FlushIfFull(writer);
                Phase(0.74);
            }
        }
        post = Profiler.Now();

        // The clothing wire format changed between server versions, independently of the
        // recording client's architecture. Resolve it before writing any clothing records.
        // Reading the pack next to the demo (or in the Steam folders) is file and LZMA work, done
        // on another thread while the playback document is built and written; neither side
        // touches the other's state.
        var pack = events.Gluapack;
        var demoDirectory = Path.GetDirectoryName(reader.SourcePath);
        var clothingLua = Task.Run(() =>
        {
            if (pack.Detected && !pack.HasPack && pack.SuggestPackPath(demoDirectory) is { } localPack
                && !pack.TryLoadFile(localPack))
            {
                Console.Error.WriteLine("CLOTHING_GLUAPACK_LOAD_FAILED: " + localPack);
            }

            return (Clothes: ClothingLua("sh_clothes.lua"), ClothingEnt: ClothingLua("sh_clothing_ent.lua"));
        });
        string? ClothingLua(string fileName)
        {
            var clothingPath = "gamemodes/darkrp/gamemode/modules/clothing/" + fileName;
            var text = pack.FileForPath(clothingPath);
            if (text is not null) return text;
            var record = events.Precache.LuaFileRecords.FirstOrDefault(r =>
                r.Path.Replace('\\', '/').EndsWith(clothingPath, StringComparison.OrdinalIgnoreCase));
            return record is null ? null : LuaExporter.FromUserData(record.UserData);
        }

        // The clothing layout is resolved as soon as its Lua is read. It changes only the
        // Perpheads decoder, which nothing reads before the sections below.
        var clothingResolved = clothingLua.ContinueWith(task =>
        {
            var (clothesLua, clothingEntLua) = task.GetAwaiter().GetResult();
            events.Perpheads.ResolveClothingLayout(clothesLua, clothingEntLua);
        }, TaskScheduler.Default);

        // The sections after the playback document only read what the stream collected. In
        // compact output each is written on another thread while the playback document is
        // built and written here, and copied in at its place.
        var parallelSections = !indent;
        var middle = new JsonSection(parallelSections, clothingResolved, section =>
        {
            WriteModels(section, events.Precache);
            section.WriteStartArray("lightStyles");
            foreach (var style in events.Precache.LightStyles)
            {
                section.WriteStartObject();
                section.WriteNumber("time", Math.Max(0, style.Tick) / tickRate);
                section.WriteNumber("style", style.Style);
                section.WriteString("pattern", style.Pattern);
                section.WriteEndObject();
            }

            section.WriteEndArray();
            events.TempEntities.Write(section, events.Precache, tickRate, events.Perpheads.BloodImpacts,
                events.Perpheads.SurfaceImpacts);
            events.TempEntities.WritePlayerAnimations(section, tickRate);
            events.Entities.Fires.Write(section, events.Precache.NetworkName, tickRate);
            events.NetLog.WriteClothing(section);
            events.Perpheads.WriteNwVars(section, tickRate);
            events.Perpheads.WriteClothingData(section, tickRate);
            events.Perpheads.WriteUiEvents(section, tickRate);
        });
        var npcMenus = new JsonSection(parallelSections, clothingResolved, section =>
        {
            var npcLua = events.NetLog.Rows.Any(r => r.Name == "perpheads_npc_used")
                ? GmodDemo.Cli.PerpData.BuildTree(events, reader.SourcePath, null).Files
                : Array.Empty<(string Path, string Text)>();
            npcGui.Write(section, npcLua, events.NetLog.Rows, tickRate, tick => {
                int entity=events.Entities.LocalPlayerEntity ?? events.Entities.RecorderEntity ?? -1;
                var team=events.Entities.TeamHistory.LastOrDefault(t=>t.Entity==entity && t.Tick<=tick);
                return new NpcGuiReplay.PlayerContext(team?.Team ?? 1,events.Perpheads.NpcPlayerStateAt(entity,tick));
            });
        });
        // The logs after the NPC menus, each written on a thread of its own: ragdoll bones and
        // pose parameters alone are millions of numbers to format.
        var teamsAndWeapons = new JsonSection(parallelSections, clothingResolved, section =>
        {
            section.WriteStartArray("teams");
            foreach (var entry in events.Entities.TeamHistory)
            {
                section.WriteStartObject();
                section.WriteNumber("t", entry.Tick);
                section.WriteNumber("time", tickRate > 0 ? entry.Tick / tickRate : 0);
                section.WriteNumber("e", entry.Entity);
                section.WriteNumber("team", entry.Team);
                section.WriteEndObject();
            }

            section.WriteEndArray();
            section.WriteStartArray("weaponState");
            foreach (var entry in events.Entities.WeaponLog)
            {
                section.WriteStartObject();
                section.WriteNumber("t", entry.Tick);
                section.WriteString("kind", entry.Kind);
                section.WriteNumber("e", entry.Entity);
                section.WriteNumber("serial", entry.Serial);
                // An active weapon is named by its exact handle (index and serial), never by
                // whatever entity later reused that index.
                var value = entry.Kind == "active"
                    ? (events.Entities.HandleNames.TryGetValue((entry.Other, entry.Serial), out var named) ? named : null)
                    : entry.Value;
                if (value is not null)
                {
                    section.WriteString("value", value);
                }

                if (entry.Kind == "active")
                {
                    section.WriteNumber("weapon", entry.Other);
                }
                else if (entry.Kind is "owner" or "gone"
                    && events.Entities.HandleNames.TryGetValue((entry.Entity, entry.Serial), out var ownedClass))
                {
                    section.WriteString("cls", ownedClass);
                }

                section.WriteEndObject();
            }

            section.WriteEndArray();
        });
        var ragdolls = new JsonSection(parallelSections, clothingResolved, section =>
        {
            section.WriteStartArray("ragdolls");
            foreach (var entry in events.Entities.RagdollLog)
            {
                section.WriteStartObject();
                section.WriteNumber("t", entry.Tick);
                section.WriteNumber("e", entry.Entity);
                section.WriteNumber("serial", entry.Serial);
                section.WriteNumber("model", entry.Model);
                section.WriteStartArray("pos");
                foreach (var p in entry.Pos)
                {
                    section.WriteNumberValue(p.X);
                    section.WriteNumberValue(p.Y);
                    section.WriteNumberValue(p.Z);
                }

                section.WriteEndArray();
                section.WriteStartArray("ang");
                foreach (var a in entry.Ang)
                {
                    section.WriteNumberValue(a.X);
                    section.WriteNumberValue(a.Y);
                    section.WriteNumberValue(a.Z);
                }

                section.WriteEndArray();
                section.WriteEndObject();
            }

            section.WriteEndArray();
        });
        var viewModels = new JsonSection(parallelSections, clothingResolved, section =>
        {
            section.WriteStartArray("viewModels");
            foreach (var entry in events.Entities.ViewModelLog)
            {
                section.WriteStartObject();
                section.WriteNumber("t", entry.Tick);
                section.WriteNumber("e", entry.Entity);
                section.WriteNumber("vm", entry.VmIndex);
                section.WriteNumber("owner", entry.Owner);
                section.WriteNumber("model", entry.Model);
                section.WriteNumber("seq", entry.Sequence);
                section.WriteNumber("rate", entry.Rate);
                section.WriteNumber("newSeq", entry.NewSequenceParity);
                section.WriteNumber("animParity", entry.AnimationParity);
                section.WriteNumber("weapon", entry.Weapon);
                section.WriteNumber("effects", entry.Effects);
                section.WriteEndObject();
            }

            section.WriteEndArray();
        });
        var poses = new JsonSection(parallelSections, clothingResolved, section =>
        {
            section.WriteStartArray("poses");
            foreach (var entry in events.Entities.PoseLog)
            {
                section.WriteStartObject();
                section.WriteNumber("t", entry.Tick);
                section.WriteNumber("e", entry.Entity);
                section.WriteStartArray("i");
                foreach (var index in entry.Index)
                {
                    section.WriteNumberValue(index);
                }

                section.WriteEndArray();
                section.WriteStartArray("v");
                foreach (var value in entry.Value)
                {
                    section.WriteNumberValue(Math.Round(value, 4));
                }

                section.WriteEndArray();
                section.WriteEndObject();
            }

            section.WriteEndArray();
        });
        var sounds = new JsonSection(parallelSections, clothingResolved, section =>
        {
            section.WriteStartArray("sounds");
            var sounds = events.Sounds
                .Select(sound => (sound.Tick, Source: (SoundRow?)sound, Lua: (PerpheadsSoundPlay?)null))
                .Concat(events.Perpheads.SoundPlays.Select(sound =>
                    (sound.Tick, Source: (SoundRow?)null, Lua: (PerpheadsSoundPlay?)sound)))
                .OrderBy(sound => sound.Tick);
            foreach (var soundEvent in sounds)
            {
                if (soundEvent.Source is { } sound)
                {
                    section.WriteStartObject();
                    section.WriteNumber("t", sound.Tick);
                    section.WriteNumber("e", sound.Entity);
                    section.WriteNumber("n", sound.SoundNum);
                    if (events.Precache.Sounds.TryGetValue(sound.SoundNum, out var soundName))
                    {
                        section.WriteString("name", soundName);
                    }

                    section.WriteNumber("f", sound.Flags);
                    section.WriteNumber("c", sound.Channel);
                    if (!sound.IsStop)
                    {
                        section.WriteNumber("v", Math.Round(sound.Volume, 3));
                        section.WriteNumber("lvl", sound.Level);
                        section.WriteNumber("p", sound.Pitch);
                        section.WriteStartArray("pos");
                        section.WriteNumberValue(sound.X);
                        section.WriteNumberValue(sound.Y);
                        section.WriteNumberValue(sound.Z);
                        section.WriteEndArray();
                        if (Math.Abs(sound.Delay) > 0.001f)
                        {
                            section.WriteNumber("delay", Math.Round(sound.Delay, 3));
                        }
                    }

                    section.WriteEndObject();
                }
                else if (soundEvent.Lua is { } luaSound)
                {
                    section.WriteStartObject();
                    section.WriteNumber("t", luaSound.Tick);
                    section.WriteString("name", luaSound.Name);
                    section.WriteNumber("v", Math.Round(luaSound.Volume, 3));
                    section.WriteNumber("lvl", luaSound.Level);
                    section.WriteNumber("p", luaSound.Pitch);
                    section.WriteStartArray("pos");
                    section.WriteNumberValue(luaSound.X);
                    section.WriteNumberValue(luaSound.Y);
                    section.WriteNumberValue(luaSound.Z);
                    section.WriteEndArray();
                    section.WriteEndObject();
                }

            }

            section.WriteEndArray();
        });

        var playback = PlaybackDocument.Build(
            snapshot,
            events.Events,
            events.Precache,
            tickRate);
        Profiler.Add("playback_build", post);
        Profiler.Phase("playback_build"); FlushIfFull(writer);
        Phase(0.80);
        var clips = voice.GetAwaiter().GetResult();
        playback.AttachVoice(clips);
        Profiler.Phase("voice_wait");
        post = Profiler.Now();
        playback.Write(writer, output);
        Profiler.Add("playback_write", post);
        Profiler.Phase("playback_write"); FlushIfFull(writer);
        Phase(0.88);
        middle.WriteTo(writer, output);
        Profiler.Phase("middle_sections"); FlushIfFull(writer);
        Phase(0.92);
        npcMenus.WriteTo(writer, output);
        Profiler.Phase("npcgui_write"); FlushIfFull(writer);
        Phase(0.96);
        post = Profiler.Now();
        foreach (var log in (JsonSection[])[teamsAndWeapons, ragdolls, viewModels, poses, sounds])
        {
            log.WriteTo(writer, output);
        }

        Profiler.Phase("log_sections");
        WriteAudio(writer, clips, events.Voice.ResolvedInit);
        Profiler.Phase("audio");

        if (fileLength is { } knownLength)
        {
            progress?.Invoke(knownLength);
        }

        var summary = builder.Build(reader, fileLength);
        WriteSummary(writer, summary, events.EntityStats);
        Profiler.Phase("summary");

        writer.WriteEndObject();
        writer.Flush();
        Profiler.Add("tail_sections", post);
        Profiler.Phase("tail_sections");
        post = Profiler.Now();
        afterWalk?.Invoke(events);
        Profiler.Add("perp_data", post);
        Profiler.Phase("perp_data");
        Profiler.Report();

        return summary;
    }

    private static void WriteHeader(Utf8JsonWriter writer, DemoHeader header)
    {
        writer.WriteStartObject("header");
        writer.WriteString("magic", header.Magic);
        writer.WriteString("variant", header.Variant.ToString());
        writer.WriteNumber("demoProtocol", header.DemoProtocol);
        writer.WriteNumber("networkProtocol", header.NetworkProtocol);
        writer.WriteString("serverName", header.ServerName);
        writer.WriteString("clientName", header.ClientName);
        writer.WriteString("mapName", header.MapName);
        writer.WriteString("gameDirectory", header.GameDirectory);
        writer.WriteNumber("playbackTime", header.PlaybackTime);
        writer.WriteNumber("playbackTicks", header.PlaybackTicks);
        writer.WriteNumber("playbackFrames", header.PlaybackFrames);
        writer.WriteNumber("signonLength", header.SignonLength);

        if (header.TickRate is { } rate)
        {
            writer.WriteNumber("tickRate", rate);
        }
        else
        {
            writer.WriteNull("tickRate");
        }

        writer.WriteEndObject();
    }

    private static void WriteModels(Utf8JsonWriter writer, PrecacheTables precache)
    {
        if (precache.ModelUpdateFailures > 0)
        {
            Console.Error.WriteLine($"MODEL_PRECACHE_UPDATE_FAILED: {precache.ModelUpdateFailures} model-table updates could not be decoded; some late props may be unavailable.");
        }

        writer.WriteStartObject("models");
        foreach (var (index, path) in precache.Models.OrderBy(kv => kv.Key))
        {
            writer.WriteString(index.ToString(), path);
        }

        writer.WriteEndObject();
    }

    private void WriteCommand(Utf8JsonWriter writer, DemoCommand command)
    {
        writer.WriteStartObject();
        writer.WriteString("type", command.Type.ToString());
        writer.WriteNumber("tick", command.Tick);
        writer.WriteNumber("offset", command.Offset);

        switch (command)
        {
            case PacketCommand packet:
                writer.WriteNumber("sequenceIn", packet.SequenceIn);
                writer.WriteNumber("sequenceOut", packet.SequenceOut);
                WriteCommandInfo(writer, packet.Info);
                WritePayload(writer, packet.Payload);
                break;

            case ConsoleCommand console:
                writer.WriteString("command", console.Command);
                break;

            case UserCommand user:
                writer.WriteNumber("commandNumber", user.CommandNumber);
                WritePayload(writer, user.Payload);
                break;

            case DataTablesCommand dataTables:
                WritePayload(writer, dataTables.Payload);
                break;

            case StringTablesCommand stringTables:
                WritePayload(writer, stringTables.Payload);
                if (stringTables.Payload.Length == DemoSummary.StringTablesTruncationSize)
                {
                    writer.WriteBoolean("likelyTruncated", true);
                }

                break;
        }

        writer.WriteEndObject();
    }

    private static void WriteCommandInfo(Utf8JsonWriter writer, DemoCommandInfo info)
    {
        writer.WriteStartObject("cameraInfo");
        writer.WriteNumber("flags", (int)info.Flags);
        writer.WriteString("flagNames", info.Flags.ToString());
        WriteVec3(writer, "viewOrigin", info.EffectiveViewOrigin);
        WriteVec3(writer, "viewAngles", info.EffectiveViewAngles);
        WriteVec3(writer, "localViewAngles", info.EffectiveLocalViewAngles);
        writer.WriteEndObject();
    }

    private static void WriteVec3(Utf8JsonWriter writer, string name, Vec3 value)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("x", value.X);
        writer.WriteNumber("y", value.Y);
        writer.WriteNumber("z", value.Z);
        writer.WriteEndObject();
    }

    /// <summary>
    /// Undecoded payloads are reported by length always, and byte-for-byte only on request.
    /// Emitting the length unconditionally keeps the output honest about what has not been
    /// decoded yet without inflating every export.
    /// </summary>
    private void WritePayload(Utf8JsonWriter writer, byte[] payload)
    {
        writer.WriteNumber("payloadBytes", payload.Length);
        writer.WriteBoolean("decoded", false);

        if (includeRawPayloads)
        {
            writer.WriteBase64String("payloadBase64", payload);
        }
    }

    private static void WriteAudio(Utf8JsonWriter writer, IReadOnlyList<VoiceClip> clips, VoiceInitInfo? init)
    {
        writer.WriteStartObject("audio");
        var wav = clips.Count > 0 && clips.All(c => c.File.EndsWith(".wav", StringComparison.OrdinalIgnoreCase));
        if (init is { } voiceInit)
        {
            writer.WriteString("codec", voiceInit.Codec);
            writer.WriteNumber("quality", voiceInit.Quality);
        }

        writer.WriteNumber("sampleRate", wav ? VoiceDecoder.OutputSampleRate : (init is { SampleRate: > 0 } sr ? sr.SampleRate : VoiceDecoder.OutputSampleRate));

        writer.WriteBoolean("pcm", wav);
        writer.WriteString("format", wav ? "wav" : VoiceTrack.FileMagic.ToLowerInvariant());
        if (init is { Codec: "steam" } || wav)
        {
            writer.WriteString("payload", "steam-opus");
        }

        writer.WriteStartArray("clips");
        foreach (var clip in clips)
        {
            writer.WriteStartObject();
            writer.WriteNumber("t", clip.StartTick);
            writer.WriteNumber("tEnd", clip.EndTick);
            writer.WriteNumber("time", clip.Time);
            writer.WriteNumber("duration", clip.Duration);
            writer.WriteBoolean("proximity", clip.Proximity);
            WriteOptionalInt(writer, "p", clip.P);
            if (clip.Name is { Length: > 0 })
            {
                writer.WriteString("playerName", clip.Name);
            }

            if (clip.SteamId is { Length: > 0 })
            {
                writer.WriteString("steamId", clip.SteamId);
            }

            if (clip.SteamId64 is { Length: > 0 })
            {
                writer.WriteString("steamId64", clip.SteamId64);
            }

            writer.WriteNumber("slot", clip.Slot);
            writer.WriteString("file", clip.File);
            writer.WriteNumber("packets", clip.Packets);
            writer.WriteNumber("bytes", clip.Bytes);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    internal static void WriteGmodString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is { Length: > 0 })
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteOptionalInt(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } v)
        {
            writer.WriteNumber(name, v);
        }
    }

    private static void WriteSummary(Utf8JsonWriter writer, DemoSummary summary, EntityDecodeStats? entities = null)
    {
        writer.WriteStartObject("summary");
        writer.WriteNumber("totalCommands", summary.TotalCommands);

        if (summary.FirstTick is { } first)
        {
            writer.WriteNumber("firstTick", first);
        }

        if (summary.LastTick is { } last)
        {
            writer.WriteNumber("lastTick", last);
        }

        if (summary.LastContentTick is { } lastContent)
        {
            writer.WriteNumber("lastContentTick", lastContent);
        }

        if (summary.ContentTickCoverage is { } coverage)
        {
            writer.WriteNumber("contentTickCoverage", coverage);
        }

        writer.WriteBoolean("sawStopCommand", summary.SawStopCommand);
        writer.WriteNumber("endOffset", summary.EndOffset);

        if (summary.FileLength is { } fileLength)
        {
            writer.WriteNumber("fileLength", fileLength);
        }

        if (summary.TrailingBytes is { } trailing)
        {
            writer.WriteNumber("trailingBytes", trailing);
        }

        writer.WriteNumber("maxPacketPayloadBytes", summary.MaxPacketPayloadBytes);
        writer.WriteNumber("signonRegionLength", summary.SignonRegionLength);
        writer.WriteBoolean("parsedCleanly", summary.ParsedCleanly);
        writer.WriteBoolean("stringTablesLikelyTruncated", summary.StringTablesLikelyTruncated);
        if (summary.TailRecovery is { } recovery)
        {
            writer.WriteStartObject("tailRecovery");
            writer.WriteString("kind", recovery.Kind.ToString());
            writer.WriteNumber("offset", recovery.Offset);
            writer.WriteString("message", recovery.Message);
            writer.WriteEndObject();
        }

        writer.WriteStartObject("consistency");
        writer.WriteBoolean("playbackFramesMatchPacketCount", summary.PlaybackFramesMatchPacketCount);
        writer.WriteBoolean("playbackTicksMatchLastTick", summary.PlaybackTicksMatchLastTick);
        writer.WriteBoolean("signonLengthMatches", summary.SignonLengthMatches);
        writer.WriteEndObject();

        writer.WriteStartObject("commandCounts");
        foreach (var type in summary.CommandCounts.Keys.OrderBy(t => (byte)t))
        {
            writer.WriteNumber(type.ToString(), summary.CommandCounts[type]);
        }

        writer.WriteEndObject();

        writer.WriteStartObject("payloadBytes");
        foreach (var type in summary.PayloadBytes.Keys.OrderBy(t => (byte)t))
        {
            writer.WriteNumber(type.ToString(), summary.PayloadBytes[type]);
        }

        writer.WriteEndObject();

        writer.WriteStartArray("errors");
        foreach (var error in summary.Errors)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", error.Kind.ToString());
            writer.WriteNumber("offset", error.Offset);
            writer.WriteString("message", error.Message);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        if (entities is not null)
        {
            writer.WriteStartObject("entities");
            writer.WriteString("propIndexMode", entities.Mode.ToString());
            writer.WriteNumber("packets", entities.Packets);
            writer.WriteNumber("packetsClean", entities.PacketsClean);
            writer.WriteNumber("packetsFailed", entities.PacketsFailed);
            writer.WriteNumber("entered", entities.EntitiesEntered);
            writer.WriteNumber("left", entities.EntitiesLeft);
            writer.WriteNumber("originUpdates", entities.OriginUpdates);
            writer.WriteNumber("cameraMatches", entities.CameraMatches);
            writer.WriteBoolean("originsTrusted", entities.OriginsTrusted);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }
}
