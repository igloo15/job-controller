using System.Text.Json.Serialization;

namespace JobController.Contracts.Executors;

/// <summary>Whether the controller currently considers an executor reachable.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExecutorState
{
    Online,
    Offline,
}
