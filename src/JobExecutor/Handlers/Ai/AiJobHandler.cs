using System.Globalization;
using System.Text.Json;
using JobController.Contracts.Jobs;
using JobExecutor.Configuration;
using JobExecutor.Execution;

namespace JobExecutor.Handlers.Ai;

/// <summary>
/// Clones the repository once and runs every prompt with the OpenCode CLI (<c>--format json</c>), each in its own git worktree
/// so prompts cannot influence one another. A prompt whose try fails, times out or returns invalid JSON is retried. The
/// prompts define the JSON schema of their answers.
/// </summary>
public sealed class AiJobHandler(ILogger<AiJobHandler> logger) : IJobHandler
{
    public JobKind Kind => JobKind.Ai;

    public async Task<JobOutcome> RunAsync(JobContext ctx, CancellationToken ct)
    {
        var ai = ctx.Job.Ai ?? throw new InvalidOperationException("AI job has no prompts.");
        var prompts = ai.AllPrompts().ToList();
        if (prompts.Count == 0)
        {
            return new JobOutcome(JobState.Failed, Error: "AI job has no prompts.");
        }

        var repoDir = Path.Combine(ctx.Workspace, "repo");
        await GitWorkspace.CloneAsync(ctx, repoDir, ct);

        var settings = new Settings(
            Math.Max(1, ai.MaxAttempts ?? ctx.Options.Ai.MaxAttempts),
            TimeSpan.FromSeconds(Math.Max(0, ctx.Options.Ai.RetryDelaySeconds)),
            TimeoutPolicy.Resolve(ctx.Options, ai.PromptTimeoutSeconds ?? ctx.Options.Ai.PromptTimeoutSeconds, null, null));
        var parallel = Math.Clamp(ai.MaxParallelPrompts ?? ctx.Options.Ai.MaxParallelPrompts, 1, prompts.Count);
        ctx.Log($"{prompts.Count} prompt(s), up to {settings.MaxAttempts} attempt(s) each, {parallel} at a time, {settings.PromptTimeout.TotalSeconds:0}s per attempt");

        var results = new PromptResult[prompts.Count];
        var worktreeLock = new SemaphoreSlim(1, 1);
        using var slots = new SemaphoreSlim(parallel);
        await Task.WhenAll(prompts.Select(async (prompt, index) =>
        {
            await slots.WaitAsync(ct);
            try
            {
                var name = string.IsNullOrWhiteSpace(prompt.Name) ? $"prompt-{index + 1}" : prompt.Name!;
                results[index] = await RunPromptAsync(ctx, ai, prompt, name, index, prompts.Count, repoDir, settings, worktreeLock, ct);
            }
            finally
            {
                slots.Release();
            }
        }));

        var failed = results.Count(r => !r.Succeeded);
        var only = results.Length == 1 ? results[0] : null;
        var result = new JobResult
        {
            Responses = [.. results],
            ExitCode = only?.ExitCode,
            Output = only?.Output,
            Json = only?.Json,
            Diff = only?.Diff,
        };
        return failed == 0
            ? new JobOutcome(JobState.Succeeded, result)
            : new JobOutcome(JobState.Failed, result, results.Length == 1 ? results[0].Error : $"{failed} of {results.Length} prompts failed.");
    }

    private sealed record Settings(int MaxAttempts, TimeSpan RetryDelay, TimeSpan PromptTimeout);

    private async Task<PromptResult> RunPromptAsync(
        JobContext ctx, AiSpec ai, AiPrompt prompt, string name, int index, int count, string repoDir, Settings settings, SemaphoreSlim worktreeLock, CancellationToken ct)
    {
        string? rendered = null;
        string Tag(int attempt) => $"[{name}#{attempt}] ";
        PromptResult Failure(int attempts, string? output, int? exitCode, string error) => new()
        {
            Name = name,
            Prompt = prompt.Prompt,
            RenderedPrompt = rendered,
            Succeeded = false,
            Attempts = attempts,
            ExitCode = exitCode,
            Output = output,
            Error = ctx.Redactor.Redact(error),
        };

        // Each prompt works in its own checkout of the same commit (cheap: git worktrees share the object store).
        var dir = Path.Combine(ctx.Workspace, $"prompt-{index + 1}");
        var gitEnv = ctx.BuildEnv();
        await worktreeLock.WaitAsync(ct);
        try
        {
            var add = await ctx.RunProcessAsync(ctx.Options.GitPath, ["worktree", "add", "--detach", "-q", dir, "HEAD"], repoDir, gitEnv, ct, logStdout: false);
            if (add.ExitCode != 0)
            {
                logger.LogWarning("Job {JobId}: git worktree add failed for prompt {Prompt} (exit code {ExitCode}).", ctx.JobId, name, add.ExitCode);
                return Failure(0, null, add.ExitCode, "Could not create a worktree for the prompt.");
            }
        }
        finally
        {
            worktreeLock.Release();
        }

        var env = ctx.BuildEnv();
        var modelArg = prompt.Model ?? ai.Model;
        var liteLlm = ctx.Options.LiteLlm;
        if (!string.IsNullOrWhiteSpace(liteLlm.Url))
        {
            // Route everything through LiteLLM: define it as an OpenCode provider and select the model under it.
            var modelId = StripPrefix(string.IsNullOrWhiteSpace(modelArg) ? liteLlm.DefaultModel : modelArg);
            if (string.IsNullOrEmpty(modelId))
            {
                return Failure(0, null, null, "No model: set Ai.Model or Executor:LiteLlm:DefaultModel.");
            }

            modelArg = "litellm/" + modelId;
            env["LITELLM_API_KEY"] = liteLlm.ApiKey;
            if (!ctx.Job.Env.ContainsKey("OPENCODE_CONFIG_CONTENT"))
            {
                env["OPENCODE_CONFIG_CONTENT"] = LiteLlmConfig(liteLlm.Url, modelId);
            }
        }

        var agent = prompt.Agent ?? ai.Agent;
        string? lastError = null;
        string? lastOutput = null;
        int? lastExit = null;
        var badJson = false;
        for (var attempt = 1; attempt <= settings.MaxAttempts; attempt++)
        {
            if (attempt > 1)
            {
                ctx.Log($"{Tag(attempt)}retrying after: {lastError}");
                logger.LogInformation("Job {JobId}: retrying prompt {Prompt} (attempt {Attempt}/{Max}) after: {Error}", ctx.JobId, name, attempt, settings.MaxAttempts, lastError);
                await Task.Delay(settings.RetryDelay * (attempt - 1), ct);
                // Start every try from the pristine checkout.
                await ctx.RunProcessAsync(ctx.Options.GitPath, ["reset", "--hard", "-q"], dir, env, ct, logStdout: false);
                await ctx.RunProcessAsync(ctx.Options.GitPath, ["clean", "-fdq"], dir, env, ct, logStdout: false);
            }

            // {{variables}} are substituted on every try, so {{prompt_attempt}} and {{now}} are current.
            var text = ctx.Render(prompt.Prompt, new Dictionary<string, string>
            {
                ["prompt_name"] = name,
                ["prompt_index"] = (index + 1).ToString(CultureInfo.InvariantCulture),
                ["prompt_count"] = count.ToString(CultureInfo.InvariantCulture),
                ["prompt_attempt"] = attempt.ToString(CultureInfo.InvariantCulture),
                ["model"] = modelArg ?? "default",
            });
            rendered = text == prompt.Prompt ? null : text;
            if (badJson)
            {
                text += "\n\nYour previous reply was not a valid JSON document. Reply with only one valid JSON document: no prose, no code fences.";
            }

            var args = new List<string> { "run", "--format", "json" };
            if (!string.IsNullOrWhiteSpace(modelArg))
            {
                args.AddRange(["--model", modelArg]);
            }

            if (!string.IsNullOrWhiteSpace(agent))
            {
                args.AddRange(["--agent", agent]);
            }

            args.Add(text);

            var events = new OpenCodeEvents(ctx, Tag(attempt));
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(settings.PromptTimeout);
            ProcessResult run;
            try
            {
                ctx.Log($"{Tag(attempt)}running OpenCode");
                run = await ctx.RunProcessAsync(ctx.Options.OpenCodePath, args, dir, env, attemptCts.Token, onStdout: events.Handle);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Job {JobId}: prompt {Prompt} attempt {Attempt} timed out after {Timeout}s.", ctx.JobId, name, attempt, settings.PromptTimeout.TotalSeconds);
                lastError = $"Timed out after {settings.PromptTimeout.TotalSeconds:0}s.";
                lastOutput = ctx.Redactor.Redact(events.FinalText).Trim();
                lastExit = null;
                badJson = false;
                continue;
            }
            catch (InvalidOperationException ex)
            {
                logger.LogError(ex, "Job {JobId}: cannot run OpenCode; not retrying.", ctx.JobId);
                return Failure(attempt, null, null, ex.Message); // e.g. opencode is not installed: retrying cannot help
            }

            lastExit = run.ExitCode;
            lastOutput = ctx.Redactor.Redact(events.FinalText).Trim();
            badJson = false;
            if (run.ExitCode != 0)
            {
                lastError = events.Error ?? $"OpenCode exited with code {run.ExitCode}.";
            }
            else if (lastOutput.Length == 0)
            {
                lastError = events.Error ?? "OpenCode produced no response.";
            }
            else if (!JsonResponse.TryParse(lastOutput, out var json))
            {
                lastError = "The response is not valid JSON.";
                badJson = true;
            }
            else
            {
                // Include new files in the diff without staging their content.
                await ctx.RunProcessAsync(ctx.Options.GitPath, ["add", "-N", "."], dir, env, ct, logStdout: false);
                var diff = await ctx.RunProcessAsync(ctx.Options.GitPath, ["diff", "--no-color"], dir, env, ct, logStdout: false);
                return new PromptResult
                {
                    Name = name,
                    Prompt = prompt.Prompt,
                    RenderedPrompt = rendered,
                    Succeeded = true,
                    Attempts = attempt,
                    ExitCode = run.ExitCode,
                    Output = lastOutput,
                    Json = json,
                    Diff = diff.ExitCode == 0 && diff.Stdout.Length > 0 ? ctx.Redactor.Redact(diff.Stdout) : null,
                };
            }
        }

        ctx.Log($"{Tag(settings.MaxAttempts)}giving up: {lastError}");
        logger.LogWarning("Job {JobId}: prompt {Prompt} failed after {Attempts} attempt(s): {Error}", ctx.JobId, name, settings.MaxAttempts, lastError);
        return Failure(settings.MaxAttempts, lastOutput, lastExit, lastError ?? "Failed.");
    }

    private static string? StripPrefix(string? model) =>
        model is not null && model.StartsWith("litellm/", StringComparison.OrdinalIgnoreCase) ? model["litellm/".Length..] : model;

    /// <summary>OpenCode config declaring LiteLLM as an OpenAI-compatible provider. The key is referenced by env var, never embedded.</summary>
    internal static string LiteLlmConfig(string url, string modelId)
    {
        var baseUrl = url.TrimEnd('/');
        if (!baseUrl.EndsWith("/v1", StringComparison.Ordinal))
        {
            baseUrl += "/v1";
        }

        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["$schema"] = "https://opencode.ai/config.json",
            ["provider"] = new Dictionary<string, object>
            {
                ["litellm"] = new Dictionary<string, object>
                {
                    ["npm"] = "@ai-sdk/openai-compatible",
                    ["name"] = "LiteLLM",
                    ["options"] = new Dictionary<string, object> { ["baseURL"] = baseUrl, ["apiKey"] = "{env:LITELLM_API_KEY}" },
                    ["models"] = new Dictionary<string, object> { [modelId] = new Dictionary<string, object> { ["name"] = modelId } },
                },
            },
        });
    }
}
