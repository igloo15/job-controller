namespace JobExecutor.Configuration;

public sealed class LiteLlmOptions
{
    /// <summary>Address of the LiteLLM service, e.g. <c>http://litellm:4000</c> (<c>/v1</c> is added if missing).</summary>
    public string Url { get; set; } = "";

    /// <summary>LiteLLM API key. Only ever given to the OpenCode process (as <c>LITELLM_API_KEY</c>); redacted from logs.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>Model (a LiteLLM model name) for AI jobs that do not specify one.</summary>
    public string? DefaultModel { get; set; }
}
