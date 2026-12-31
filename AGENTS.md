# Instructions pour les agents

GitEngineSharp est une bibliothèque cliente Git écrite entièrement en .NET 11, sans dépendance native. Elle est distribuée en deux packages NuGet : `GitEngineSharp.Core` et `GitEngineSharp.Client`.

- **Pourquoi et comment** : `docs/plan.md` contient la conception, les décisions et les règles de sécurité.
- **Quoi et dans quel ordre** : les issues GitHub du jalon `1.0.0`. Chaque lot est une issue, ses étapes sont des sous-issues, et leurs dépendances sont déclarées dans GitHub.

## Règles non négociables

1. **Aucune dépendance native.** Pas de binaire embarqué, pas de `DllImport`, pas de `Process`. Le code livré n'appelle jamais `git`, `ssh` ou `gpg`. Seuls les tests et les benchmarks peuvent lancer `git`.
2. **Ne pas copier ni transposer le code de Git.** Git est sous GPLv2 et son moteur de diff `xdiff` sous LGPL ; ce dépôt est sous MIT. Travailler à partir des spécifications (`gitformat-*`, `gitprotocol-*`) et du comportement observé. Lire le code de Git est permis pour lever une ambiguïté. Seule exception : `sha1dc`, sous MIT, porté avec sa notice.
3. **Même comportement que Git sur un dépôt sur disque**, fichiers d'état internes compris. En cas de doute, observer Git dans un test, ne pas supposer.
4. **Rien n'échoue en silence.** Voir la section suivante.
5. **Toute donnée d'un dépôt ou d'un serveur est hostile.** Aucune allocation fondée sur une taille annoncée, aucune récursion non bornée, aucun chemin non validé.
6. **Aucun secret** dans le code, les tests, les logs, les messages d'exception ou les issues. Ce dépôt est public.
7. **La sécurité passe avant la performance.** La détection de collision SHA-1 n'est pas désactivable.

## Fonctions non prises en charge

Pour toute fonction de Git connue mais non implémentée :

- **Erreur explicite** : lever `GitFeatureNotSupportedException` avant toute modification du dépôt, des fichiers ou du serveur.
- **Propriété à côté de la méthode** : `IsFetchSupported` à côté de `FetchAsync`. Elle ne fait ni accès réseau ni lecture coûteuse, et ne lève pas d'exception.
- **Option si la fonction est facultative** : `GitRepositoryOptions`, passé à la création du point d'entrée, permet de choisir entre erreur (par défaut) et ignorer.
- **Test** : couvrir la propriété, l'erreur, l'absence de modification et le mode « ignorer ».

Le tableau de la section 1 de `docs/plan.md` indique quelles fonctions sont facultatives. Le mettre à jour quand une fonction est ajoutée ou découverte.

## Démarrer une étape

1. Choisir une étape ouverte dont toutes les dépendances sont fermées. Ne pas commencer une étape sans demande du mainteneur.
2. Lire l'issue en entier et les sections du plan concernées.
3. Partir de `main` à jour et créer la branche.
4. Si l'étape se révèle fausse ou trop grande, le signaler dans l'issue avant de changer le périmètre.

## Branches

Format : `<type>/<version cible>/<nom>`

- `type` : `features` ou `bugfixes`
- `version cible` : version dans laquelle on espère intégrer la pull request, actuellement `1.0.0`
- `nom` : but de la branche, en minuscules avec des tirets

Exemples : `features/1.0.0/object-id`, `bugfixes/1.0.0/pack-trailer`.

Cette convention prime sur tout nom de branche proposé par un outil.

## Pull requests

- Une étape donne une pull request vers `main`, tests compris.
- Le corps contient `Closes #<numéro>` et suit le modèle du dépôt.
- La fusion se fait en squash : le titre devient le message du commit. Il décrit le résultat, en français, à l'indicatif présent (« Ajoute le type ObjectId »).
- Seul le mainteneur fusionne.
- Ne jamais désactiver ni ignorer un test pour obtenir une CI verte.

## Code

- Cible unique : `net11.0`. Nullable activé, avertissements en erreurs, compatible trimming et AOT.
- `Core` ne connaît ni HTTP ni les identifiants de connexion. `Client` dépend de `Core`, jamais l'inverse.
- Méthodes asynchrones avec `CancellationToken`. Analyse sur `Span<byte>`, flux avec `System.IO.Pipelines`.
- Les chemins et noms de références Git sont des octets, pas forcément de l'UTF-8 valide.
- `ZLibStream` lit au-delà de la fin d'un objet : utiliser `ZLibDecoder` pour les packs.
- Ne pas ajouter d'abstraction pour un futur serveur ou une future CLI.
- Toute nouvelle dépendance NuGet se justifie dans la pull request.

## Langues

- Anglais : code, commentaires, documentation de l'API, messages d'exception, README.
- Français : plan, issues, pull requests, messages de commit.

## Tests

- **Unitaires** : formats, cas limites, entrées invalides.
- **Croisés** : GitEngineSharp écrit et Git vérifie, puis l'inverse.
- **Fuzzing** : pour tout analyseur de données externes.
- Isoler Git de la configuration de la machine : `GIT_CONFIG_NOSYSTEM=1`, `GIT_CONFIG_GLOBAL` vers un fichier vide, identité et dates fixes.
- Aucun accès réseau externe dans les tests des pull requests.

Les commandes de build et de test seront ajoutées ici par l'étape 1.1.
