using JobController.Abstractions;
using JobController.Contracts.Jobs;
using JobController.Contracts.Protocol;
using JobController.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace JobController;

public static class JobControllerEndpoints
{
    /// <summary>
    /// Maps the endpoints job executors call: <c>POST register</c>, <c>POST poll</c> and <c>POST jobs/{id}/update</c>.
    /// Executors authenticate with the registration token and then a per-executor bearer token, so these routes need no host authorization.
    /// </summary>
    public static RouteGroupBuilder MapJobControllerExecutorEndpoints(this IEndpointRouteBuilder app, string prefix = "/executor-api")
    {
        var group = app.MapGroup(prefix);

        group.MapPost("/register", async (RegisterRequest request, JobControllerService controller, CancellationToken ct) =>
            await controller.RegisterAsync(request, ct) is { } response
                ? Results.Ok(response)
                : Results.Unauthorized());

        group.MapPost("/poll", async (HttpRequest http, PollRequest request, JobControllerService controller, CancellationToken ct) =>
        {
            try
            {
                return BearerToken(http) is { } token && await controller.PollAsync(token, request, ct) is { } response
                    ? Results.Ok(response)
                    : Results.Unauthorized();
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }
        });

        group.MapPost("/jobs/{id:guid}/update", async (Guid id, HttpRequest http, JobUpdate update, JobControllerService controller, CancellationToken ct) =>
        {
            if (BearerToken(http) is not { } token)
            {
                return Results.Unauthorized();
            }

            return await controller.UpdateJobAsync(token, id, update, ct) switch
            {
                UpdateOutcome.Ok => Results.NoContent(),
                UpdateOutcome.NotFound => Results.NotFound(),
                UpdateOutcome.Conflict => Results.Conflict(),
                _ => Results.Unauthorized(),
            };
        });

        return group;
    }

    /// <summary>
    /// Maps a management API over <see cref="IJobController"/> (submit, inspect, cancel, executor status).
    /// It performs no authentication; call <c>RequireAuthorization()</c> on the returned group.
    /// </summary>
    public static RouteGroupBuilder MapJobControllerApi(this IEndpointRouteBuilder app, string prefix = "/api")
    {
        var group = app.MapGroup(prefix);

        group.MapPost("/jobs", async (JobSubmission submission, IJobController jobs, CancellationToken ct) =>
        {
            try
            {
                var job = await jobs.SubmitAsync(submission, ct);
                return Results.Created($"{prefix}/jobs/{job.Id}", job);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapGet("/jobs", async (JobState? state, string? tag, Guid? executorId, IJobController jobs, CancellationToken ct) =>
            Results.Ok(await jobs.ListJobsAsync(new JobFilter { State = state, Tag = tag, ExecutorId = executorId }, ct)));

        group.MapGet("/jobs/{id:guid}", async (Guid id, IJobController jobs, CancellationToken ct) =>
            await jobs.GetJobAsync(id, ct) is { } job ? Results.Ok(job) : Results.NotFound());

        group.MapGet("/jobs/{id:guid}/logs", async (Guid id, int? offset, IJobController jobs, CancellationToken ct) =>
            await jobs.GetLogsAsync(id, offset ?? 0, ct) is { } page ? Results.Ok(page) : Results.NotFound());

        group.MapPost("/jobs/{id:guid}/cancel", async (Guid id, IJobController jobs, CancellationToken ct) =>
            await jobs.CancelAsync(id, ct) ? Results.Accepted() : Results.NotFound());

        group.MapGet("/executors", async (IJobController jobs, CancellationToken ct) =>
            Results.Ok(await jobs.GetExecutorsAsync(ct)));

        group.MapGet("/executors/{id:guid}", async (Guid id, IJobController jobs, CancellationToken ct) =>
            await jobs.GetExecutorAsync(id, ct) is { } executor ? Results.Ok(executor) : Results.NotFound());

        return group;
    }

    private static string? BearerToken(HttpRequest http)
    {
        var header = http.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }
}
