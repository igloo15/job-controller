using Microsoft.Extensions.Logging;

namespace JobController.Models;

/// <summary>One line a script logged during a run.</summary>
/// <param name="Time">When the line was written.</param>
/// <param name="Level">Severity.</param>
/// <param name="Message">The text, with secret values masked.</param>
/// <param name="Attempt">The attempt (1-based) that wrote it.</param>
public sealed record RunLogEntry(DateTimeOffset Time, LogLevel Level, string Message, int Attempt);
