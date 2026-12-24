using JobController.Abstractions;
using JobController.Contracts.Executors;

namespace JobController.Balancing;

/// <summary>
/// Default balancer. Executors pull work, so balancing means limiting how much a polling executor may take:
/// it yields to less-utilised competitors, and splits what is left evenly with equally loaded ones
/// (busier executors do not hold it back).
/// </summary>
public sealed class LeastLoadedLoadBalancer : ILoadBalancer
{
    public int GetAssignmentLimit(ExecutorInfo executor, int eligibleJobs, IReadOnlyList<ExecutorInfo> competitors)
    {
        var load = Utilisation(executor);
        var lowerLoadedFree = competitors.Where(c => Utilisation(c) < load).Sum(c => Math.Max(0, c.Capacity - c.RunningJobs));
        var remaining = eligibleJobs - lowerLoadedFree;
        if (remaining <= 0)
        {
            return 0;
        }

        var sharing = 1 + competitors.Count(c => Math.Abs(Utilisation(c) - load) < 1e-9);
        return (remaining + sharing - 1) / sharing;
    }

    private static double Utilisation(ExecutorInfo e) => e.Capacity <= 0 ? 1 : (double)e.RunningJobs / e.Capacity;
}
