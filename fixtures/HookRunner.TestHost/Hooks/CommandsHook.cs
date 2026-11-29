using System.Reflection;
using System.Text.Json;
using HookRunner.Application;
using HookRunner.Domain;

namespace HookRunner.TestHost;

/// <summary>A consumer composes C# and commands and owns the business verdict.</summary>
/// <param name="commands">Local command execution service supplied by HookRunner.</param>
public sealed class CommandsHook(ICommandExecutor commands) : HookStrategy
{
    /// <inheritdoc />
    public override string Name => "commands";

    /// <summary>Runs two ordered commands in one directory and captures a third command elsewhere.</summary>
    /// <param name="invocation">Event containing the observation path.</param>
    /// <param name="options">Prepared root and default directory.</param>
    /// <param name="cancellationToken">Invocation cancellation passed to each operation.</param>
    /// <returns>A successful hook even though the capture command returns 17.</returns>
    public override async Task ExecuteAsync(InvocationData invocation, HookOptions options, CancellationToken cancellationToken)
    {
        string assembly = Assembly.GetEntryAssembly()!.Location;
        using JsonDocument document = JsonDocument.Parse(invocation.OriginalJson);
        string output = document.RootElement.GetProperty("observation_path").GetString()!;
        string? mode = Environment.GetEnvironmentVariable("HOOKRUNNER_TEST_MODE");
        if (mode is "command-orphans" or "command-job-control-orphans" or "command-session-orphans")
        {
            await File.WriteAllTextAsync(output + ".hook", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
            string fixtureMode = "orphan";
            if (mode == "command-job-control-orphans")
            {
                fixtureMode = "job-control-orphan";
            }
            else if (mode == "command-session-orphans")
            {
                fixtureMode = "session-orphan";
            }

            await commands.ExecuteAsync(new CommandRequest("dotnet", [assembly, "--command-fixture", fixtureMode, output], options.SolutionRoot), cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        await commands.ExecuteAsync(new CommandRequest("dotnet", [assembly, "--command-fixture", "first"], options.SolutionRoot), cancellationToken);
        await commands.ExecuteAsync(new CommandRequest("dotnet", [assembly, "--command-fixture", "argument with spaces", "quote\"value"], options.SolutionRoot), cancellationToken);
        CommandResult result = await commands.ExecuteAsync(new CommandRequest("dotnet", [assembly, "--command-fixture", "capture"], Path.Combine(options.SolutionRoot, "agent")), cancellationToken);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result), cancellationToken);
        if (Environment.GetEnvironmentVariable("HOOKRUNNER_TEST_MODE") == "command-validation")
        {
            string instructions = Environment.GetEnvironmentVariable("HOOKRUNNER_TEST_RESULT")!;
            throw new HookValidationException(HookDiagnostic.Create(instructions, result.StandardOutput, result.StandardError));
        }
    }
}
