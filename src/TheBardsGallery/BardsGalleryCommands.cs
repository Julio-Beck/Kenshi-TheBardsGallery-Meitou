using Meitou.Simulation;
using Meitou.Simulation.Network;
using TheBardsGallery.Core.Models;
using TheBardsGallery.Core.Protocol;

namespace TheBardsGallery;

public sealed record StartPerformanceCommand(
    string PerformerId,
    string InstrumentId,
    string SongId,
    bool IsLooping) : SimCommand;

public sealed record StopPerformanceCommand(string PerformerId) : SimCommand;

public sealed class StartPerformanceCommandCodec : ICommandCodec<StartPerformanceCommand>
{
    public void Write(BinaryWriter writer, StartPerformanceCommand command)
    {
        BardProtocolCodecs.WriteStart(writer, new StartPerformancePayload(
            command.PerformerId,
            command.InstrumentId,
            command.SongId,
            command.IsLooping));
    }

    public StartPerformanceCommand Read(BinaryReader reader, long tick)
    {
        var p = BardProtocolCodecs.ReadStart(reader);
        return new StartPerformanceCommand(p.PerformerId, p.InstrumentId, p.SongId, p.IsLooping)
        {
            Tick = tick
        };
    }
}

public sealed class StopPerformanceCommandCodec : ICommandCodec<StopPerformanceCommand>
{
    public void Write(BinaryWriter writer, StopPerformanceCommand command)
    {
        BardProtocolCodecs.WriteStop(writer, new StopPerformancePayload(command.PerformerId));
    }

    public StopPerformanceCommand Read(BinaryReader reader, long tick)
    {
        var p = BardProtocolCodecs.ReadStop(reader);
        return new StopPerformanceCommand(p.PerformerId)
        {
            Tick = tick
        };
    }
}

/// <summary>
/// Replicated snapshot extra carrying all active performances so clients (including late joiners)
/// can render synced 3D audio and UI state without streaming audio bytes.
/// </summary>
public sealed class ActivePerformancesExtra
{
    public IReadOnlyList<PerformanceState> Performances { get; init; } = [];
    public long ServerTick { get; init; }
}

public sealed class ActivePerformancesExtraCodec : ISnapshotExtraCodec<ActivePerformancesExtra>
{
    public void Write(BinaryWriter writer, ActivePerformancesExtra extra)
    {
        writer.Write(extra.ServerTick);
        BardProtocolCodecs.WriteActiveSnapshot(writer, extra.Performances);
    }

    public ActivePerformancesExtra Read(BinaryReader reader)
    {
        long tick = reader.ReadInt64();
        var list = BardProtocolCodecs.ReadActiveSnapshot(reader);
        return new ActivePerformancesExtra
        {
            ServerTick = tick,
            Performances = list
        };
    }
}
