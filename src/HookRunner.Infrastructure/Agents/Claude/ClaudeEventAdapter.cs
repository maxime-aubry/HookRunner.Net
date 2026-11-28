using HookRunner.Application;

namespace HookRunner.Infrastructure;

/// <summary>Adaptateur du protocole JSON natif Claude vers les données applicatives neutres.</summary>
public static class ClaudeEventAdapter
{
    /// <summary>Valide l'événement JSON Claude et le transforme en données neutres d'invocation.</summary>
    /// <param name="json">
    /// Texte natif complet reçu sur stdin ; conservé sans modification dans OriginalJson.
    /// </param>
    /// <returns>Une invocation claude avec événement, session, dossier d'origine et projet à null.</returns>
    /// <exception cref="System.Text.Json.JsonException">L'entrée n'est pas un document JSON lisible.</exception>
    /// <exception cref="InvalidDataException">
    /// session_id, hook_event_name ou cwd n'est pas une chaîne exploitable, ou cwd n'est pas un dossier absolu
    /// existant.
    /// </exception>
    public static InvocationData Parse(string json) => NativeEventReader.Parse(json, "Claude");
}
