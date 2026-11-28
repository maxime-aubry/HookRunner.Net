using System.Text.Json;
using HookRunner.Application;
using HookRunner.Cli;
using Microsoft.Extensions.DependencyInjection;

namespace HookRunner.ExecutionTests;

/// <summary>Choix explicite du protocole Claude et rejet des entrées avant toute exécution.</summary>
[Collection("Console")]
public sealed class ClaudeHostTests
{
    /// <summary>Refuse les erreurs de préparation sans lancer le hook ni créer ou modifier l'état.</summary>
    /// <param name="agent">Agent explicite valide, inconnu ou absent.</param>
    /// <param name="input">Entrée native invalide, ou null pour construire un événement valide.</param>
    /// <returns>Une tâche vérifiant les deux états initiaux et les diagnostics publics.</returns>
    [Theory]
    [InlineData(null, null)]
    [InlineData("unknown", null)]
    [InlineData("claude", "")]
    [InlineData("claude", "unreadable")]
    [InlineData("claude", "null")]
    [InlineData("claude", "{}")]
    [InlineData("claude", "{\"session_id\":null}")]
    [InlineData("claude", "{\"session_id\":42}")]
    [InlineData("claude", "{\"session_id\":\" \"}")]
    public async Task PreparationFailuresPreserveAbsentAndExistingState(string? agent, string? input)
    {
        using SolutionFixture fixture = new();
        string json = input ?? JsonSerializer.Serialize(new
        {
            session_id = "claude-session",
            hook_event_name = "Stop",
            cwd = fixture.Root,
        });
        using ConfigurationFile configuration = new("""
            {"HookRunner":{"StateFilePath":"Hooks/state.json"}}
            """);
        string stateDirectory = Path.Combine(fixture.Root, "Hooks");
        string statePath = Path.Combine(stateDirectory, "state.json");
        const string existingState = "{\"Version\":1,\"Counters\":{\"existing-identity\":2}}";
        CapturingExecutor executor = new();
        string[] arguments = ["execute", "hook"];
        if (agent is not null)
        {
            arguments = [.. arguments, "--agent", agent];
        }

        foreach (bool stateExists in new[] { false, true })
        {
            if (stateExists)
            {
                Directory.CreateDirectory(stateDirectory);
                File.WriteAllText(statePath, existingState);
            }

            using ConsoleCapture console = new(json);
            int exit = await HookRunnerHost.RunAsync(arguments, services =>
            {
                services.AddSingleton<HookStrategy>(new ConsumerHook());
                services.AddSingleton<IIsolatedHookExecutor>(executor);
            }, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(2, exit);
            Assert.Equal(0, executor.ExecutionCount);
            Assert.Contains("HookRunner:", console.Error.ToString(), StringComparison.Ordinal);
            if (stateExists)
            {
                Assert.Equal(existingState, File.ReadAllText(statePath));
            }
            else
            {
                Assert.False(Directory.Exists(stateDirectory));
            }
        }
    }

    /// <summary>Transmet l'événement Claude et les options à la même frontière d'exécution que Codex.</summary>
    /// <returns>Une tâche vérifiant les données neutres préparées et le retour de succès.</returns>
    [Fact]
    public async Task ExplicitClaudeAgentPreparesTheInvocationForTheSharedExecutor()
    {
        using SolutionFixture fixture = new();
        string json = JsonSerializer.Serialize(new
        {
            session_id = "claude-session",
            hook_event_name = "PostToolUse",
            cwd = fixture.Invocation.WorkingDirectory,
            tool_response = new { output = "opaque response" },
        });
        using ConsoleCapture console = new(json);
        using ConfigurationFile configuration = new("""
            {"HookRunner":{"StateFilePath":"Hooks/state.json","TimeoutSeconds":37}}
            """);
        CapturingExecutor executor = new();

        int exit = await HookRunnerHost.RunAsync(["execute", "HOOK", "--agent", "claude", "--timeout", "19"], services =>
        {
            services.AddSingleton<HookStrategy>(new ConsumerHook());
            services.AddSingleton<IIsolatedHookExecutor>(executor);
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Equal(new InvocationData("claude", "PostToolUse", "claude-session", null,
            fixture.Invocation.WorkingDirectory, json), executor.Request!.Invocation);
        Assert.Equal(19, executor.Request.Options.TimeoutSeconds);
        Assert.Equal(fixture.Root, executor.Request.Options.SolutionRoot);
        Assert.Empty(executor.Request.Options.Projects);
        Assert.Contains("succeeded", console.Error.ToString(), StringComparison.Ordinal);
    }
}
