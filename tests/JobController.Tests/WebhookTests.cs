using System.Net;
using System.Security.Cryptography;
using System.Text;
using JobController.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace JobController.Tests;

public sealed class WebhookTests : IAsyncLifetime
{
    private const string Secret = "hook-secret";
    private readonly IJobController _jobs = Substitute.For<IJobController>();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(_jobs);
        builder.Services.Configure<JobController.Options.JobControllerOptions>(o =>
        {
            o.Webhook.Secret = Secret;
            o.Repository.Branch = "main";
        });
        _app = builder.Build();
        _app.MapJobControllerWebhook();
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _http = new HttpClient { BaseAddress = new Uri(address) };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private static string Sign(string body) => "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(body)));

    private Task<HttpResponseMessage> Post(string body, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/hooks/git") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            request.Headers.Add(name, value);
        }

        return _http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GitHubPush_ToTrackedBranch_RequestsRefresh()
    {
        const string body = """{"ref":"refs/heads/main"}""";
        var response = await Post(body, ("X-Hub-Signature-256", Sign(body)));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        _jobs.Received(1).RequestRefresh();
    }

    [Fact]
    public async Task GitLabToken_IsAccepted()
    {
        var response = await Post("""{"ref":"refs/heads/main"}""", ("X-Gitlab-Token", Secret));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        _jobs.Received(1).RequestRefresh();
    }

    [Fact]
    public async Task BadSignature_OrMissingAuth_IsRejected()
    {
        const string body = """{"ref":"refs/heads/main"}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(body, ("X-Hub-Signature-256", "sha256=deadbeef"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(body, ("X-Gitlab-Token", "wrong"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(body)).StatusCode);
        _jobs.DidNotReceive().RequestRefresh();
    }

    [Fact]
    public async Task PushToOtherBranch_IsIgnored_AndPingIsAnswered()
    {
        const string other = """{"ref":"refs/heads/feature"}""";
        Assert.Equal(HttpStatusCode.Accepted, (await Post(other, ("X-Hub-Signature-256", Sign(other)))).StatusCode);
        _jobs.DidNotReceive().RequestRefresh();

        const string ping = """{"zen":"hi"}""";
        Assert.Equal(HttpStatusCode.OK, (await Post(ping, ("X-Hub-Signature-256", Sign(ping)), ("X-GitHub-Event", "ping"))).StatusCode);
        _jobs.DidNotReceive().RequestRefresh();
    }

    [Fact]
    public async Task Mapping_WithoutSecret_ThrowsAtStartup()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.Configure<JobController.Options.JobControllerOptions>(_ => { });
        await using var app = builder.Build();

        Assert.Throws<InvalidOperationException>(() => app.MapJobControllerWebhook());
    }
}
