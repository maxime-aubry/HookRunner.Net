using System.Diagnostics;
using System.Text.Json;
using HookRunner.Application;
using HookRunner.Infrastructure;

namespace HookRunner.ExecutionTests;

/// <summary>Portable protocol verification with real single-process fixtures and a substituted native containment boundary.</summary>
[Collection("Processes")]
public sealed class ChildProtocolTests
{
    /// <summary>Portable cancellation forces the single-process fixture to exit without relying on an unavailable native backend.</summary>
    /// <returns>A task checking the original cancellation and actual direct-child termination.</returns>
    [Fact]
    public async Task CancellationTerminatesTheSingleProcessFixture()
    {
        using SolutionFixture fixture = new();
        ProcessHookExecutor executor = CreateExecutor("uncooperative-wait", "");
        IsolatedHookRequest request = CreateRequest(fixture);
        await using RunningInvocation<bool> running = new(token => ExecuteUntilCancelledAsync(executor, request, token),
            TestContext.Current.CancellationToken);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        int pid = await ConsumerProcessObservation.WaitForProcessIdAsync(Path.Combine(fixture.Root, "observation.json"), running.Execution, watchdog.Token);
        using Process child = Process.GetProcessById(pid);

        running.Cancel();

        Assert.True(await running.Execution.WaitAsync(TimeSpan.FromSeconds(10), watchdog.Token));
        Assert.True(child.HasExited);
    }

    /// <summary>Preserves only the expected invocation cancellation as a successful cancellation assertion.</summary>
    /// <param name="executor">Real process and transport executor with a substituted native boundary.</param>
    /// <param name="request">Single-process fixture invocation.</param>
    /// <param name="cancellationToken">Cancellation whose identity must be preserved.</param>
    /// <returns>True when that cancellation propagates, false on unexpected normal completion.</returns>
    private static async Task<bool> ExecuteUntilCancelledAsync(ProcessHookExecutor executor, IsolatedHookRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await executor.ExecuteAsync(request, cancellationToken);
            return false;
        }
        catch (OperationCanceledException exception) when (exception.CancellationToken == cancellationToken)
        {
            return true;
        }
    }

    /// <summary>The executor preserves the versioned child outcome independently of native backend availability.</summary>
    /// <param name="mode">Fixture outcome, without descendants or external commands.</param>
    /// <param name="expectedStatus">Application status returned by the transport.</param>
    /// <param name="expectedDiagnostic">Expected diagnostic, or null on success.</param>
    /// <returns>A task checking the observable executor result.</returns>
    [Theory]
    [InlineData("success", HookExecutionStatus.Success, null)]
    [InlineData("technical-failure", HookExecutionStatus.TechnicalFailure, "Consumer technical failure.")]
    [InlineData("validation-failure", HookExecutionStatus.ValidationFailure, "Consumer correction required.")]
    public async Task PreservesChildOutcomes(string mode, HookExecutionStatus expectedStatus, string? expectedDiagnostic)
    {
        using SolutionFixture fixture = new();
        ProcessHookExecutor executor = CreateExecutor(mode, "");

        HookExecutionResult result = await executor.ExecuteAsync(CreateRequest(fixture), TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(expectedDiagnostic, result.Diagnostic);
    }

    /// <summary>Invalid transport results remain technical failures on every OS, including macOS.</summary>
    /// <param name="mode">Premature exit or direct invalid-result fixture.</param>
    /// <param name="json">Raw child result, used only in invalid-result mode.</param>
    /// <param name="errorType">Expected protocol exception.</param>
    /// <returns>A task checking the executor never accepts an invalid child outcome.</returns>
    [Theory]
    [InlineData("unexpected-exit", "", typeof(InvalidDataException))]
    [InlineData("missing-result", "", typeof(InvalidDataException))]
    [InlineData("invalid-result", "null", typeof(InvalidDataException))]
    [InlineData("invalid-result", "{}", typeof(JsonException))]
    [InlineData("invalid-result", "{\"Version\":2,\"Status\":0}", typeof(InvalidDataException))]
    [InlineData("invalid-result", "{\"Version\":1,\"Status\":99}", typeof(InvalidDataException))]
    [InlineData("invalid-result", "{\"Version\":1,\"Status\":2}", typeof(InvalidDataException))]
    [InlineData("invalid-result", "garbage", typeof(JsonException))]
    public async Task RejectsInvalidChildOutcomes(string mode, string json, Type errorType)
    {
        using SolutionFixture fixture = new();
        ProcessHookExecutor executor = CreateExecutor(mode, json);

        await Assert.ThrowsAsync(errorType, () => executor.ExecuteAsync(CreateRequest(fixture), TestContext.Current.CancellationToken));
    }

    /// <summary>Builds an executor whose fixtures never start descendants, so native containment can be substituted safely.</summary>
    /// <param name="mode">Single-process fixture mode.</param>
    /// <param name="result">Optional raw protocol result.</param>
    /// <returns>An executor using the real runner and file transport.</returns>
    private static ProcessHookExecutor CreateExecutor(string mode, string result)
    {
        ChildProcessCommand command = ConsumerProgram.Command;
        command = command with { Arguments = [.. command.Arguments, "--test-mode", mode, result] };
        return new ProcessHookExecutor(command, () => new SingleProcessBoundary());
    }

    /// <summary>Prepares the public execution request for a deterministic observing strategy.</summary>
    /// <param name="fixture">Temporary solution and observation directory.</param>
    /// <returns>The isolated request consumed by the child host.</returns>
    private static IsolatedHookRequest CreateRequest(SolutionFixture fixture)
        => new("inspect", fixture.Invocation with
        {
            OriginalJson = JsonSerializer.Serialize(new { observation_path = Path.Combine(fixture.Root, "observation.json") }),
        }, new HookOptions(120, fixture.Root, fixture.Root, [], Path.Combine(fixture.Root, "state.json")));

    /// <summary>Substitutes only containment for fixtures known not to create descendants; the runner still owns parent termination.</summary>
    private sealed class SingleProcessBoundary : ProcessScope
    {
        /// <inheritdoc />
        public override void Attach(Process process) { }

        /// <inheritdoc />
        public override Task TerminateAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        /// <inheritdoc />
        public override void Dispose() { }
    }
}
