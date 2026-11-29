using System.Text.Json;
using HookRunner.Application;
using HookRunner.Infrastructure;

namespace HookRunner.ExecutionTests;

/// <summary>Traduction des événements Claude en données neutres sans changement de sémantique.</summary>
public sealed class ClaudeInvocationTests
{
    /// <summary>Refuse les documents illisibles au lieu d'inventer une invocation.</summary>
    /// <param name="json">Texte qui ne représente pas un document JSON.</param>
    [Theory]
    [InlineData("")]
    [InlineData("not JSON")]
    public void ClaudeRejectsUnreadableInput(string json)
    {
        Assert.ThrowsAny<JsonException>(() => new CommonEnvelopeEventAdapter("claude", "Claude").Parse(json));
    }

    /// <summary>Refuse une racine inexploitable ou un événement sans les champs communs obligatoires.</summary>
    /// <param name="json">Document JSON privé d'une session ou d'un autre champ obligatoire.</param>
    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"session_id\":\"s\"}")]
    [InlineData("{\"session_id\":\"s\",\"hook_event_name\":\"Stop\"}")]
    public void ClaudeRejectsMissingCommonFields(string json)
    {
        Assert.Throws<InvalidDataException>(() => new CommonEnvelopeEventAdapter("claude", "Claude").Parse(json));
    }

    /// <summary>Refuse chaque champ commun mal typé ou vide et identifie le champ dans le diagnostic.</summary>
    /// <param name="field">Champ natif rendu inexploitable.</param>
    /// <param name="value">Valeur native nulle, vide, composée d'espaces ou non textuelle.</param>
    [Theory]
    [InlineData("session_id", null)]
    [InlineData("session_id", "")]
    [InlineData("session_id", " \t")]
    [InlineData("session_id", 42)]
    [InlineData("hook_event_name", null)]
    [InlineData("hook_event_name", "")]
    [InlineData("hook_event_name", " \t")]
    [InlineData("hook_event_name", 42)]
    [InlineData("cwd", null)]
    [InlineData("cwd", "")]
    [InlineData("cwd", " \t")]
    [InlineData("cwd", 42)]
    public void ClaudeRejectsUnusableCommonFields(string field, object? value)
    {
        Dictionary<string, object?> fields = new()
        {
            ["session_id"] = "claude-session",
            ["hook_event_name"] = "Stop",
            ["cwd"] = Path.GetTempPath(),
        };
        fields[field] = value;

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new CommonEnvelopeEventAdapter("claude", "Claude").Parse(JsonSerializer.Serialize(fields)));

        Assert.Contains($"Claude {field}", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Exige un dossier absolu existant plutôt qu'un chemin relatif, absent ou désignant un fichier.</summary>
    [Fact]
    public void ClaudeRejectsInvalidWorkingDirectories()
    {
        using SolutionFixture fixture = new();
        string[] directories = ["relative", Path.Combine(fixture.Root, "missing"), Path.Combine(fixture.Root, "Example.slnx")];
        foreach (string directory in directories)
        {
            string json = JsonSerializer.Serialize(new { session_id = "s", hook_event_name = "Stop", cwd = directory });

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() => new CommonEnvelopeEventAdapter("claude", "Claude").Parse(json));

            Assert.Contains("Claude cwd", exception.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>Conserve les champs communs et le JSON opaque pour les événements bloquants et informatifs.</summary>
    /// <param name="eventName">Nom natif de l'événement reçu, conservé sans réécriture.</param>
    [Theory]
    [InlineData("Stop")]
    [InlineData("PreToolUse")]
    [InlineData("PostToolUse")]
    [InlineData("UserPromptSubmit")]
    [InlineData("Notification")]
    [InlineData("SessionStart")]
    [InlineData("SessionEnd")]
    [InlineData("SubagentStop")]
    public void ClaudePreservesNativeEventsAndOriginalJson(string eventName)
    {
        string directory = Path.GetTempPath();
        string json = " \n" + JsonSerializer.Serialize(new
        {
            session_id = "claude-session-42",
            hook_event_name = eventName,
            cwd = directory,
            transcript_path = "/opaque/transcript.jsonl",
            tool_input = new { command = "echo test" },
            stop_hook_active = false,
        }) + "\n";

        InvocationData invocation = new CommonEnvelopeEventAdapter("claude", "Claude").Parse(json);

        Assert.Equal(new InvocationData("claude", eventName, "claude-session-42", null, directory, json), invocation);
    }
}
