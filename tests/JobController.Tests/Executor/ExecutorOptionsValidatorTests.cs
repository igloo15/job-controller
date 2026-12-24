using JobExecutor.Configuration;

namespace JobController.Tests.Executor;

public class ExecutorOptionsValidatorTests
{
    private static readonly ExecutorOptionsValidator Validator = new();

    private static ExecutorOptions Valid() => new() { ControllerUrl = "http://controller:8080/executor-api" };

    [Fact]
    public void Defaults_with_a_controller_url_are_valid() =>
        Assert.True(Validator.Validate(null, Valid()).Succeeded);

    [Theory]
    [InlineData("")]
    [InlineData("controller")]
    [InlineData("ftp://controller/executor-api")]
    public void A_missing_or_malformed_controller_url_is_rejected(string url)
    {
        var options = Valid();
        options.ControllerUrl = url;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ControllerUrl", result.FailureMessage);
    }

    [Fact]
    public void Capacity_and_attempts_must_be_positive()
    {
        var options = Valid();
        options.MaxParallelTasks = 0;
        options.Ai.MaxAttempts = 0;

        var result = Validator.Validate(null, options);

        Assert.Contains("MaxParallelTasks", result.FailureMessage);
        Assert.Contains("MaxAttempts", result.FailureMessage);
    }
}
