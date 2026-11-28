using HookRunner.Application;

namespace HookRunner.Infrastructure;

/// <summary>Adaptateur du protocole JSON natif Codex vers les données applicatives neutres.</summary>
public static class CodexEventAdapter
{
    /// <summary>Valide l'événement JSON Codex et le transforme en données neutres d'invocation.</summary>
    /// <param name="json">
    /// Texte natif complet reçu sur stdin ; conservé sans modification dans OriginalJson.
    /// </param>
    /// <returns>Une invocation codex avec événement, session, dossier d'origine et projet à null.</returns>
    /// <exception cref="System.Text.Json.JsonException">L'entrée n'est pas un document JSON lisible.</exception>
    /// <exception cref="InvalidDataException">
    /// session_id, hook_event_name ou cwd n'est pas une chaîne exploitable, ou cwd n'est pas un dossier absolu
    /// existant.
    /// </exception>
    public static InvocationData Parse(string json) => NativeEventReader.Parse(json, "Codex");
}
