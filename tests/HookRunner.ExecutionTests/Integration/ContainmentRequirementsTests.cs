using System.Text.Json;
using HookRunner.Application;
using HookRunner.Infrastructure;

namespace HookRunner.ExecutionTests;

/// <summary>Unsupported containment is a public technical failure before the strategy can run.</summary>
public sealed class ContainmentRequirementsTests
{
    /// <summary>macOS never falls back to a session-only guarantee or emits a permissive timeout.</summary>
    /// <returns>A task checking the technical diagnostic and unchanged business state.</returns>
    [Fact]
    public async Task MacOSRefusesExecutionWithoutAStrictBackend()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "This scenario exercises the native macOS refusal path.");
        using SolutionFixture fixture = new();
        using StringWriter diagnostics = new();
        string statePath = Path.Combine(fixture.Root, "state.json");
        Context context = new(new ProcessHookExecutor(ConsumerProgram.Command), diagnostics, new FileHookStateStore());
        context.SetStrategy(new SentinelStrategy(), fixture.Invocation,
            new HookOptions(120, fixture.Root, fixture.Root, [], statePath));

        int result = await context.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, result);
        Assert.Contains("Strict process-family containment is unavailable", diagnostics.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("timed out", diagnostics.ToString(), StringComparison.Ordinal);
        using JsonDocument state = JsonDocument.Parse(File.ReadAllText(statePath));
        Assert.Empty(state.RootElement.GetProperty("Counters").EnumerateObject());
    }

    /// <summary>Identifies the child strategy without executing C# in the supervisor.</summary>
    private sealed class SentinelStrategy : HookStrategy
    {
        /// <inheritdoc />
        public override string Name => "inspect";

        /// <inheritdoc />
        public override Task ExecuteAsync(InvocationData invocation, HookOptions options, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The supervisor must never execute the strategy.");
    }
}
