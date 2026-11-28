using System.Text.Json;
using HookRunner.Application;

namespace HookRunner.ExecutionTests;

/// <summary>Invocations Claude réelles utilisant les stratégies et le compteur communs aux agents.</summary>
[Collection("Processes")]
public sealed class ClaudeHostIntegrationTests
{
    /// <summary>Les demandes informatives consomment le même plafond que Stop, avec une identité distincte de Codex.</summary>
    /// <returns>Une tâche vérifiant les retours entre événements, agents et succès du même hook.</returns>
    [Fact]
    public async Task InformationalRequestsShareTheClaudeLimitWithoutAffectingCodex()
    {
        using SolutionFixture fixture = new();
        ConsumerHost host = new(fixture.Root);
        string[] claudeArguments = ["execute", "inspect", "--agent", "claude"];
        HostSimulation correction = new("validation-failure", null);
        foreach (string eventName in new[] { "Notification", "PostToolUse", "SessionStart" })
        {
            HostResult request = await host.RunAsync(claudeArguments, EventJson(fixture.Root, eventName), correction);

            Assert.Equal(2, request.ExitCode);
            Assert.Contains("Consumer correction required", request.Error, StringComparison.Ordinal);
            Assert.Empty(request.Output);
        }

        string stop = EventJson(fixture.Root, "Stop");
        HostResult capped = await host.RunAsync(claudeArguments, stop, correction);
        Assert.Equal(0, capped.ExitCode);
        Assert.DoesNotContain("Consumer correction required", capped.Error, StringComparison.Ordinal);
        Assert.Empty(capped.Output);

        HostResult codex = await host.RunAsync(["execute", "inspect", "--agent", "codex"], stop, correction);
        Assert.Equal(2, codex.ExitCode);

        HostResult success = await host.RunAsync(claudeArguments, stop);
        Assert.Equal(0, success.ExitCode);
        HostResult reset = await host.RunAsync(claudeArguments, stop, correction);
        Assert.Equal(2, reset.ExitCode);
    }

    /// <summary>Chaque commande reste une invocation distincte avec ses options et son résultat individuel.</summary>
    /// <returns>Une tâche vérifiant qu'une demande sur une commande n'est pas agrégée avec la suivante.</returns>
    [Fact]
    public async Task SeparateNativeCommandsHaveIndependentResultsAndOptions()
    {
        using SolutionFixture fixture = new();
        ConsumerHost host = new(fixture.Root);
        string json = EventJson(fixture.Root, "PreToolUse");

        HostResult first = await host.RunAsync(["execute", "inspect", "--agent", "claude", "--timeout", "17"],
            json, new HostSimulation("validation-failure", null));
        Assert.Equal(2, first.ExitCode);
        Assert.Contains("Consumer correction required", first.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "observation.json")));

        HostResult second = await host.RunAsync(["execute", "INSPECT", "--agent", "claude", "--timeout", "19"], json);
        Assert.Equal(0, second.ExitCode);
        Assert.Contains("succeeded", second.Error, StringComparison.Ordinal);
        Assert.Empty(second.Output);
        using JsonDocument observation = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.Root, "observation.json")));
        InvocationData invocation = observation.RootElement.GetProperty("Invocation").Deserialize<InvocationData>()!;
        HookOptions options = observation.RootElement.GetProperty("Options").Deserialize<HookOptions>()!;
        Assert.Equal("claude", invocation.Agent);
        Assert.Equal("PreToolUse", invocation.EventName);
        Assert.Equal(json, invocation.OriginalJson);
        Assert.Equal(19, options.TimeoutSeconds);
    }

    /// <summary>Construit un événement natif avec les mêmes session, dossier et chemin d'observation.</summary>
    /// <param name="root">Racine de la solution temporaire.</param>
    /// <param name="eventName">Nom natif de l'événement, sans conversion en Stop.</param>
    /// <returns>JSON envoyé sur stdin au consommateur de test.</returns>
    private static string EventJson(string root, string eventName) => JsonSerializer.Serialize(new
    {
        session_id = "shared-session",
        hook_event_name = eventName,
        cwd = root,
        observation_path = Path.Combine(root, "observation.json"),
    });
}
