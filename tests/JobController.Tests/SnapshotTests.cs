using JobController.Execution;
using JobController.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobController.Tests;

public sealed class SnapshotTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private TaskSnapshotStore Store()
        => new(Microsoft.Extensions.Options.Options.Create(new JobControllerOptions { StatePath = _dir.Combine("state") }), NullLogger<TaskSnapshotStore>.Instance);

    [Fact]
    public void Materialize_CopiesFolder_IsImmutableAgainstSourceChanges_AndIdempotent()
    {
        _dir.Write("src/task.yaml", "v1");
        _dir.Write("src/main.py", "print(1)");
        var store = Store();

        var snap = store.Materialize("t", "hash-one-hash-one-hash-one", _dir.Combine("src"));
        File.WriteAllText(_dir.Combine("src", "main.py"), "print(2)"); // the live git tree moves on

        Assert.Equal("print(1)", File.ReadAllText(Path.Combine(snap, "main.py")));
        Assert.Equal(snap, store.Materialize("t", "hash-one-hash-one-hash-one", _dir.Combine("src")));
        Assert.Equal(["t"], store.Folders());
    }

    [Fact]
    public void Latest_SurvivesRestart_AndPruneKeepsRecentOnly()
    {
        _dir.Write("src/main.py", "x");
        var store = Store();
        string last = "";
        for (var i = 0; i < 8; i++)
        {
            File.WriteAllText(_dir.Combine("src", "main.py"), i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            last = store.Materialize("t", $"hash-{i}-hash-{i}-hash-{i}-hash", _dir.Combine("src"));
            Thread.Sleep(15);
        }

        var reopened = Store(); // a new process would build a fresh store over the same state path
        Assert.Equal(last, reopened.Latest("t"));
        Assert.True(Directory.GetDirectories(_dir.Combine("state", "snapshots", "t")).Length <= 5);
    }
}
