using TheBardsGallery.Core.Models;

namespace TheBardsGallery.Core.Audio;

/// <summary>
/// Deterministic tick-based song scheduler so every multiplayer client triggers notes
/// at the same point in the song relative to <see cref="PerformanceState.StartTick"/>.
/// </summary>
public static class PerformanceScheduler
{
    public const double DefaultTicksPerSecond = 15.0; // Matches MeitouClient dedicated server 15 Hz cadence

    public static double ElapsedSongMs(
        long startTick,
        long currentTick,
        double songDurationMs,
        bool isLooping,
        double ticksPerSecond = DefaultTicksPerSecond)
    {
        if (currentTick <= startTick || ticksPerSecond <= 0.0) return 0.0;
        double elapsed = ((currentTick - startTick) / ticksPerSecond) * 1000.0;
        if (songDurationMs <= 0.0) return elapsed;
        if (isLooping) return elapsed % songDurationMs;
        return Math.Min(elapsed, songDurationMs);
    }

    public static bool IsFinished(
        long startTick,
        long currentTick,
        double songDurationSeconds,
        bool isLooping,
        double ticksPerSecond = DefaultTicksPerSecond)
    {
        if (isLooping || songDurationSeconds <= 0.0 || ticksPerSecond <= 0.0) return false;
        double elapsedSeconds = (currentTick - startTick) / ticksPerSecond;
        return elapsedSeconds >= songDurationSeconds;
    }

    /// <summary>
    /// Collects notes whose start time falls inside (windowStartMs, windowEndMs],
    /// handling loop wrap-around cleanly — including stalls spanning an entire song cycle.
    /// </summary>
    public static List<NoteEvent> CollectDueNotes(
        IReadOnlyList<NoteEvent> notes,
        double windowStartMs,
        double windowEndMs,
        double songDurationMs,
        bool isLooping)
    {
        var due = new List<NoteEvent>();
        if (notes.Count == 0 || windowEndMs <= windowStartMs) return due;

        if (!isLooping || songDurationMs <= 0.0)
        {
            CollectInRange(notes, windowStartMs, windowEndMs, due);
            return due;
        }

        // A stall longer than or equal to a full song duration triggers the entire cycle once (no chord burst duplication).
        if (windowEndMs - windowStartMs >= songDurationMs)
        {
            CollectInRange(notes, -0.0001, songDurationMs, due);
            return due;
        }

        double startMod = windowStartMs % songDurationMs;
        double endMod = windowEndMs % songDurationMs;
        if (endMod >= startMod)
        {
            CollectInRange(notes, startMod, endMod, due);
        }
        else
        {
            CollectInRange(notes, startMod, songDurationMs, due);
            CollectInRange(notes, -0.0001, endMod, due);
        }

        return due;
    }

    /// <summary>
    /// Applies deterministic pitch slip if level is low (for comedic early-level cornet playing).
    /// </summary>
    public static int ApplyDetune(int midiPitch, double detuneChance, uint hashSeed)
    {
        if (detuneChance <= 0.0) return midiPitch;
        double roll = (hashSeed & 0xFFFF) / 65536.0;
        if (roll >= detuneChance) return midiPitch;
        int shift = (hashSeed & 0x10000) == 0 ? -1 : 1;
        return Math.Clamp(midiPitch + shift, 0, 127);
    }

    private static void CollectInRange(IReadOnlyList<NoteEvent> notes, double fromMs, double toMs, List<NoteEvent> output)
    {
        for (int i = 0; i < notes.Count; i++)
        {
            var note = notes[i];
            if (note.TimeMs > fromMs && note.TimeMs <= toMs) output.Add(note);
        }
    }
}
