using TheBardsGallery.Core.Models;

namespace TheBardsGallery.Core.Audio;

/// <summary>
/// Minimal Standard MIDI File (SMF) parser supporting Format 0 and Format 1.
/// Converts MIDI delta ticks and tempo meta events (0xFF 0x51) into flat millisecond NoteEvents.
/// </summary>
public static class SimpleMidiParser
{
    private const double DefaultMicrosecondsPerQuarterNote = 500_000.0; // 120 BPM

    public static IReadOnlyList<NoteEvent> Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14) throw new InvalidDataException("MIDI data too short.");
        if (!data[..4].SequenceEqual("MThd"u8)) throw new InvalidDataException("Missing MThd header.");

        int headerLen = ReadInt32BE(data, 4);
        if (headerLen < 6 || 8 + headerLen > data.Length) throw new InvalidDataException("Invalid MThd length.");

        ushort format = ReadUInt16BE(data, 8);
        ushort trackCount = ReadUInt16BE(data, 10);
        ushort division = ReadUInt16BE(data, 12);

        if (format > 1) throw new NotSupportedException($"Unsupported MIDI format: {format}.");
        if ((division & 0x8000) != 0) throw new NotSupportedException("SMPTE time division is not supported.");
        int ticksPerQuarter = Math.Max(1, (int)division);

        int offset = 8 + headerLen;
        // Track sequence index so OrderBy preserves insertion order and real tick-0 tempo overrides default 120 BPM.
        var tempoChanges = new List<(long Tick, int Seq, double UsPerQuarter)>
        {
            (0, 0, DefaultMicrosecondsPerQuarterNote)
        };
        int tempoSeq = 1;
        var rawNoteOns = new List<(long Tick, int Pitch, int Velocity, int Channel)>();
        var rawNoteOffs = new List<(long Tick, int Pitch, int Channel)>();

        for (int t = 0; t < trackCount; t++)
        {
            if (offset + 8 > data.Length) break;
            if (!data.Slice(offset, 4).SequenceEqual("MTrk"u8))
                throw new InvalidDataException($"Missing MTrk chunk at offset {offset}.");

            int trackLen = ReadInt32BE(data, offset + 4);
            offset += 8;
            if (trackLen < 0 || (long)offset + trackLen > data.Length)
                throw new InvalidDataException($"Invalid MTrk length {trackLen} at offset {offset - 8}.");

            int trackEnd = offset + trackLen;
            long absTick = 0;
            byte runningStatus = 0;

            while (offset < trackEnd)
            {
                absTick += ReadVarLen(data, ref offset, trackEnd);
                if (offset >= trackEnd) break;

                byte status = data[offset];
                if (status < 0x80)
                {
                    if (runningStatus == 0) throw new InvalidDataException("Invalid running status.");
                    status = runningStatus;
                }
                else
                {
                    offset++;
                    if (status < 0xF0) runningStatus = status;
                }

                if (status == 0xFF)
                {
                    if (offset >= trackEnd) break;
                    byte metaType = data[offset++];
                    int metaLen = (int)ReadVarLen(data, ref offset, trackEnd);
                    if (metaLen < 0 || offset + metaLen > trackEnd) break;

                    if (metaType == 0x51 && metaLen == 3)
                    {
                        double usPerQuarter = (data[offset] << 16) | (data[offset + 1] << 8) | data[offset + 2];
                        if (usPerQuarter > 0) tempoChanges.Add((absTick, tempoSeq++, usPerQuarter));
                    }

                    offset += metaLen;
                }
                else if (status is 0xF0 or 0xF7)
                {
                    int sysExLen = (int)ReadVarLen(data, ref offset, trackEnd);
                    if (sysExLen < 0) throw new InvalidDataException("Invalid SysEx length.");
                    offset = Math.Min(offset + sysExLen, trackEnd);
                }
                else
                {
                    int msgType = status & 0xF0;
                    int channel = status & 0x0F;

                    if (msgType is 0xC0 or 0xD0)
                    {
                        offset = Math.Min(offset + 1, trackEnd);
                    }
                    else
                    {
                        if (offset + 2 > trackEnd) break;
                        byte d1 = data[offset++];
                        byte d2 = data[offset++];

                        if (msgType == 0x90 && d2 > 0)
                        {
                            rawNoteOns.Add((absTick, d1, d2, channel));
                        }
                        else if (msgType == 0x80 || (msgType == 0x90 && d2 == 0))
                        {
                            rawNoteOffs.Add((absTick, d1, channel));
                        }
                    }
                }
            }

            offset = trackEnd;
        }

        // Stable sort by (Tick, Seq), then keep only the latest tempo change at each tick.
        tempoChanges.Sort((a, b) =>
        {
            int cmp = a.Tick.CompareTo(b.Tick);
            return cmp != 0 ? cmp : a.Seq.CompareTo(b.Seq);
        });

        var collapsedTempos = new List<(long Tick, double UsPerQuarter)>(tempoChanges.Count);
        foreach (var (tick, _, us) in tempoChanges)
        {
            if (collapsedTempos.Count > 0 && collapsedTempos[^1].Tick == tick)
                collapsedTempos[^1] = (tick, us);
            else
                collapsedTempos.Add((tick, us));
        }

        var tickToMs = BuildTickToMsConverter(collapsedTempos, ticksPerQuarter);

        // Pair note-ons with matching note-offs
        var offQueues = new Dictionary<(int Channel, int Pitch), Queue<long>>();
        rawNoteOffs.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        foreach (var off in rawNoteOffs)
        {
            var key = (off.Channel, off.Pitch);
            if (!offQueues.TryGetValue(key, out var q))
            {
                q = new Queue<long>();
                offQueues[key] = q;
            }
            q.Enqueue(off.Tick);
        }

        rawNoteOns.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        var result = new List<NoteEvent>(rawNoteOns.Count);
        foreach (var on in rawNoteOns)
        {
            long offTick = on.Tick + ticksPerQuarter; // fallback duration = 1 quarter note
            if (offQueues.TryGetValue((on.Channel, on.Pitch), out var q))
            {
                while (q.Count > 0 && q.Peek() < on.Tick) q.Dequeue();
                if (q.Count > 0) offTick = q.Dequeue();
            }

            double startMs = tickToMs(on.Tick);
            double endMs = tickToMs(offTick);
            result.Add(new NoteEvent(startMs, Math.Max(20.0, endMs - startMs), on.Pitch, on.Velocity, on.Channel));
        }

        return result;
    }

    private static Func<long, double> BuildTickToMsConverter(
        List<(long Tick, double UsPerQuarter)> tempoChanges,
        int ticksPerQuarter)
    {
        var segments = new List<(long StartTick, double StartMs, double MsPerTick)>(tempoChanges.Count);
        double curMs = 0.0;
        long prevTick = 0;
        double prevUs = DefaultMicrosecondsPerQuarterNote;

        foreach (var (tick, us) in tempoChanges)
        {
            if (tick > prevTick)
            {
                curMs += (tick - prevTick) * (prevUs / 1000.0) / ticksPerQuarter;
            }
            segments.Add((tick, curMs, (us / 1000.0) / ticksPerQuarter));
            prevTick = tick;
            prevUs = us;
        }

        return queryTick =>
        {
            var seg = segments[0];
            for (int i = 1; i < segments.Count; i++)
            {
                if (segments[i].StartTick <= queryTick) seg = segments[i];
                else break;
            }
            return seg.StartMs + (queryTick - seg.StartTick) * seg.MsPerTick;
        };
    }

    private static int ReadInt32BE(ReadOnlySpan<byte> data, int offset) =>
        (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private static ushort ReadUInt16BE(ReadOnlySpan<byte> data, int offset) =>
        (ushort)((data[offset] << 8) | data[offset + 1]);

    private static long ReadVarLen(ReadOnlySpan<byte> data, ref int offset, int limit)
    {
        long value = 0;
        for (int i = 0; i < 4; i++)
        {
            if (offset >= limit) throw new InvalidDataException("Unexpected end of MIDI track while reading VLQ.");
            byte b = data[offset++];
            value = (value << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0) return value;
        }

        throw new InvalidDataException("MIDI variable-length quantity exceeded 4 bytes.");
    }
}
