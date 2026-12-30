using System.Numerics;
using System.Text;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;
using TheBardsGallery.Core.Simulation;

namespace TheBardsGallery;

/// <summary>
/// Server/simulation system driving BardSimulationEngine with:
/// - Multiplayer seat/faction authorization on Start/Stop commands
/// - Persistent LastingId keys (safe across saves/reloads/MP)
/// - Single source of truth for skill level (reads/writes native ModSkill)
/// - Single-pass O(N) character index per tick
/// - Full deterministic IStateHashed covering active performances and progress
/// - Fixed server-authoritative simulation parameters (immune to client-local settings drift)
/// </summary>
public sealed class BardsGallerySystem :
    ITickSystem,
    IStateHashed,
    IModSaveData,
    IWorldReady,
    ISnapshotSource,
    IPausedCommandHandler
{
    private const float MoveStopDistanceSq = 12f * 12f;

    private readonly BardSimulationEngine _engine = new();
    private readonly ModSkill _bardSkill;
    private readonly IReadOnlyDictionary<string, StatusEffect> _buffEffects;
    private readonly bool _enableCustomSongs;
    private readonly bool _stopOnMove;
    private readonly Action<string> _log;

    private readonly Dictionary<string, Vector3> _startPositions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CharacterId Handle, Vector3 Pos, CharacterStats? Stats, int Faction)> _liveByKey = new(StringComparer.Ordinal);
    private readonly List<(string Key, Vector3 Pos, bool IsPlayer)> _liveList = [];

    private ActivePerformancesExtra _cachedExtra = new();
    private bool _snapshotDirty = true;

    public BardsGallerySystem(
        BardsGallerySettings initialSettings,
        ModSkill bardSkill,
        IReadOnlyDictionary<string, StatusEffect> buffEffects,
        IReadOnlyList<SongDefinition> customSongs,
        Action<string> log)
    {
        _bardSkill = bardSkill;
        _buffEffects = buffEffects;
        _enableCustomSongs = initialSettings.EnableCustomSongs;
        _stopOnMove = initialSettings.StopOnMove;
        _log = log;

        // Capture simulation parameters once at world creation so client UI edits cannot desync a running MP world.
        _engine.GlobalXpRate = Math.Clamp(initialSettings.XpRate, 0.1f, 5.0f);
        _engine.AwardIntervalTicks = Math.Clamp(initialSettings.AwardIntervalTicks, 30, 300);
        _engine.BuffDurationTicks = _engine.AwardIntervalTicks + 30;

        foreach (var song in customSongs) _engine.RegisterCustomSong(song);
    }

    public BardSimulationEngine Engine => _engine;

    /// <summary>
    /// Validates that the sending multiplayer seat actually controls the target character's faction.
    /// </summary>
    public static bool CanSeatControlCharacter(World world, SimCommand command, string performerKey)
    {
        if (string.IsNullOrWhiteSpace(performerKey)) return false;

        // Seat 0 is local singleplayer/host command; remote clients carry seat > 0 stamped by the server hub.
        var seat = world.Players.SeatOf(command);
        if (seat is null) return command.Seat == 0;

        var seatFaction = seat.Faction;
        if (seatFaction is null) return false;

        var next = world.Characters.Next;
        for (int slot = 0; slot < next.Length; slot++)
        {
            var cold = world.Characters.Cold(slot);
            if (cold is null) continue;
            if (!string.Equals(cold.LastingId.ToString(), performerKey, StringComparison.Ordinal)) continue;
            return cold.Faction == seatFaction.Index;
        }

        return false;
    }

    public void Ready(World world, bool fromSave)
    {
        _snapshotDirty = true;
    }

    public bool HandlePaused(World world, SimCommand command) => HandleCommand(world, command);

    public void Tick(World world, double dt)
    {
        if (_engine.ActivePerformances.Count == 0) return;

        RebuildLiveIndex(world);

        var toStop = new List<string>();
        foreach (var perf in _engine.ActivePerformances)
        {
            if (!_liveByKey.TryGetValue(perf.PerformerId, out var entry))
            {
                toStop.Add(perf.PerformerId);
                continue;
            }

            if (_stopOnMove && _startPositions.TryGetValue(perf.PerformerId, out var startPos) &&
                Vector3.DistanceSquared(startPos, entry.Pos) > MoveStopDistanceSq)
            {
                toStop.Add(perf.PerformerId);
                continue;
            }

            _engine.UpdatePosition(perf.PerformerId, entry.Pos.X, entry.Pos.Y, entry.Pos.Z);
        }

        foreach (string key in toStop)
        {
            _engine.StopPerformance(key);
            _startPositions.Remove(key);
            _snapshotDirty = true;
        }

        var outcome = _engine.Step(
            world.Tick,
            (perf, radius) => FindListenersInRadius(perf, radius),
            performerKey =>
            {
                if (_liveByKey.TryGetValue(performerKey, out var entry) && entry.Stats is not null)
                    return (int)MathF.Floor(_bardSkill.Level(entry.Stats));
                return null;
            });

        if (outcome.FinishedPerformerIds.Count > 0)
        {
            foreach (string id in outcome.FinishedPerformerIds) _startPositions.Remove(id);
            _snapshotDirty = true;
        }

        foreach (var award in outcome.XpAwards)
        {
            if (_liveByKey.TryGetValue(award.PerformerId, out var entry) && entry.Stats is not null)
            {
                _bardSkill.Gain(entry.Stats, (float)award.Amount);
            }
        }

        foreach (var buff in outcome.Buffs)
        {
            if (!_buffEffects.TryGetValue(buff.EffectId, out var effect)) continue;
            if (!_liveByKey.TryGetValue(buff.TargetCharacterId, out var entry)) continue;

            float hours = Math.Max(0.05f, buff.DurationTicks / 15f / 60f);
            effect.Apply(world, entry.Handle, hours, buff.Tier);
        }

        if (_engine.ActivePerformances.Count > 0) _snapshotDirty = true;
    }

    public bool HandleCommand(World world, SimCommand command)
    {
        switch (command)
        {
            case StartPerformanceCommand start:
            {
                if (!CanSeatControlCharacter(world, start, start.PerformerId))
                {
                    _log($"[{BardCatalog.ModId}] Unauthorized start ignored for '{start.PerformerId}' (seat={start.Seat}).");
                    return true;
                }

                var song = _engine.FindSong(start.SongId);
                if (song is { IsUserCustom: true } && !_enableCustomSongs)
                {
                    _log($"[{BardCatalog.ModId}] Custom songs are disabled on this server.");
                    return true;
                }

                if (!TryFindLiveCharacter(world, start.PerformerId, out var pos, out var stats)) return false;
                int skillLevel = stats is not null ? (int)MathF.Floor(_bardSkill.Level(stats)) : 1;

                if (_engine.TryStartPerformance(
                        start.PerformerId,
                        start.InstrumentId,
                        start.SongId,
                        world.Tick,
                        start.IsLooping,
                        pos.X, pos.Y, pos.Z,
                        out string error,
                        performerLevelOverride: skillLevel))
                {
                    _startPositions[start.PerformerId] = pos;
                    _snapshotDirty = true;
                    _log($"[{BardCatalog.ModId}] '{start.PerformerId}' (Lv {skillLevel}) started '{start.SongId}' on '{start.InstrumentId}' (loop={start.IsLooping})");
                }
                else
                {
                    _log($"[{BardCatalog.ModId}] Rejected start for '{start.PerformerId}': {error}");
                }
                return true;
            }

            case StopPerformanceCommand stop:
            {
                if (!CanSeatControlCharacter(world, stop, stop.PerformerId))
                {
                    _log($"[{BardCatalog.ModId}] Unauthorized stop ignored for '{stop.PerformerId}' (seat={stop.Seat}).");
                    return true;
                }

                if (_engine.StopPerformance(stop.PerformerId))
                {
                    _startPositions.Remove(stop.PerformerId);
                    _snapshotDirty = true;
                    _log($"[{BardCatalog.ModId}] '{stop.PerformerId}' stopped playing.");
                }
                return true;
            }

            default:
                return false;
        }
    }

    public object? Publish(World world)
    {
        if (_snapshotDirty)
        {
            _cachedExtra = new ActivePerformancesExtra
            {
                ServerTick = world.Tick,
                Performances = _engine.ActivePerformances.OrderBy(p => p.PerformerId, StringComparer.Ordinal).ToList()
            };
            _snapshotDirty = false;
        }

        return _cachedExtra;
    }

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add((ulong)_engine.ActivePerformances.Count);
        foreach (var perf in _engine.ActivePerformances.OrderBy(p => p.PerformerId, StringComparer.Ordinal))
        {
            hasher.Add(BardSimulationEngine.Fnv1a64(perf.PerformerId));
            hasher.Add(BardSimulationEngine.Fnv1a64(perf.InstrumentId));
            hasher.Add(BardSimulationEngine.Fnv1a64(perf.SongId));
            hasher.Add((ulong)perf.StartTick);
            hasher.Add(perf.IsLooping ? 1UL : 0UL);
            hasher.Add((ulong)perf.PerformerLevel);
            hasher.Add((ulong)perf.LastAwardTick);
            hasher.Add((ulong)BitConverter.SingleToInt32Bits(perf.PosX));
            hasher.Add((ulong)BitConverter.SingleToInt32Bits(perf.PosY));
            hasher.Add((ulong)BitConverter.SingleToInt32Bits(perf.PosZ));
        }

        hasher.Add((ulong)_engine.AllProgress.Count);
        foreach (var p in _engine.AllProgress.OrderBy(x => x.CharacterId, StringComparer.Ordinal))
        {
            hasher.Add(BardSimulationEngine.Fnv1a64(p.CharacterId));
            hasher.Add((ulong)p.Level);
            hasher.Add((ulong)BitConverter.DoubleToInt64Bits(p.TotalXp));
            hasher.Add((ulong)p.TotalPerformancesCompleted);
            hasher.Add((ulong)p.PeakAudience);
        }
    }

    public void Write(Stream stream)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(_engine.SerializeProgressJson());
        stream.Write(bytes, 0, bytes.Length);
    }

    public void Read(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        string json = reader.ReadToEnd();
        _engine.LoadProgressJson(json);
    }

    private void RebuildLiveIndex(World world)
    {
        _liveByKey.Clear();
        _liveList.Clear();

        var next = world.Characters.Next;
        for (int slot = 0; slot < next.Length; slot++)
        {
            var cold = world.Characters.Cold(slot);
            if (cold is null) continue;

            string key = cold.LastingId.ToString();
            var pos = next[slot].Position;
            bool isPlayer = world.Players.Of(cold.Faction) is not null;

            _liveByKey[key] = (world.Characters.IdOf(slot), pos, cold.Stats, cold.Faction);
            _liveList.Add((key, pos, isPlayer));
        }
    }

    private IReadOnlyList<AudienceMember> FindListenersInRadius(PerformanceState perf, float radius)
    {
        var result = new List<AudienceMember>();
        float radiusSq = radius * radius;
        var origin = new Vector3(perf.PosX, perf.PosY, perf.PosZ);

        for (int i = 0; i < _liveList.Count; i++)
        {
            var entry = _liveList[i];
            if (string.Equals(entry.Key, perf.PerformerId, StringComparison.Ordinal)) continue;
            if (Vector3.DistanceSquared(origin, entry.Pos) > radiusSq) continue;
            result.Add(new AudienceMember(entry.Key, entry.IsPlayer));
        }

        return result;
    }

    private static bool TryFindLiveCharacter(World world, string lastingKey, out Vector3 pos, out CharacterStats? stats)
    {
        pos = default;
        stats = null;
        if (string.IsNullOrWhiteSpace(lastingKey)) return false;

        var next = world.Characters.Next;
        for (int slot = 0; slot < next.Length; slot++)
        {
            var cold = world.Characters.Cold(slot);
            if (cold is null) continue;
            if (!string.Equals(cold.LastingId.ToString(), lastingKey, StringComparison.Ordinal)) continue;

            pos = next[slot].Position;
            stats = cold.Stats;
            return true;
        }

        return false;
    }
}
