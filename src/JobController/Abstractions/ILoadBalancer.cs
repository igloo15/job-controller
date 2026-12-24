using JobController.Contracts.Executors;

namespace JobController.Abstractions;

/// <summary>
/// Decides how many queued jobs a polling executor may take, so work spreads across executors.
/// </summary>
public interface ILoadBalancer
{
    /// <param name="executor">The executor that is polling.</param>
    /// <param name="eligibleJobs">Queued jobs this executor is able to run.</param>
    /// <param name="competitors">Other online executors with free capacity that could also run some of those jobs.</param>
    /// <returns>The maximum number of jobs to hand out in this poll (the caller also caps by free capacity).</returns>
    int GetAssignmentLimit(ExecutorInfo executor, int eligibleJobs, IReadOnlyList<ExecutorInfo> competitors);
}
