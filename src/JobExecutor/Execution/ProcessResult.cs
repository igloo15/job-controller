namespace JobExecutor.Execution;

public sealed record ProcessResult(int ExitCode, string Stdout);
