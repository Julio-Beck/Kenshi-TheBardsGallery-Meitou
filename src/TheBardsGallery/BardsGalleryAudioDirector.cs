using System.Numerics;
using Meitou.Modding;
using Meitou.Simulation;
using TheBardsGallery.Core.Audio;
using TheBardsGallery.Core.Catalog;
using TheBardsGallery.Core.Models;
using TheBardsGallery.Core.Progression;
using TheBardsGallery.Core.Simulation;

namespace TheBardsGallery;

/// <summary>
/// Client-side frame audio director:
/// - Tracks playback cursor by (PerformerId, SongId, StartTick) to avoid song-switch chord bursts
/// - Uses deterministic FNV-1a hash + replicated PerformerLevel for detune
/// - Caches available .wav sample paths once (zero File.Exists calls per note on frame thread)
/// - Collision-proof custom MIDI IDs via short FNV-1a suffix
/// - Tracks SoundHandles and fades them out when a performance stops
/// </summary>
public sealed class BardsGalleryAudioDirector
{
    private readonly record struct PlaybackCursor(string PerformerId, string SongId, long StartTick, double LastElapsedMs);

    private readonly ModContext _context;
    private readonly BardsGallerySettings _settings;
    private readonly Dictionary<string, IReadOnlyList<NoteEvent>> _midiCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _samplePathCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PlaybackCursor> _cursors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<SoundHandle>> _activeHandles = new(StringComparer.Ordinal);
    private readonly List<SongDefinition> _customSongs = [];

    public IReadOnlyList<SongDefinition> CustomSongs => _customSongs;

    public BardsGalleryAudioDirector(ModContext context, BardsGallerySettings settings)
    {
        _context = context;
        _settings = settings;
    }

    public void ScanCustomSongs()
    {
        _customSongs.Clear();
        _samplePathCache.Clear();

        string customDir = Path.Combine(_context.Folder, "songs", "custom");
        if (!Directory.Exists(customDir)) return;

        foreach (string file in Directory.EnumerateFiles(customDir, "*.mid", SearchOption.TopDirectoryOnly)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string fileName = Path.GetFileNameWithoutExtension(file);
                string relPath = Path.Combine("songs", "custom", Path.GetFileName(file)).Replace('\\', '/');
                string id = BuildCollisionProofId(fileName, relPath);
                byte[] bytes = File.ReadAllBytes(file);
                var notes = SimpleMidiParser.Parse(bytes);
                double durationSec = notes.Count == 0
                    ? 10.0
                    : Math.Max(1.0, (notes[^1].TimeMs + notes[^1].DurationMs) / 1000.0);

                _midiCache[id] = notes;
                _customSongs.Add(new SongDefinition(
                    Id: id,
                    Title: fileName,
                    RequiredLevel: 1,
                    DurationSeconds: durationSec,
                    DifficultyMultiplier: 1.0,
                    IsLoopable: true,
                    SupportedInstrumentIds: [],
                    RelativeMidiPath: relPath,
                    IsUserCustom: true));
            }
            catch (Exception ex)
            {
                _context.LogError($"[{BardCatalog.ModId}] Failed to load custom MIDI '{file}': {ex.Message}");
            }
        }
    }

    public void UpdateFrame(ActivePerformancesExtra? extra)
    {
        if (extra is null || extra.Performances.Count == 0)
        {
            StopAllHandles(fadeSeconds: 0.25f);
            _cursors.Clear();
            return;
        }

        float volume = Math.Clamp(_settings.MasterVolume, 0f, 4f);
        var activeIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var perf in extra.Performances)
        {
            activeIds.Add(perf.PerformerId);

            if (volume <= 0.001f) continue;

            var inst = BardCatalog.FindInstrument(perf.InstrumentId);
            var song = FindSong(perf.SongId);
            if (inst is null || song is null) continue;
            if (song.IsUserCustom && !_settings.EnableCustomSongs) continue;

            double durationMs = Math.Max(100.0, song.DurationSeconds * 1000.0);
            double currentMs = PerformanceScheduler.ElapsedSongMs(
                perf.StartTick,
                extra.ServerTick,
                durationMs,
                perf.IsLooping);

            // Reset cursor cleanly on first sight, song switch, or restart (prevents chord bursts!)
            if (!_cursors.TryGetValue(perf.PerformerId, out var prev) ||
                !string.Equals(prev.SongId, perf.SongId, StringComparison.Ordinal) ||
                prev.StartTick != perf.StartTick)
            {
                StopHandlesFor(perf.PerformerId, fadeSeconds: 0.15f);
                _cursors[perf.PerformerId] = new PlaybackCursor(perf.PerformerId, perf.SongId, perf.StartTick, currentMs);
                continue;
            }

            if (Math.Abs(currentMs - prev.LastElapsedMs) < 0.5) continue;

            var notes = GetOrLoadNotes(song);
            if (notes is null || notes.Count == 0)
            {
                _cursors[perf.PerformerId] = prev with { LastElapsedMs = currentMs };
                continue;
            }

            double windowEnd = currentMs < prev.LastElapsedMs && perf.IsLooping
                ? prev.LastElapsedMs + (durationMs - prev.LastElapsedMs) + currentMs
                : currentMs;
            var due = PerformanceScheduler.CollectDueNotes(notes, prev.LastElapsedMs, windowEnd, durationMs, perf.IsLooping);
            var pos = new Vector3(perf.PosX, perf.PosY, perf.PosZ);

            foreach (var note in due)
            {
                int pitch = note.MidiPitch;
                if (_settings.EnableDetuneAtLowLevel)
                {
                    ulong performerHash = BardSimulationEngine.Fnv1a64(perf.PerformerId);
                    uint seed = unchecked((uint)(extra.ServerTick * 2654435761u) ^ (uint)pitch ^ (uint)performerHash);
                    double chance = BardProgressionRules.DetuneChance(perf.PerformerLevel, inst.RequiredLevel);
                    pitch = PerformanceScheduler.ApplyDetune(pitch, chance, seed);
                }

                string? samplePath = ResolveNoteSamplePathCached(inst, pitch);
                if (samplePath is null) continue;

                float noteVol = Math.Clamp(volume * (note.Velocity / 127f), 0f, 4f);
                if (_context.PostSound(samplePath, EffectAnchor.At(pos), out var handle, noteVol) && handle.Queued)
                {
                    TrackHandle(perf.PerformerId, handle);
                }
            }

            _cursors[perf.PerformerId] = prev with { LastElapsedMs = currentMs };
        }

        // Stop handles & clear cursors for performers who finished or stopped
        foreach (string key in _cursors.Keys.Where(k => !activeIds.Contains(k)).ToList())
        {
            StopHandlesFor(key, fadeSeconds: 0.25f);
            _cursors.Remove(key);
        }
    }

    private void TrackHandle(string performerId, SoundHandle handle)
    {
        if (!_activeHandles.TryGetValue(performerId, out var list))
        {
            list = [];
            _activeHandles[performerId] = list;
        }
        list.RemoveAll(h => h.Stopped);
        list.Add(handle);
    }

    private void StopHandlesFor(string performerId, float fadeSeconds)
    {
        if (!_activeHandles.Remove(performerId, out var list)) return;
        foreach (var handle in list) handle.Stop(fadeSeconds);
    }

    private void StopAllHandles(float fadeSeconds)
    {
        foreach (var list in _activeHandles.Values)
        {
            foreach (var handle in list) handle.Stop(fadeSeconds);
        }
        _activeHandles.Clear();
    }

    private SongDefinition? FindSong(string songId)
    {
        var builtIn = BardCatalog.FindSong(songId);
        if (builtIn is not null) return builtIn;
        return _customSongs.FirstOrDefault(s => string.Equals(s.Id, songId, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyList<NoteEvent>? GetOrLoadNotes(SongDefinition song)
    {
        if (_midiCache.TryGetValue(song.Id, out var cached)) return cached;
        if (string.IsNullOrWhiteSpace(song.RelativeMidiPath)) return null;

        string fullPath = Path.Combine(_context.Folder, song.RelativeMidiPath);
        if (!File.Exists(fullPath))
        {
            _midiCache[song.Id] = [];
            return [];
        }

        try
        {
            var notes = SimpleMidiParser.Parse(File.ReadAllBytes(fullPath));
            _midiCache[song.Id] = notes;
            return notes;
        }
        catch (Exception ex)
        {
            _context.LogError($"[{BardCatalog.ModId}] Failed to parse MIDI '{song.RelativeMidiPath}': {ex.Message}");
            _midiCache[song.Id] = [];
            return [];
        }
    }

    private string? ResolveNoteSamplePathCached(InstrumentDefinition inst, int midiPitch)
    {
        string cacheKey = $"{inst.Id}:{midiPitch}";
        if (_samplePathCache.TryGetValue(cacheKey, out string? cached)) return cached;

        string noteName = MidiPitchToNoteName(midiPitch);
        string relative = Path.Combine(inst.SampleFolder, $"{noteName}.wav").Replace('\\', '/');
        string? resolved = File.Exists(Path.Combine(_context.Folder, relative)) ? relative : null;

        if (resolved is null)
        {
            string fallback = Path.Combine(inst.SampleFolder, "default.wav").Replace('\\', '/');
            if (File.Exists(Path.Combine(_context.Folder, fallback))) resolved = fallback;
        }

        _samplePathCache[cacheKey] = resolved;
        return resolved;
    }

    private static string MidiPitchToNoteName(int pitch)
    {
        ReadOnlySpan<string> names = ["C", "Cs", "D", "Ds", "E", "F", "Fs", "G", "Gs", "A", "As", "B"];
        int octave = (pitch / 12) - 1;
        return $"{names[pitch % 12]}{octave}";
    }

    private static string BuildCollisionProofId(string rawName, string fullRelativePath)
    {
        Span<char> buffer = stackalloc char[Math.Min(rawName.Length, 28)];
        int len = 0;
        foreach (char ch in rawName)
        {
            if (len >= buffer.Length) break;
            buffer[len++] = char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '_';
        }
        string slug = len == 0 ? "song" : new string(buffer[..len]);
        uint hash = unchecked((uint)BardSimulationEngine.Fnv1a64(fullRelativePath));
        return $"custom_{slug}_{hash:x8}";
    }
}
