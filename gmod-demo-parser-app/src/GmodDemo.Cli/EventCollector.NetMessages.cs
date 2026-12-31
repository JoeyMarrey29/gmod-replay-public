using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace GmodDemo.Parser;

public sealed partial class EventCollector
{
    private void AddNetMessages(PacketCommand packet)
    {
        var walk = _walker.Walk(packet.Payload);
        // Sign-on packets carry the state the recording starts with, whatever tick they are stamped.
        _precache.AddPacket(packet.Payload, walk.Messages,
            packet.Type == DemoCommandType.Signon ? 0 : packet.Tick);
        foreach (var span in walk.Messages.Where(span =>
            span.Type is NetMessageType.NetTick or NetMessageType.SvcServerInfo))
        {
            var clock = new BitReader(packet.Payload);
            clock.Seek(span.StartBit + NetMessageLayout.TypeBits);
            if (span.Type == NetMessageType.NetTick)
            {
                var serverTick = clock.ReadUBitLong(32);
                if (!clock.IsOverflowed) _perpheads.SetServerTick(packet.Tick, serverTick);
            }
            else
            {
                var interval = NetMessageWalker.ReadServerTickInterval(ref clock);
                if (!clock.IsOverflowed) _perpheads.SetServerTickInterval(interval);
            }
        }
        foreach (var span in walk.Messages)
        {
            var reader = new BitReader(packet.Payload);
            reader.Seek(span.StartBit);
            reader.ReadUBitLong(NetMessageLayout.TypeBits);

            switch (span.Type)
            {
                case NetMessageType.NetStringCmd:
                {
                    var text = reader.ReadString();
                    if (text.Length > 0 && !reader.IsOverflowed)
                    {
                        _netLog.AddConsole(packet.Tick, text);
                    }

                    break;
                }

                case NetMessageType.SvcPrint:
                {
                    var text = reader.ReadString();
                    if (text.Length > 0 && !reader.IsOverflowed)
                    {
                        _netLog.Add(new NetLogRow { T = packet.Tick, Type = "print", Text = text });
                    }

                    break;
                }

                case NetMessageType.NetSetConVar:
                {
                    var count = reader.ReadByte();
                    for (var i = 0; i < count && !reader.IsOverflowed; i++)
                    {
                        var name = reader.ReadString();
                        var value = reader.ReadString();
                        _gluapack.ReadConVar(name, value);
                    }

                    break;
                }

                case NetMessageType.SvcVoiceInit:
                {
                    var codec = reader.ReadString(32);
                    var quality = reader.ReadByte();
                    var rate = quality == 255 ? (int)reader.ReadUBitLong(16) : 0;
                    if (!reader.IsOverflowed)
                    {
                        _voice.AddInit(codec, quality, rate);
                    }

                    break;
                }

                case NetMessageType.SvcVoiceData:
                {
                    var before = _voice.Packets.Count;
                    VoiceTrack.ReadVoiceData(ref reader, packet.Tick, _voice);
                    if (_voice.Packets.Count > before)
                    {
                        var spoken = _voice.Packets[^1];
                        _events.Add(new VoiceEvent(spoken.Tick, spoken.Slot, spoken.Proximity, spoken.Payload.Length));
                        _netLog.Add(new NetLogRow
                        {
                            T = packet.Tick,
                            Type = "voice",
                            Slot = spoken.Slot,
                            Bytes = spoken.Payload.Length,
                        });
                    }

                    break;
                }

                case NetMessageType.SvcSounds:
                {
                    var reliable = reader.ReadOneBit() != 0;
                    int soundBits;
                    var soundCount = 1;
                    if (reliable)
                    {
                        soundBits = (int)reader.ReadUBitLong(8);
                    }
                    else
                    {
                        soundCount = (int)reader.ReadUBitLong(8);
                        soundBits = (int)reader.ReadUBitLong(16);
                    }

                    _sounds.AddRange(SoundMessage.Read(ref reader, packet.Tick, soundCount, soundBits));
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "sound",
                        Bits = soundBits,
                        Keys = new Dictionary<string, object?> { ["reliable"] = reliable },
                    });
                    break;
                }

                case NetMessageType.SvcSetView:
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "setview",
                        Entity = (int)reader.ReadUBitLong(NetMessageLayout.MaxEdictBits),
                    });
                    break;

                case NetMessageType.SvcFixAngle:
                {
                    var relative = reader.ReadOneBit() != 0;
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "fixangle",
                        Keys = new Dictionary<string, object?> { ["relative"] = relative },
                    });
                    break;
                }

                case NetMessageType.SvcUserMessage:
                {
                    var id = (int)reader.ReadByte();
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.NetMessageLengthBits);
                    var body = reader.ReadBitsAsBytes(Math.Min(lengthBits, reader.BitsLeft));
                    var (hex, ascii) = NetMessageLog.BodyFields(body);
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "usermessage",
                        Id = id,
                        Bits = lengthBits,
                        Hex = hex,
                        Ascii = ascii,
                    });
                    break;
                }

                case NetMessageType.SvcEntityMessage:
                {
                    var entity = (int)reader.ReadUBitLong(NetMessageLayout.MaxEdictBits);
                    reader.ReadUBitLong(NetMessageLayout.MaxServerClassBits);
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.NetMessageLengthBits);
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "entitymessage",
                        Entity = entity,
                        Bits = lengthBits,
                    });
                    break;
                }

                case NetMessageType.SvcGameEvent:
                {
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.NetMessageLengthBits);
                    if (_gameEvents is { } list)
                    {
                        var decoded = list.ReadEvent(ref reader, lengthBits);
                        if (decoded is not null)
                        {
                            _events.Add(new SourceGameEvent(packet.Tick, decoded.Id, decoded.Name, decoded.Keys));
                            _netLog.Add(new NetLogRow
                            {
                                T = packet.Tick,
                                Type = "game",
                                Id = decoded.Id,
                                Name = decoded.Name,
                                Keys = decoded.Keys,
                            });
                            if (decoded.Name == GmodGameEvents.PlayerSay
                                && GmodGameEvents.SayText(decoded.Keys) is { Length: > 0 } say)
                            {
                                _events.Add(new ChatEvent(
                                    packet.Tick,
                                    say,
                                    UserId: GmodGameEvents.UserId(decoded.Keys),
                                    TeamOnly: GmodGameEvents.TeamOnly(decoded.Keys)));
                            }
                        }
                    }
                    else
                    {
                        var id = (int)reader.ReadUBitLong(NetMessageLayout.MaxEventBits);
                        if (!reader.IsOverflowed)
                        {
                            _events.Add(new SourceGameEvent(packet.Tick, id, null, new Dictionary<string, object?>()));
                            _netLog.Add(new NetLogRow { T = packet.Tick, Type = "game", Id = id, Bits = lengthBits });
                        }
                    }

                    break;
                }

                case NetMessageType.SvcPacketEntities:
                {
                    reader.ReadUBitLong(NetMessageLayout.MaxEdictBits);
                    var isDelta = reader.ReadOneBit() != 0;
                    if (isDelta)
                    {
                        reader.ReadUBitLong(32);
                    }

                    reader.ReadUBitLong(1);
                    reader.ReadUBitLong(NetMessageLayout.MaxEdictBits);
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.DeltaSizeBits);
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "entities",
                        Bits = lengthBits,
                        Delta = isDelta,
                    });
                    break;
                }

                case NetMessageType.SvcTempEntities:
                {
                    var start = reader.BitsRead;
                    var count = (int)reader.ReadUBitLong(8);
                    var lengthBits = (int)reader.ReadVarInt32();
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "tempentities",
                        Id = count,
                        Bits = lengthBits,
                    });
                    if (_entities.Tables is { } tables)
                    {
                        reader.Seek(start);
                        TempEntities.Read(ref reader, packet.Tick, tables);
                    }
                    break;
                }

                case NetMessageType.SvcGModServerToClient:
                {
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.GModMessageLengthBits);
                    var subType = reader.ReadByte();
                    int? nameId = null;
                    int bodyBits;
                    byte[] body;
                    if (subType == 0 && !reader.IsOverflowed)
                    {
                        // wiki net.ReadHeader: unsigned short = util.AddNetworkString id
                        nameId = (int)reader.ReadWord();
                        bodyBits = lengthBits - 8 - 16;
                    }
                    else
                    {
                        bodyBits = lengthBits - 8;
                    }

                    if (bodyBits < 0 || bodyBits > reader.BitsLeft || reader.IsOverflowed)
                    {
                        reader.SetOverflow();
                        break;
                    }

                    body = reader.ReadBitsAsBytes(bodyBits);
                    var (hex, ascii) = NetMessageLog.BodyFields(body);
                    _perpheads.Process(
                        packet.Tick,
                        nameId is { } perpheadsId ? _precache.NetworkName(perpheadsId) : null,
                        body,
                        bodyBits);
                    var clothingKeys = DecodeBonemerge(
                        nameId is { } decodedNameId
                            ? _precache.NetworkName(decodedNameId)
                            : null,
                        body);
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "lua",
                        SubType = subType,
                        Id = nameId,
                        Name = nameId is { } id ? _precache.NetworkName(id) : null,
                        Bits = lengthBits,
                        Hex = hex,
                        Ascii = ascii,
                        Keys = clothingKeys,
                    });

                    break;
                }
            }
        }
    }

    private static IReadOnlyDictionary<string, object?>? DecodeBonemerge(
        string? name,
        byte[] body)
    {
        if (name is null
            || !name.StartsWith("perpheads_bonemerge", StringComparison.Ordinal)
            || body.Length < 4)
        {
            return null;
        }

        var keys = new Dictionary<string, object?>
        {
            ["entity"] = (int)BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(0, 2)),
            ["entry"] = (int)BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2, 2)),
        };

        if (name.EndsWith("_skin", StringComparison.Ordinal)
                 && body.Length >= 5)
        {
            keys["skin"] = body[4].ToString();
        }
        else if (name.EndsWith("_visible", StringComparison.Ordinal)
                 && body.Length >= 5)
        {
            keys["visible"] = body[4] == 0 ? "0" : "1";
        }

        return keys;
    }
}
