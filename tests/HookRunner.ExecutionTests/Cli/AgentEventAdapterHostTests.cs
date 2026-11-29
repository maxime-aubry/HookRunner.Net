using HookRunner.Application;
using HookRunner.Cli;
using Microsoft.Extensions.DependencyInjection;

namespace HookRunner.ExecutionTests;

/// <summary>Extension du choix des protocoles à travers l'hôte public et ses enregistrements.</summary>
[Collection("Console")]
public sealed class AgentEventAdapterHostTests
{
    /// <summary>Un protocole ajouté par le consommateur atteint l'exécuteur sans modifier le routage.</summary>
    /// <param name="agent">Identifiant exact enregistré, y compris sa casse.</param>
    /// <returns>Une tâche vérifiant la traduction du texte natif par le troisième adapter.</returns>
    [Theory]
    [InlineData("custom")]
    [InlineData("Custom")]
    public async Task RegisteredAgentTranslatesItsOwnProtocol(string agent)
    {
        using SolutionFixture fixture = new();
        using ConsoleCapture console = new("custom native event");
        using ConfigurationFile configuration = new("""
            {"HookRunner":{"StateFilePath":"Hooks/state.json"}}
            """);
        CapturingExecutor executor = new();

        int exit = await HookRunnerHost.RunAsync(["execute", "hook", "--agent", agent], services =>
        {
            services.AddSingleton<IAgentEventAdapter>(new CustomEventAdapter(fixture.Root, agent));
            services.AddSingleton<HookStrategy>(new ConsumerHook());
            services.AddSingleton<IIsolatedHookExecutor>(executor);
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(exit == 0, console.Error.ToString());
        Assert.Equal(new InvocationData(agent, "CustomStop", "custom-session", null,
            fixture.Root, "custom native event"), executor.Request!.Invocation);
    }

    /// <summary>Les erreurs de sélection précèdent la lecture de stdin et toute modification d'état.</summary>
    /// <param name="agent">Identifiant demandé par la commande.</param>
    /// <param name="registration">Identifiant supplémentaire invalide ou dupliqué, ou null sans ajout.</param>
    /// <param name="diagnostic">Diagnostic public attendu pour l'erreur de sélection.</param>
    /// <returns>Une tâche vérifiant stdin, l'état et l'absence d'exécution.</returns>
    [Theory]
    [InlineData("unknown", null, "No event adapter is registered for agent 'unknown'")]
    [InlineData("Claude", null, "No event adapter is registered for agent 'Claude'")]
    [InlineData("claude ", null, "No event adapter is registered for agent 'claude '")]
    [InlineData("", null, "An explicit non-empty --agent is required")]
    [InlineData(" \t", null, "An explicit non-empty --agent is required")]
    [InlineData("codex", "codex", "Multiple event adapters are registered for agent 'codex'")]
    [InlineData("claude", "codex", "Multiple event adapters are registered for agent 'codex'")]
    [InlineData("codex", "", "An event adapter must have a non-empty agent identifier")]
    [InlineData("codex", " ", "An event adapter must have a non-empty agent identifier")]
    public async Task SelectionFailuresPreserveInputAndState(string agent, string? registration, string diagnostic)
    {
        using SolutionFixture fixture = new();
        using ConfigurationFile configuration = new("""
            {"HookRunner":{"StateFilePath":"Hooks/state.json"}}
            """);
        string stateDirectory = Path.Combine(fixture.Root, "Hooks");
        string statePath = Path.Combine(stateDirectory, "state.json");
        const string existingState = "{\"Version\":1,\"Counters\":{\"existing-identity\":2}}";
        CapturingExecutor executor = new();

        foreach (bool stateExists in new[] { false, true })
        {
            if (stateExists)
            {
                Directory.CreateDirectory(stateDirectory);
                File.WriteAllText(statePath, existingState);
            }

            using ConsoleCapture console = new("unread native event");
            int exit = await HookRunnerHost.RunAsync(["execute", "hook", "--agent", agent], services =>
            {
                if (registration is not null)
                {
                    services.AddSingleton<IAgentEventAdapter>(new CustomEventAdapter(fixture.Root, registration));
                }

                services.AddSingleton<HookStrategy>(new ConsumerHook());
                services.AddSingleton<IIsolatedHookExecutor>(executor);
            }, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(2, exit);
            Assert.Contains(diagnostic, console.Error.ToString(), StringComparison.Ordinal);
            Assert.Equal("unread native event", Console.In.ReadToEnd());
            Assert.Equal(0, executor.ExecutionCount);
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

    /// <summary>Protocole distinct de l'enveloppe JSON commune, fourni par le consommateur.</summary>
    /// <param name="directory">Dossier absolu existant de l'invocation traduite.</param>
    /// <param name="agent">Identifiant exposé par l'adapter à la sélection.</param>
    private sealed class CustomEventAdapter(string directory, string agent) : IAgentEventAdapter
    {
        /// <summary>Identifiant de l'agent supplémentaire enregistré dans le test.</summary>
        public string Agent => agent;

        /// <summary>Traduit le texte propre à cet agent en conservant l'entrée originale.</summary>
        /// <param name="json">Texte natif opaque reçu sur stdin.</param>
        /// <returns>Une invocation propre à l'agent supplémentaire.</returns>
        public InvocationData Parse(string json) => new(Agent, "CustomStop", "custom-session", null, directory, json);
    }
}
