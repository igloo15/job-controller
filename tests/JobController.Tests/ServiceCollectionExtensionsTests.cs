using JobController.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace JobController.Tests;

public class ServiceCollectionExtensionsTests
{
    [Fact]
    public void AddJobController_RegistersApiAndExecutors()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddJobController(o => o.Repository.Url = "https://example.com/tasks.git");
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IJobController>());
        Assert.Equal(5, provider.GetServices<IScriptExecutor>().Count());
    }

    [Fact]
    public void AddJobController_MissingUrl_FailsValidation()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddJobController(_ => { });
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<Options.JobControllerOptions>>().Value);
    }
}
