using JobController.Abstractions;
using JobController.Models;
using Microsoft.Extensions.Logging;

namespace JobController.Execution;

/// <summary>Collects the log lines of one run, bounded so a chatty script cannot exhaust memory. Keeps the most recent lines.</summary>
internal sealed class RunLogBuffer(int capacity, TimeProvider time) : IScriptLogSink
{
    private const int MaxMessageLength = 8000;

    private readonly Lock _gate = new();
    private readonly Queue<RunLogEntry> _entries = new();
    private int _dropped;

    /// <summary>Stamped on new entries; the runner updates it at the start of each attempt.</summary>
    public int Attempt { get; set; } = 1;

    public void Write(LogLevel level, string message)
    {
        if (message.Length > MaxMessageLength)
        {
            message = string.Concat(message.AsSpan(0, MaxMessageLength), "… (truncated)");
        }

        lock (_gate)
        {
            if (capacity > 0 && _entries.Count >= capacity)
            {
                _entries.Dequeue();
                _dropped++;
            }

            _entries.Enqueue(new RunLogEntry(time.GetUtcNow(), level, message, Attempt));
        }
    }

    public IReadOnlyList<RunLogEntry> Snapshot()
    {
        lock (_gate)
        {
            var list = new List<RunLogEntry>(_entries.Count + 1);
            if (_dropped > 0 && _entries.Count > 0)
            {
                var first = _entries.Peek();
                list.Add(new RunLogEntry(first.Time, LogLevel.Warning, $"… {_dropped} earlier log line(s) dropped (limit {capacity})", first.Attempt));
            }

            list.AddRange(_entries);
            return list;
        }
    }
}
