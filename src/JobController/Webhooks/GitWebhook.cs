using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JobController.Abstractions;
using JobController.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace JobController;

/// <summary>Opt-in HTTP endpoint that lets your git host tell the app to sync right after a push, instead of waiting for the next poll.</summary>
public static class JobControllerWebhookExtensions
{
    private const int MaxBodyBytes = 1024 * 1024;

    /// <summary>
    /// Maps <c>POST {pattern}</c> as a push webhook. It accepts GitHub (<c>X-Hub-Signature-256</c> HMAC of the body) and GitLab
    /// (<c>X-Gitlab-Token</c>) deliveries, authenticated with <c>JobController:Webhook:Secret</c>, and ignores pushes to other branches.
    /// A valid delivery returns <c>202</c> immediately and the sync runs in the background (see <see cref="IJobController.RequestRefresh"/>).
    /// Throws at startup when no secret is configured, so the endpoint can never be exposed unauthenticated by accident.
    /// </summary>
    public static IEndpointConventionBuilder MapJobControllerWebhook(this IEndpointRouteBuilder endpoints, string pattern = "/hooks/git")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var options = endpoints.ServiceProvider.GetRequiredService<IOptions<JobControllerOptions>>().Value;
        if (string.IsNullOrEmpty(options.Webhook.Secret))
        {
            throw new InvalidOperationException(
                "MapJobControllerWebhook requires a secret. Set JobController:Webhook:Secret (environment variable JobController__Webhook__Secret).");
        }

        var secret = Encoding.UTF8.GetBytes(options.Webhook.Secret);
        var branchRef = $"refs/heads/{options.Repository.Branch}";

        return endpoints.MapPost(pattern, async (HttpRequest request, IJobController jobs) =>
        {
            if (request.ContentLength > MaxBodyBytes)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            using var body = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await request.Body.ReadAsync(buffer, request.HttpContext.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (body.Length + read > MaxBodyBytes)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }

                body.Write(buffer, 0, read);
            }

            var payload = body.ToArray();
            if (!IsAuthentic(request, payload, secret))
            {
                return Results.Unauthorized();
            }

            // GitHub sends "ping" when the webhook is created.
            if (request.Headers["X-GitHub-Event"] == "ping")
            {
                return Results.Ok(new { message = "pong" });
            }

            if (PushedRef(payload) is { } pushed && pushed != branchRef)
            {
                return Results.Accepted(value: new { ignored = $"push to {pushed}, tracking {branchRef}" });
            }

            jobs.RequestRefresh();
            return Results.Accepted(value: new { syncRequested = true });
        });
    }

    private static bool IsAuthentic(HttpRequest request, byte[] payload, byte[] secret)
    {
        // GitHub: "sha256=<hex of HMAC-SHA256(secret, body)>"
        if (request.Headers["X-Hub-Signature-256"].ToString() is { Length: > 0 } signature
            && signature.StartsWith("sha256=", StringComparison.Ordinal))
        {
            var expected = Encoding.ASCII.GetBytes("sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(secret, payload)));
            return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(signature.ToLowerInvariant()));
        }

        // GitLab: the secret itself, in a header.
        if (request.Headers["X-Gitlab-Token"].ToString() is { Length: > 0 } token)
        {
            return CryptographicOperations.FixedTimeEquals(secret, Encoding.UTF8.GetBytes(token));
        }

        return false;
    }

    private static string? PushedRef(byte[] payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("ref", out var r) && r.ValueKind == JsonValueKind.String
                    ? r.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null; // not JSON or no ref: treat as "something changed, please sync"
        }
    }
}
