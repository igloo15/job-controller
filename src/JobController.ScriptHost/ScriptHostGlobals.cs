using JobController.Scripting;

namespace JobController.ScriptHost;

#pragma warning disable IDE1006, CA1051
/// <summary>The globals visible to a task script: just <c>ctx</c>.</summary>
public sealed class ScriptHostGlobals
{
    public ScriptContext ctx = null!;
}
#pragma warning restore IDE1006, CA1051
