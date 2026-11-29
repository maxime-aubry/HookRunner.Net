using System.Text.Json;
using HookRunner.Application;
using HookRunner.Infrastructure;

namespace HookRunner.ExecutionTests;

/// <summary>Configuration du format commun indépendamment des noms des agents intégrés.</summary>
public sealed class CommonEnvelopeEventAdapterTests
{
    /// <summary>L'identifiant de routage reste distinct du nom choisi pour les diagnostics.</summary>
    [Fact]
    public void ConfiguredAgentIsPreservedIndependentlyOfDiagnosticName()
    {
        CommonEnvelopeEventAdapter adapter = new("CustomAgent", "Custom protocol");
        string directory = Path.GetTempPath();
        string json = JsonSerializer.Serialize(new { session_id = "session", hook_event_name = "Stop", cwd = directory });

        InvocationData invocation = adapter.Parse(json);

        Assert.Equal("CustomAgent", adapter.Agent);
        Assert.Equal(new InvocationData("CustomAgent", "Stop", "session", null, directory, json), invocation);
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => adapter.Parse("{}"));
        Assert.Contains("Custom protocol session_id", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Une configuration inexploitable est refusée à la construction.</summary>
    /// <param name="agent">Identifiant de routage à valider.</param>
    /// <param name="diagnosticName">Nom de diagnostic à valider.</param>
    /// <param name="parameter">Paramètre invalide identifié par l'erreur.</param>
    [Theory]
    [InlineData(null, "Protocol", "agent")]
    [InlineData("", "Protocol", "agent")]
    [InlineData(" ", "Protocol", "agent")]
    [InlineData("custom", null, "diagnosticName")]
    [InlineData("custom", "", "diagnosticName")]
    [InlineData("custom", " ", "diagnosticName")]
    public void InvalidConfigurationIsRejected(string? agent, string? diagnosticName, string parameter)
    {
        ArgumentException exception = Assert.ThrowsAny<ArgumentException>(() =>
            new CommonEnvelopeEventAdapter(agent!, diagnosticName!));

        Assert.Equal(parameter, exception.ParamName);
    }
}
