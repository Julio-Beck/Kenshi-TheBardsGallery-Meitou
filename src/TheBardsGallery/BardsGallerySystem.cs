using System.Text;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;
using TheBardsGallery.Core.Simulation;

namespace TheBardsGallery;

/// <summary>
/// Server/simulation system driving BardSimulationEngine, applying XP to the registered
/// ModSkill, refreshing StatusEffects on listeners within audible radius, syncing active
/// performances via ActivePerformancesExtra, and persisting progress in mod save data.
/// </summary>
public sealed class BardsGallerySystem :
    ITickSystem,
    IStateHashed,
    IModSaveData,
    IWorldReady,
    ISnapshotSource,
    IPausedCommandHandler
{
    private readonly BardSimulationEngine _engine = new();
    private readonly BardsGallerySettings _settings;
    private readonly ModSkill _bardSkill;
    private readonly IReadOnlyDictionary<string, StatusEffect> _buffEffects;
    private readonly IReadOnlyList<SongDefinition> _customSongs;
    private readonly Action<string> _log;

    private ActivePerformancesExtra _cachedExtra = new();
    private bool _snapshotDirty = true;

    public BardsGallerySystem(
        BardsGallerySettings settings,
        ModSkill bardSkill,
        IReadOnlyDictionary<string, StatusEffect> buffEffects,
        IReadOnlyList<SongDefinition> customSongs,
        Action<string> log)
    {
        _settings = settings;
        _bardSkill = bardSkill;
        _buffEffects = buffEffects;
        _customSongs = customSongs;
        _log = log;

        ApplySettings();
        foreach (var song in _customSongs) _engine.RegisterCustomSong(song);
    }

    public BardSimulationEngine Engine => _engine;

    public void ApplySettings()
    {
        _engine.GlobalXpRate = Math.Clamp(_settings.XpRate, 0.1f, 5.0f);
        _engine.AwardIntervalTicks = Math.Clamp(_settings.AwardIntervalTicks, 30, 300);
        _engine.BuffDurationTicks = _engine.AwardIntervalTicks + 30;
    }

    public void Ready(World world, bool fromSave)
    {
        _snapshotDirty = true;
    }

    public bool HandlePaused(World world, SimCommand command) => HandleCommand(world, command);

    public void Tick(World world, double dt)
    {
        ApplySettings();

        // Update positions of active performers and stop missing characters
        var toStop = new List<string>();
        foreach (var perf in _engine.ActivePerformances.ToList())
        {
            if (!TryFindCharacterPosition(world, perf.PerformerId, out var pos))
            {
                toStop.Add(perf.PerformerId);
                continue;
            }
            _engine.UpdatePosition(perf.PerformerId, pos.X, pos.Y, pos.Z);
        }

        foreach (string id in toStop)
        {
            _engine.StopPerformance(id);
            _snapshotDirty = true;
        }

        long currentTick = world.Tick;
        var outcome = _engine.Step(currentTick, (perf, radius) => FindListenersInRadius(world, perf, radius));

        if (outcome.FinishedPerformerIds.Count > 0) _snapshotDirty = true;

        // Apply XP awards to native ModSkill
        foreach (var award in outcome.XpAwards)
        {
            if (TryFindCharacterStats(world, award.PerformerId, out var stats))
            {
                _bardSkill.Gain(stats, (float)award.Amount);
            }
        }

        // Apply / refresh native StatusEffects for listeners & performer
        foreach (var buff in outcome.Buffs)
        {
            if (!_buffEffects.TryGetValue(buff.EffectId, out var effect)) continue;
            if (!TryFindCharacterHandle(world, buff.TargetCharacterId, out var charHandle)) continue;

            // Convert ticks (15 Hz) into approximate game hours (small derived window)
            float hours = Math.Max(0.05f, buff.DurationTicks / 15f / 60f);
            effect.Apply(world, charHandle, hours, buff.Tier);
        }

        if (_engine.ActivePerformances.Count > 0) _snapshotDirty = true;
    }

    public bool HandleCommand(World world, SimCommand command)
    {
        switch (command)
        {
            case StartPerformanceCommand start:
                if (!TryFindCharacterPosition(world, start.PerformerId, out var pos)) return false;
                if (_engine.TryStartPerformance(
                        start.PerformerId,
                        start.InstrumentId,
                        start.SongId,
                        world.Tick,
                        start.IsLooping,
                        pos.X, pos.Y, pos.Z,
                        out string error))
                {
                    _snapshotDirty = true;
                    _log($"[{BardCatalog.ModId}] '{start.PerformerId}' started '{start.SongId}' on '{start.InstrumentId}' (loop={start.IsLooping})");
                }
                else
                {
                    _log($"[{BardCatalog.ModId}] Rejected start for '{start.PerformerId}': {error}");
                }
                return true;

            case StopPerformanceCommand stop:
                if (_engine.StopPerformance(stop.PerformerId))
                {
                    _snapshotDirty = true;
                    _log($"[{BardCatalog.ModId}] '{stop.PerformerId}' stopped playing.");
                }
                return true;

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
            hasher.Add(HashString(perf.PerformerId));
            hasher.Add(HashString(perf.InstrumentId));
            hasher.Add(HashString(perf.SongId));
            hasher.Add((ulong)perf.StartTick);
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

    // --- World lookup helpers ---
    private static ulong HashString(string value)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char ch in value)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private static bool TryFindCharacterHandle(World world, string characterId, out CharacterId handle)
    {
        handle = default;
        if (string.IsNullOrWhiteSpace(characterId)) return false;

        var next = world.Characters.Next;
        for (int slot = 0; slot < next.Length; slot++)
        {
            if (world.Characters.Cold(slot) is null) continue;
            var id = world.Characters.IdOf(slot);
            if (string.Equals(id.ToString(), characterId, StringComparison.Ordinal))
            {
                handle = id;
                return true;
            }
        }
        return false;
    }

    private static bool TryFindCharacterPosition(World world, string characterId, out System.Numerics.Vector3 pos)
    {
        pos = default;
        if (string.IsNullOrWhiteSpace(characterId)) return false;

        var next = world.Characters.Next;
        for (int slot = 0; slot < next.Length; slot++)
        {
            if (world.Characters.Cold(slot) is null) continue;
            var id = world.Characters.IdOf(slot);
            if (string.Equals(id.ToString(), characterId, StringComparison.Ordinal))
            {
                pos = next[slot].Position;
                return true;
            }
        }
        return false;
    }

    private static bool TryFindCharacterStats(World world, string characterId, out CharacterStats stats)
    {
        stats = null!;
        if (string.IsNullOrWhiteSpace(characterId)) return false;

        var next = world.Characters.Next;
        for (int slot = 0; slot < next.Length; slot++)
        {
            if (world.Characters.Cold(slot) is not { Stats: { } s }) continue;
            var id = world.Characters.IdOf(slot);
            if (string.Equals(id.ToString(), characterId, StringComparison.Ordinal))
            {
                stats = s;
                return true;
            }
        }
        return false;
    }

    private static IReadOnlyList<AudienceMember> FindListenersInRadius(World world, PerformanceState perf, float radius)
    {
        var result = new List<AudienceMember>();
        float radiusSq = radius * radius;
        var origin = new System.Numerics.Vector3(perf.PosX, perf.PosY, perf.PosZ);

        var next = world.Characters.Next;
        for (int slot = 0; slot < next.Length; slot++)
        {
            var cold = world.Characters.Cold(slot);
            if (cold is null) continue;

            var id = world.Characters.IdOf(slot);
            string idStr = id.ToString();
            if (string.Equals(idStr, perf.PerformerId, StringComparison.Ordinal)) continue;

            if (System.Numerics.Vector3.DistanceSquared(origin, next[slot].Position) > radiusSq) continue;

            bool isPlayer = world.Players.Of(cold.Faction) is not null;
            result.Add(new AudienceMember(idStr, isPlayer));
        }

        return result;
    }
}
