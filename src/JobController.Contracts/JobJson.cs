using System.Text.Json;
using System.Text.Json.Serialization;

namespace JobController.Contracts;

public static class JobJson
{
    /// <summary>Serializer options both sides of the protocol use.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
