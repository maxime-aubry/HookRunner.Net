# HookRunner.Cli

[Retour à l'index](README.md). Cette bibliothèque est appelée par le programme
consommateur et compose Application avec les adaptateurs d'Infrastructure.

## HookRunnerHost

[Source](../../src/HookRunner.Cli/Hosting/HookRunnerHost.cs).
`RunAsync` construit les services puis choisit le superviseur ou l'enfant
selon le premier argument. Il libère le conteneur de manière asynchrone.
Toute exception, y compris lors de cette libération, est diagnostiquée sur
stderr et donne le code `2`.

`RunAsync` se consacre à cette gestion d'erreur. `RunComposedAsync` valide les
entrées, compose le conteneur et en assure la libération. `RunEntryPointAsync`
route l'appel vers le superviseur ou l'enfant avec des branches explicites.
Toutes ces opérations restent couvertes par le même `catch`.

`BuildServiceProvider` enregistre l'exécuteur isolé, le contexte transitoire,
le cas d'usage et un préparateur d'options à résolution différée. Le callback
du consommateur s'exécute après ces valeurs par défaut et peut les remplacer.
Il est réutilisé dans chaque processus ; il doit donc reconstruire les mêmes
stratégies et leurs dépendances sans dépendre d'instances du superviseur.

`ReadRunHookRequestAsync` analyse la commande et résout l'adapter de l'agent explicite
avant de lire stdin jusqu'à sa fin, puis construit la requête. `RunSupervisorAsync` orchestre
cette préparation puis appelle `RunHookUseCase` et propage le code de réponse.
La configuration différée n'est résolue que sur ce parcours.

## Sélection et extension des agents

[AgentEventAdapters](../../src/HookRunner.Cli/Hosting/AgentEventAdapters.cs)
indexe les enregistrements
[IAgentEventAdapter](../../src/HookRunner.Application/Hooks/IAgentEventAdapter.cs)
avec `StringComparer.Ordinal`. Les identifiants vides ou dupliqués sont des erreurs
de composition ; un identifiant demandé inconnu est refusé sans adapter de secours.
Ces erreurs surviennent avant la lecture de stdin, l'exécution du hook et l'accès à l'état.
Le registre est résolu uniquement dans le superviseur ; l'enfant reçoit déjà les données neutres.

Les agents `codex` et `claude` sont enregistrés par défaut avec
[CommonEnvelopeEventAdapter](infrastructure.md#adaptateur-denveloppe-commune).
Le callback du consommateur peut ajouter un autre protocole :

```csharp
services.AddSingleton<IAgentEventAdapter, CustomEventAdapter>();
```

La propriété `Agent` de cette implémentation détermine la valeur de `--agent`.
Son ajout ne nécessite aucune modification du parseur ni du routage.
Pour remplacer un protocole existant, retirer son enregistrement avant d'ajouter
le nouvel adapter : ajouter un deuxième identifiant identique est refusé.

## Analyse des arguments

[RunHookArgumentsParser](../../src/HookRunner.Cli/Arguments/RunHookArgumentsParser.cs)
accepte `execute <nom> --agent <identifiant>`, avec `--timeout` et `--projects`
facultatifs. `ParseOptions` exige des paires nom-valeur uniques et refuse les
options inconnues. L'identifiant d'agent doit être non vide ; il est conservé tel quel
et sa prise en charge est vérifiée par le registre. Le timeout absent reste `null`. Les projets sont séparés
par virgules, avec retrait des espaces périphériques ; leur résolution ne
relève pas de cet analyseur. Le résultat associe les arguments applicatifs et
l'agent choisi ; ce dernier reste à la frontière CLI pour choisir l'adaptateur.

Par exemple, `execute inspect --agent codex --projects Api,Worker` transmet
les deux projets résolus au hook dans une seule invocation. Une valeur explicite
vide ou contenant un élément vide est refusée pendant la préparation, avant
toute exécution et tout changement de compteur.

[TimeoutSecondsParser](../../src/HookRunner.Cli/Arguments/TimeoutSecondsParser.cs)
valide un entier positif Int32 en culture invariante, sans signe ni fraction.
La commande et la configuration utilisent la même validation.

## Configuration

[HookRunnerConfigurationLoader](../../src/HookRunner.Cli/Configuration/HookRunnerConfigurationLoader.cs)
charge obligatoirement `appsettings.json` depuis le dossier fourni à `Load`.
L'hôte fournit `AppContext.BaseDirectory` lors de la résolution différée du
préparateur, indépendamment du dossier de lancement. Le loader possède et
libère la configuration après lecture.

`ReadConfiguration` lit le timeout (défaut 120 secondes), le chemin d'état et
`MaxBlockingRequests` (défaut trois). `ReadHookLimits` collecte les surcharges
`Hooks:<nom>:MaxBlockingRequests`, sans distinction de casse. Les plafonds sont
des entiers non négatifs ; toute surcharge de `StateFilePath` par hook est
refusée, même pour un hook non sélectionné.

[HookRunnerConfiguration](../../src/HookRunner.Cli/Configuration/HookRunnerConfiguration.cs)
transporte uniquement ces valeurs. Son chemin d'état reste non résolu ; un chemin
absent devient une chaîne vide qui sera refusée par le préparateur d'options.

## Point d'entrée enfant

[ChildHookEntryPoint](../../src/HookRunner.Cli/Execution/ChildHookEntryPoint.cs)
exige le marqueur interne et deux chemins. `ExecuteHookAsync` désérialise
la requête préparée, résout la stratégie et l'appelle directement. Il ne lit
ni stdin ni la configuration et ne recrée pas d'orchestration applicative.
Une `HookValidationException` devient un résultat de validation ; les autres erreurs deviennent un résultat technique versionné.
La lecture JSON est isolée dans `ReadRequestAsync` ; `ExecuteRequestAsync`
sélectionne et exécute la stratégie. `ExecuteHookAsync` se consacre à la
traduction des exceptions.

`RunAsync` écrit ce résultat et rend `0` si l'écriture réussit. Une erreur
d'écriture remonte à l'hôte et donne `2`. Les contrats XML des méthodes
explicitent cette distinction entre succès du transport et succès du hook.
