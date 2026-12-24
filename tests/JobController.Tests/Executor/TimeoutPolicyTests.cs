using JobExecutor.Configuration;
using Microsoft.Extensions.Configuration;

namespace JobController.Tests.Executor;

public class TimeoutPolicyTests
{
    private static ExecutorOptions Options() => new() { DefaultTimeoutSeconds = 100, RuntimeTimeoutSeconds = { ["python"] = 50, ["ai"] = 500 } };

    [Fact]
    public void Most_specific_setting_wins()
    {
        var o = Options();
        Assert.Equal(TimeSpan.FromSeconds(10), TimeoutPolicy.Resolve(o, 10, 20, "python"));
        Assert.Equal(TimeSpan.FromSeconds(20), TimeoutPolicy.Resolve(o, null, 20, "python"));
        Assert.Equal(TimeSpan.FromSeconds(50), TimeoutPolicy.Resolve(o, null, null, "PYTHON"));
        Assert.Equal(TimeSpan.FromSeconds(100), TimeoutPolicy.Resolve(o, null, null, "bash"));
        Assert.Equal(TimeSpan.FromSeconds(100), TimeoutPolicy.Resolve(o, null, null, null));
    }

    [Fact]
    public void Max_timeout_is_a_hard_ceiling()
    {
        var o = Options();
        o.MaxTimeoutSeconds = 30;
        Assert.Equal(TimeSpan.FromSeconds(30), TimeoutPolicy.Resolve(o, 3600, null, null));
        Assert.Equal(TimeSpan.FromSeconds(30), TimeoutPolicy.Resolve(o, null, null, "ai"));
        Assert.Equal(TimeSpan.FromSeconds(10), TimeoutPolicy.Resolve(o, 10, null, null));
    }

    [Fact]
    public void Runtime_timeouts_bind_from_configuration()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Executor:RuntimeTimeoutSeconds:node"] = "42" })
            .Build();
        var o = new ExecutorOptions();
        config.GetSection("Executor").Bind(o);
        Assert.Equal(TimeSpan.FromSeconds(42), TimeoutPolicy.Resolve(o, null, null, "Node"));
    }
}
