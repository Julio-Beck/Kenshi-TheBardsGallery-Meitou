using TheBardsGallery.Core.Models;

namespace TheBardsGallery.Core.Protocol;

public sealed record StartPerformancePayload(
    string PerformerId,
    string InstrumentId,
    string SongId,
    bool IsLooping);

public sealed record StopPerformancePayload(string PerformerId);

/// <summary>
/// Binary serialization helpers compatible with MeitouClient ICommandCodec&lt;T&gt;
/// and ISnapshotExtraCodec&lt;T&gt; (BinaryWriter / BinaryReader, UTF-8 strings).
/// </summary>
public static class BardProtocolCodecs
{
    public const int SchemaVersion = 2;
    public const int MaxPerformancesPerSnapshot = 64;

    public static void WriteStart(BinaryWriter w, StartPerformancePayload payload)
    {
        w.Write(SchemaVersion);
        w.Write(payload.PerformerId);
        w.Write(payload.InstrumentId);
        w.Write(payload.SongId);
        w.Write(payload.IsLooping);
    }

    public static StartPerformancePayload ReadStart(BinaryReader r)
    {
        int version = r.ReadInt32();
        if (version != SchemaVersion) throw new InvalidDataException($"Unsupported StartPerformance schema: {version}.");
        return new StartPerformancePayload(
            PerformerId: r.ReadString(),
            InstrumentId: r.ReadString(),
            SongId: r.ReadString(),
            IsLooping: r.ReadBoolean());
    }

    public static void WriteStop(BinaryWriter w, StopPerformancePayload payload)
    {
        w.Write(SchemaVersion);
        w.Write(payload.PerformerId);
    }

    public static StopPerformancePayload ReadStop(BinaryReader r)
    {
        int version = r.ReadInt32();
        if (version != SchemaVersion) throw new InvalidDataException($"Unsupported StopPerformance schema: {version}.");
        return new StopPerformancePayload(r.ReadString());
    }

    public static void WriteActiveSnapshot(BinaryWriter w, IReadOnlyList<PerformanceState> active)
    {
        w.Write(SchemaVersion);
        int count = Math.Min(active.Count, MaxPerformancesPerSnapshot);
        w.Write(count);

        for (int i = 0; i < count; i++)
        {
            var p = active[i];
            w.Write(p.PerformerId);
            w.Write(p.InstrumentId);
            w.Write(p.SongId);
            w.Write(p.StartTick);
            w.Write(p.IsLooping);
            w.Write(p.PosX);
            w.Write(p.PosY);
            w.Write(p.PosZ);
            w.Write(p.PerformerLevel);
        }
    }

    public static List<PerformanceState> ReadActiveSnapshot(BinaryReader r)
    {
        int version = r.ReadInt32();
        if (version != SchemaVersion) throw new InvalidDataException($"Unsupported snapshot schema: {version}.");

        int count = r.ReadInt32();
        if (count < 0 || count > MaxPerformancesPerSnapshot)
            throw new InvalidDataException($"Invalid performance count: {count}.");

        var list = new List<PerformanceState>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(new PerformanceState(
                PerformerId: r.ReadString(),
                InstrumentId: r.ReadString(),
                SongId: r.ReadString(),
                StartTick: r.ReadInt64(),
                IsLooping: r.ReadBoolean(),
                PosX: r.ReadSingle(),
                PosY: r.ReadSingle(),
                PosZ: r.ReadSingle(),
                PerformerLevel: Math.Max(1, r.ReadInt32()),
                LastPlayerListeners: 0,
                LastNpcListeners: 0,
                LastAwardTick: 0));
        }

        return list;
    }
}
