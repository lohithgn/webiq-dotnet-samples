using System.Diagnostics;

namespace FoundryVoiceAgent;

public sealed class PerformanceTrace(bool enabled, ILogger logger)
{
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly string session = Guid.NewGuid().ToString("N");
    public bool Enabled { get; } = enabled;

    public void Mark(string milestone, int turn, double? durationMs = null)
    {
        if (!Enabled || milestone is not ("ready" or "turn_start" or "first_audio" or "response_requested" or
            "response_done" or "search_finished" or "playback_confirmed" or "session_end"))
            return;
        if (durationMs is { } duration && (!double.IsFinite(duration) || duration < 0))
            return;
        logger.LogInformation("Voice timing {Milestone}; session={Session}; turn={Turn}; elapsed_ms={ElapsedMs:F2}; duration_ms={DurationMs:F2}",
            milestone, session, turn, Stopwatch.GetElapsedTime(started).TotalMilliseconds, durationMs);
    }
}
