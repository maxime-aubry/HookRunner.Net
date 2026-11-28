using System.Text.Json;
using HookRunner.Application;

namespace HookRunner.Infrastructure;

/// <summary>Lit l'enveloppe JSON commune aux adaptateurs Codex et Claude sans interpréter les champs spécifiques.</summary>
internal static class NativeEventReader
{
    /// <summary>Valide les champs communs puis conserve le nom d'événement et le JSON d'origine.</summary>
    /// <param name="json">Événement natif complet reçu sur stdin.</param>
    /// <param name="agentName">Nom du protocole choisi par l'adaptateur, Codex ou Claude.</param>
    /// <returns>Données neutres portant l'identifiant d'agent en minuscules et aucun projet implicite.</returns>
    /// <exception cref="JsonException">L'entrée n'est pas un document JSON lisible.</exception>
    /// <exception cref="InvalidDataException">Un champ commun ou le dossier de travail est inexploitable.</exception>
    public static InvocationData Parse(string json, string agentName)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string session = RequiredString(root, "session_id", agentName);
        string eventName = RequiredString(root, "hook_event_name", agentName);
        string directory = RequiredString(root, "cwd", agentName);
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
        {
            throw new InvalidDataException($"{agentName} cwd must be an existing absolute directory.");
        }

        return new InvocationData(agentName.ToLowerInvariant(), eventName, session, null, directory, json);
    }

    /// <summary>Extrait une chaîne obligatoire exploitable sans normaliser sa valeur.</summary>
    /// <param name="root">Racine JSON qui doit être un objet.</param>
    /// <param name="name">Nom exact du champ commun obligatoire.</param>
    /// <param name="agentName">Nom du protocole à mentionner dans le diagnostic.</param>
    /// <returns>Valeur textuelle d'origine du champ.</returns>
    /// <exception cref="InvalidDataException">La racine, le champ ou sa valeur n'est pas exploitable.</exception>
    private static string RequiredString(JsonElement root, string name, string agentName)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(name, out JsonElement value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidDataException($"{agentName} {name} must be a non-empty string.");
        }

        return value.GetString()!;
    }
}
