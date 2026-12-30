using System.Text.Json;
using TheBardsGallery.Core.Audio;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;
using TheBardsGallery.Core.Progression;

namespace TheBardsGallery.Core.Simulation;

/// <summary>
/// Deterministic simulation core for active performances, audience XP calculation,
/// buff grants, song unlocks, and versioned save metadata.
/// The host's native ModSkill level is the single source of truth when supplied via performerLevelOverride.
/// </summary>
public sealed class BardSimulationEngine
{
    public const int SaveSchemaVersion = 1;

    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = false };

    private sealed class SaveEnvelope
    {
        public int Version { get; set; } = SaveSchemaVersion;
        public List<BardCharacterProgress> Progress { get; set; } = [];
    }

    private readonly Dictionary<string, PerformanceState> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BardCharacterProgress> _progress = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InstrumentDefinition> _instruments = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SongDefinition> _songs = new(StringComparer.OrdinalIgnoreCase);

    public int AwardIntervalTicks { get; set; } = 60; // ~4 seconds at 15 Hz
    public int BuffDurationTicks { get; set; } = 90;  // slightly longer than award interval ("derived")
    public double GlobalXpRate { get; set; } = 1.0;
    public double TicksPerSecond { get; set; } = PerformanceScheduler.DefaultTicksPerSecond;

    public BardSimulationEngine()
    {
        foreach (var inst in BardCatalog.DefaultInstruments) _instruments[inst.Id] = inst;
        foreach (var song in BardCatalog.DefaultSongs) _songs[song.Id] = song;
    }

    public IReadOnlyCollection<PerformanceState> ActivePerformances => _active.Values;
    public IReadOnlyCollection<BardCharacterProgress> AllProgress => _progress.Values;

    public void RegisterCustomSong(SongDefinition song)
    {
        ArgumentNullException.ThrowIfNull(song);
        _songs[song.Id] = song;
    }

    public SongDefinition? FindSong(string songId) =>
        string.IsNullOrWhiteSpace(songId) ? null : _songs.GetValueOrDefault(songId.Trim());

    public BardCharacterProgress GetOrCreateProgress(string characterId)
    {
        if (!_progress.TryGetValue(characterId, out var p))
        {
            p = new BardCharacterProgress { CharacterId = characterId };
            _progress[characterId] = p;
        }
        return p;
    }

    public bool TryStartPerformance(
        string performerId,
        string instrumentId,
        string songId,
        long currentTick,
        bool isLooping,
        float x, float y, float z,
        out string error,
        int? performerLevelOverride = null)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(performerId)) { error = "Invalid performer ID."; return false; }
        if (!_instruments.TryGetValue(instrumentId, out var inst)) { error = $"Unknown instrument '{instrumentId}'."; return false; }
        if (!_songs.TryGetValue(songId, out var song)) { error = $"Unknown song '{songId}'."; return false; }
        if (!BardCatalog.IsInstrumentCompatible(song, inst.Id)) { error = $"'{song.Title}' cannot be played on '{inst.DisplayName}'."; return false; }

        var progress = GetOrCreateProgress(performerId);
        int effectiveLevel = Math.Clamp(performerLevelOverride ?? progress.Level, BardProgressionRules.MinLevel, BardProgressionRules.MaxLevel);
        progress.Level = effectiveLevel;

        if (!BardProgressionRules.CanPlay(effectiveLevel, inst, song))
        {
            error = $"Requires Bard level {Math.Max(inst.RequiredLevel, song.RequiredLevel)}.";
            return false;
        }

        _active[performerId] = new PerformanceState(
            PerformerId: performerId,
            InstrumentId: inst.Id,
            SongId: song.Id,
            StartTick: currentTick,
            IsLooping: isLooping && song.IsLoopable,
            PosX: x, PosY: y, PosZ: z,
            PerformerLevel: effectiveLevel,
            LastPlayerListeners: 0,
            LastNpcListeners: 0,
            LastAwardTick: currentTick);

        return true;
    }

    public bool StopPerformance(string performerId) => _active.Remove(performerId);

    public void UpdatePosition(string performerId, float x, float y, float z)
    {
        if (_active.TryGetValue(performerId, out var state))
        {
            _active[performerId] = state with { PosX = x, PosY = y, PosZ = z };
        }
    }

    public TickOutcome Step(
        long currentTick,
        Func<PerformanceState, float, IReadOnlyList<AudienceMember>> getListenersInRadius,
        Func<string, int?>? getAuthoritativeLevel = null)
    {
        var buffs = new List<BuffGrant>();
        var awards = new List<XpAward>();
        var finished = new List<string>();

        // Sorted order ensures deterministic evaluation across machines
        foreach (var id in _active.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
        {
            var state = _active[id];
            if (!_instruments.TryGetValue(state.InstrumentId, out var inst) ||
                !_songs.TryGetValue(state.SongId, out var song))
            {
                finished.Add(id);
                _active.Remove(id);
                continue;
            }

            if (PerformanceScheduler.IsFinished(state.StartTick, currentTick, song.DurationSeconds, state.IsLooping, TicksPerSecond))
            {
                GetOrCreateProgress(id).TotalPerformancesCompleted++;
                finished.Add(id);
                _active.Remove(id);
                continue;
            }

            if (currentTick - state.LastAwardTick < AwardIntervalTicks) continue;

            var listeners = getListenersInRadius(state, inst.AudibleRadius);
            int playerCount = 0;
            int npcCount = 0;
            var progress = GetOrCreateProgress(id);
            int authLevel = getAuthoritativeLevel?.Invoke(id) ?? progress.Level;
            int prevLevel = Math.Clamp(authLevel, BardProgressionRules.MinLevel, BardProgressionRules.MaxLevel);
            int tier = BardProgressionRules.BuffTierForLevel(prevLevel);

            foreach (var listener in listeners)
            {
                if (listener.IsPlayer) playerCount++;
                else npcCount++;

                buffs.Add(new BuffGrant(listener.CharacterId, inst.BuffEffectId, BuffDurationTicks, tier));
            }

            // Performer also feels the groove
            buffs.Add(new BuffGrant(id, inst.BuffEffectId, BuffDurationTicks, tier));

            double xp = BardProgressionRules.CalculateXpAward(song.DifficultyMultiplier, playerCount, npcCount, GlobalXpRate);
            progress.TotalXp += xp;
            int newLevel = getAuthoritativeLevel is not null
                ? prevLevel
                : BardProgressionRules.LevelForTotalXp(progress.TotalXp);
            progress.Level = newLevel;
            progress.PeakAudience = Math.Max(progress.PeakAudience, playerCount + npcCount);

            awards.Add(new XpAward(id, xp, prevLevel, newLevel, playerCount, npcCount));

            _active[id] = state with
            {
                PerformerLevel = newLevel,
                LastPlayerListeners = playerCount,
                LastNpcListeners = npcCount,
                LastAwardTick = currentTick
            };
        }

        return new TickOutcome(buffs, awards, finished);
    }

    public string SerializeProgressJson()
    {
        var envelope = new SaveEnvelope
        {
            Version = SaveSchemaVersion,
            Progress = _progress.Values.OrderBy(p => p.CharacterId, StringComparer.Ordinal).ToList()
        };
        return JsonSerializer.Serialize(envelope, s_jsonOptions);
    }

    public void LoadProgressJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;

        List<BardCharacterProgress>? list = null;
        try
        {
            var envelope = JsonSerializer.Deserialize<SaveEnvelope>(json, s_jsonOptions);
            if (envelope is not null && envelope.Progress.Count > 0)
            {
                list = envelope.Progress;
            }
            else
            {
                // Backwards compatibility with unversioned v0 arrays
                list = JsonSerializer.Deserialize<List<BardCharacterProgress>>(json, s_jsonOptions);
            }
        }
        catch (JsonException)
        {
            return;
        }

        if (list is null) return;

        _progress.Clear();
        foreach (var item in list)
        {
            if (string.IsNullOrWhiteSpace(item.CharacterId)) continue;
            item.TotalXp = double.IsFinite(item.TotalXp) && item.TotalXp > 0.0 ? item.TotalXp : 0.0;
            item.TotalPerformancesCompleted = Math.Max(0, item.TotalPerformancesCompleted);
            item.PeakAudience = Math.Max(0, item.PeakAudience);
            item.Level = BardProgressionRules.LevelForTotalXp(item.TotalXp);
            _progress[item.CharacterId] = item;
        }
    }

    /// <summary>
    /// Deterministic 64-bit FNV-1a hash (unlike string.GetHashCode(), stable across processes and platforms).
    /// </summary>
    public static ulong Fnv1a64(string value)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char ch in value)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
