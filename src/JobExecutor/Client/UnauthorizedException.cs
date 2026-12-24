namespace JobExecutor.Client;

/// <summary>The controller rejected the executor's token; it must register again.</summary>
public sealed class UnauthorizedException : Exception;
