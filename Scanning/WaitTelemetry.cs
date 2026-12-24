using System.Text;

namespace ZZZManager.Scanning;

/// <summary>One observed wait: the action label, how long it took, how many probes it used and
/// whether it hit its timeout.</summary>
public sealed record WaitTiming(string Action, long ElapsedMs, int Polls, bool TimedOut, DateTimeOffset RecordedAt);

/// <summary>
/// Thread-safe ring buffer of observed wait latencies. Event-driven waits record every action so
/// the latency distribution (and any timeout) can be validated from the logs and from failure
/// diagnostics, catching regressions when the game UI changes. Recording never throws.
/// </summary>
public sealed class WaitTelemetry
{
    public const int MaxEntries = 200;

    private readonly object _gate = new();
    private readonly Queue<WaitTiming> _entries = new();

    /// <summary>Optional log sink; called once per recorded wait with a one-line summary.</summary>
    public Action<string>? Log { get; set; }

    public WaitTiming Record(string action, long elapsedMs, int polls, bool timedOut)
    {
        var timing = new WaitTiming(
            string.IsNullOrWhiteSpace(action) ? "unknown" : action,
            Math.Max(0, elapsedMs),
            Math.Max(0, polls),
            timedOut,
            DateTimeOffset.Now);
        lock (_gate)
        {
            _entries.Enqueue(timing);
            while (_entries.Count > MaxEntries)
            {
                _entries.Dequeue();
            }
        }

        try
        {
            Log?.Invoke(Format(timing));
        }
        catch
        {
        }

        return timing;
    }

    public WaitTiming[] Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    public static string Format(WaitTiming timing)
    {
        var builder = new StringBuilder();
        builder.Append("wait ").Append(timing.Action)
            .Append(": observed ").Append(timing.ElapsedMs).Append(" ms in ")
            .Append(timing.Polls).Append(" poll(s)");
        if (timing.TimedOut)
        {
            builder.Append(" (timeout)");
        }

        return builder.ToString();
    }
}
