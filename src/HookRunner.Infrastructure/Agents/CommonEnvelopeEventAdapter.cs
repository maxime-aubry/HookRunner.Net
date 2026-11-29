using System.Text.Json;
using HookRunner.Application;

namespace HookRunner.Infrastructure;

/// <summary>Traduit l'enveloppe JSON commune sans interpréter les champs spécifiques à un agent.</summary>
public sealed class CommonEnvelopeEventAdapter : IAgentEventAdapter
{
    private readonly string diagnosticName;

    /// <summary>Identifiant conservé dans les données neutres et utilisé pour sélectionner cet adapter.</summary>
    public string Agent { get; }

    /// <summary>Associe le format commun à un agent et à son nom dans les diagnostics.</summary>
    /// <param name="agent">Identifiant non vide et sensible à la casse de l'agent.</param>
    /// <param name="diagnosticName">Nom non vide du protocole dans les messages d'erreur.</param>
    /// <exception cref="ArgumentException">L'identifiant ou le nom de diagnostic est vide ou blanc.</exception>
    /// <exception cref="ArgumentNullException">L'identifiant ou le nom de diagnostic est null.</exception>
    public CommonEnvelopeEventAdapter(string agent, string diagnosticName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticName);
        Agent = agent;
        this.diagnosticName = diagnosticName;
    }

    /// <summary>Valide les champs communs puis conserve le nom d'événement et le JSON d'origine.</summary>
    /// <param name="json">Événement natif complet reçu sur stdin.</param>
    /// <returns>Données neutres portant l'identifiant d'agent configuré et aucun projet implicite.</returns>
    /// <exception cref="JsonException">L'entrée n'est pas un document JSON lisible.</exception>
    /// <exception cref="InvalidDataException">Un champ commun ou le dossier de travail est inexploitable.</exception>
    public InvocationData Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string session = RequiredString(root, "session_id");
        string eventName = RequiredString(root, "hook_event_name");
        string directory = RequiredString(root, "cwd");
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
        {
            throw new InvalidDataException($"{diagnosticName} cwd must be an existing absolute directory.");
        }

        return new InvocationData(Agent, eventName, session, null, directory, json);
    }

    /// <summary>Extrait une chaîne obligatoire exploitable sans normaliser sa valeur.</summary>
    /// <param name="root">Racine JSON qui doit être un objet.</param>
    /// <param name="name">Nom exact du champ commun obligatoire.</param>
    /// <returns>Valeur textuelle d'origine du champ.</returns>
    /// <exception cref="InvalidDataException">La racine, le champ ou sa valeur n'est pas exploitable.</exception>
    private string RequiredString(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(name, out JsonElement value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidDataException($"{diagnosticName} {name} must be a non-empty string.");
        }

        return value.GetString()!;
    }
}
