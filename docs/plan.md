# GitEngineSharp : conception et plan

Statut : proposition, à valider avant d'écrire du code. Rédigé le 31 décembre 2026.

## 1. Objectif

Une bibliothèque cliente Git écrite entièrement en .NET. Elle ne dépend que de .NET 11 : aucun binaire natif embarqué, aucun appel à un `git` ou un `ssh` installé.

Premier usage visé : une application génère le code d'une autre application, en fait un commit et le pousse vers un dépôt distant, sans rien écrire sur le disque.

### Hors périmètre

- La CLI Git et un serveur Git. Le découpage ne les empêche pas, mais aucun code ni aucune abstraction n'est ajouté en prévision.
- L'exécution de programmes externes : hooks, filtres `clean`/`smudge`, credential helpers, pilotes de diff ou de merge. Les lancer réintroduirait une dépendance à la machine.
- Git LFS, qui est un protocole distinct de Git.

### Ce que veut dire « 100 % compatible »

Pour chaque fonction livrée :

1. ce que GitEngineSharp écrit est accepté par le Git officiel, `git fsck --strict` compris ;
2. ce que le Git officiel écrit est lu correctement ;
3. à contenu égal, les identifiants d'objets sont identiques ;
4. une fonction non prise en charge produit une erreur explicite, jamais un résultat approximatif. Un dépôt qui déclare une extension inconnue est refusé, comme l'exige la spécification.

Les packs ne seront pas identiques octet par octet à ceux de Git : le format ne l'impose pas.

## 2. Décisions

| Sujet | Décision |
|---|---|
| Plateforme | `net11.0` uniquement |
| Packages | `GitEngineSharp.Core` et `GitEngineSharp.Client` |
| Transport | HTTPS avec jeton d'abord ; SSH plus tard, derrière la même abstraction |
| Ordre | Créer et pousser, puis lire, puis disque, copie de travail et fusion |
| Hachage | SHA-1 et SHA-256 prévus dès le type `ObjectId` |
| Git officiel | Référence dans les tests, jamais utilisé à l'exécution |
| Licence | MIT, déjà en place |

SHA-256 est prévu dès le départ car Git annonce qu'il deviendra le format par défaut des nouveaux dépôts dans Git 3.0, tout comme `reftable` pour les références. L'ajouter après coup imposerait de changer un type public présent partout.

### Licence : une règle à respecter

Git est sous GPLv2, GitEngineSharp sous MIT. Traduire du code de Git en C# risquerait de soumettre la bibliothèque à la GPL. Donc :

- on implémente à partir des **spécifications** (`gitformat-*`, `gitprotocol-*`) et du **comportement observé** ;
- le code de Git peut être lu pour lever une ambiguïté, mais il n'est ni copié ni transposé ;
- les tests de Git servent à recenser les cas à couvrir ; nos tests sont réécrits ;
- exception : `sha1dc`, le détecteur de collisions utilisé par Git, est sous MIT. Il peut être porté en conservant sa notice.

## 3. Ce qui a été vérifié

Essais faits avec le SDK .NET 11.0.101, Git 2.43.0 et les sources de Git (`b8df996`).

| Question | Résultat | Conséquence |
|---|---|---|
| Lire un objet compressé dans un pack | `ZLibDecoder` rend le nombre exact d'octets consommés | Base du lecteur de packs |
| Utiliser `ZLibStream` à la place | Pendant la lecture, il dépasse la fin de l'objet (5 057 octets lus pour 5 011) | Écarté pour les packs |
| Pousser un commit dont le parent n'est que sur le serveur | Accepté, avec `receive.fsckObjects` actif | Le lot 1 fonctionne sans fetch |
| Pousser alors que la branche a bougé | Refusé par le serveur (`ng`) | Aucun écrasement silencieux |
| Débit SHA-1 de .NET sur cette machine | Environ 1 070 Mo/s | Point de comparaison pour la version avec détection |
| Identifiants sur NuGet | Aucun des deux n'est publié | Noms utilisables à ce jour |

Le troisième résultat est le plus important. Le serveur annonce l'identifiant du dernier commit au début du push. Une application qui régénère **toute** l'arborescence peut donc publier une nouvelle version sans rien télécharger. En revanche, modifier **quelques fichiers** d'un dépôt existant demande de lire l'arborescence : c'est le lot 2.

Non vérifiés à ce stade : le comportement précis de chaque forge et le débit d'un `sha1dc` écrit en C#.

## 4. Architecture

```
GitEngineSharp.Client     API publique : commit, push, puis fetch, clone…
        │                 Transport HTTPS et authentification
        ▼
GitEngineSharp.Core       Objets, hachage, packs, références, pkt-line,
                          messages du protocole. Aucun accès réseau.
```

`Core` ne connaît ni HTTP ni les identifiants de connexion. C'est ce qui permettrait à un autre projet de le réutiliser.

### Transport

Une connexion ouvre un échange avec un service Git (`git-receive-pack` ou `git-upload-pack`) et rend l'annonce du serveur. Elle envoie ensuite une requête et rend la réponse sous forme de flux.

```csharp
public interface IGitTransport
{
    ValueTask<IGitConnection> ConnectAsync(
        GitService service, CancellationToken cancellationToken);
}

public interface IGitConnection : IAsyncDisposable
{
    PipeReader Advertisement { get; }

    ValueTask<PipeReader> ExchangeAsync(
        Func<PipeWriter, CancellationToken, ValueTask> writeRequest,
        CancellationToken cancellationToken);
}
```

HTTP fait une requête par échange ; SSH garderait un canal ouvert. Le contrat est vérifié dès le lot 1 par deux implémentations : HTTPS et un transport de test en mémoire. Il reste interne jusqu'à l'arrivée de SSH, pour ne pas figer trop tôt une API publique.

### API visée pour le lot 1

Esquisse, à ajuster pendant l'implémentation :

```csharp
await using var remote = GitRemote.Https(
    new Uri("https://git.example.com/equipe/application.git"),
    GitCredentials.Basic("utilisateur", jeton));

var tree = new GitTreeBuilder();
tree.AddFile("README.md", "# Mon application"u8);
tree.AddFile("src/Program.cs", contenu);
tree.AddFile("build.sh", script, GitFileMode.Executable);

GitBranchTip tip = await remote.GetBranchAsync("main", ct);

GitCommit commit = GitCommit.Create(
    tree, message: "Version générée", author: auteur, parent: tip.CommitId);

GitPushResult result = await remote.PushAsync(commit, tip, ct);
```

- `tip` porte l'état attendu de la branche, ou son absence. Si elle a changé entre-temps, le résultat l'indique et rien n'est écrasé.
- Un refus du serveur est un **résultat** (`Rejected`, avec la raison). Une panne réseau ou une réponse invalide est une **exception**.
- Si la connexion coupe après l'envoi, l'état est inconnu. La bibliothèque le signale et ne rejoue pas l'envoi d'elle-même.

## 5. Sécurité

Tout ce qui vient du réseau ou d'un dépôt est considéré comme hostile.

| Risque | Mesure |
|---|---|
| Collision SHA-1 (SHAttered) | Détection `sha1dc` pour tout identifiant d'objet ; échec si une collision est détectée |
| Bombe de décompression | Limites configurables ; aucune allocation fondée sur une taille annoncée |
| Deltas cycliques ou trop profonds | Résolution itérative, détection de cycle, profondeur bornée |
| Chemins dangereux (`..`, `.git` et ses variantes NTFS et HFS+) | Refus à la création de l'arbre, puis au checkout |
| Injection dans un commit | Refus des caractères `<`, `>`, NUL et saut de ligne dans les noms et e-mails |
| Fuite du jeton | Jamais dans les logs, les exceptions ou `ToString()` ; envoyé uniquement à l'origine configurée |
| Redirection malveillante | Suivie sur la première requête seulement ; jamais de HTTPS vers HTTP ; pas de jeton vers une autre origine |
| Connexion en clair | HTTP refusé par défaut |
| Texte hostile du serveur | Messages exposés comme données non fiables, caractères de contrôle neutralisés |

Le SHA-1 rapide de .NET est réservé aux sommes de contrôle des packs, qui ne servent pas à identifier un objet. Git autorise la même distinction.

## 6. Performance

- Lecture et écriture en flux avec `System.IO.Pipelines` : un push ne garde jamais le pack entier en mémoire.
- `ObjectId` est une structure sans allocation ; tampons issus d'`ArrayPool` ; analyse sur `Span<byte>`.
- Compression en parallèle des objets volumineux si les mesures le justifient.
- Les deltas ne sont pas produits au lot 1 : le protocole ne les exige pas. Le pack est plus gros mais valide.

Mesures avec BenchmarkDotNet sur trois jeux : 100 fichiers, 10 000 petits fichiers, un fichier de 500 Mo. Le premier relevé sert de référence. Les objectifs chiffrés seront fixés ensuite, en comparant à `git` et à LibGit2Sharp dans le seul projet de benchmark.

En cas de conflit entre vitesse et sécurité, la sécurité l'emporte : la détection de collision n'est pas désactivable.

## 7. Lots

Chaque lot donne une préversion NuGet utilisable.

| Lot | Contenu | Terminé quand |
|---|---|---|
| **1. Créer et pousser** (0.1) | Objets, commit en mémoire, écriture de pack, push HTTPS | Une application publie deux versions successives sur un vrai serveur, sans disque |
| **2. Lire** (0.2) | Protocole v2, fetch et clone en mémoire, avec historique limité si besoin, lecture de packs et deltas, historique | On modifie un seul fichier d'un dépôt existant et on le pousse |
| **3. Dépôt sur disque** (0.3) | Objets libres, index de packs, références (fichiers et `reftable`), configuration, verrous | `git` et GitEngineSharp utilisent tour à tour le même dépôt |
| **4. Copie de travail** (0.4) | Index, status, checkout, `.gitignore`, `.gitattributes` | Même `status` que Git sur les dépôts de test |
| **5. Comparer et fusionner** (0.5) | Diff, base commune, fusion à trois voies, conflits | Mêmes arbres que Git sur le corpus de fusions |
| **6. Stabiliser** (1.0) | API figée, deltas à l'écriture, documentation, revue de sécurité | Aucun changement d'API entre deux préversions |

Ensuite, selon le besoin : SSH, signature des commits, sous-modules, clone partiel.

## 8. Lot 1 en détail

Chaque étape correspond à une pull request, tests compris.

### 1.1 Socle
- Solution, deux bibliothèques, projets de tests et de benchmark.
- `Directory.Build.props` : nullable, avertissements en erreurs, analyseurs, compatibilité trimming et AOT.
- CI sur Linux, Windows et macOS : build, tests, création des packages.
- **Test de garde** : la CI échoue si un package contient un binaire natif, ou si le code livré utilise `Process` ou un `DllImport`.

### 1.2 Identifiants et hachage
- `ObjectId` (SHA-1 et SHA-256), conversion hexadécimale, comparaison.
- Portage de `sha1dc` avec sa notice de licence.
- Tests : vecteurs officiels, et détection sur les deux PDF SHAttered.

### 1.3 Objets
- Blob, tree, commit : écriture et lecture.
- Ordre de tri propre aux arbres Git (un dossier se compare comme si son nom finissait par `/`), modes de fichiers, dates et fuseaux.
- Conservation des en-têtes inconnus d'un commit, sans quoi son identifiant changerait.
- Tests : identifiants comparés à `git hash-object`, `git mktree` et `git commit-tree`.

### 1.4 Construction en mémoire
- `GitTreeBuilder` : dossiers imbriqués, validation des chemins, conflits fichier/dossier.
- Contenu fourni en mémoire ou en flux rejouable. La taille doit être connue avant l'écriture, car elle fait partie de l'identifiant.
- Déduplication des contenus identiques.

### 1.5 Écriture de pack
- Pack version 2 sans deltas, en flux, avec somme de contrôle finale.
- Tests : `git index-pack --strict`, pack vide, objet vide, objet de plus de 4 Go (exécution planifiée).

### 1.6 Protocole
- `pkt-line`, annonce des références, capacités, `report-status`, `side-band-64k`.
- Le push utilise le protocole v0/v1 : `receive-pack` n'implémente pas la v2.
- Capacités demandées uniquement si le serveur les annonce ; `atomic` dès que plusieurs références sont poussées.
- Tests de fuzzing sur tous les analyseurs.

### 1.7 HTTPS
- `HttpClient` fourni par l'application ou créé par la bibliothèque.
- Authentification `Basic` et `Bearer`, redirections selon la section 5, envoi en flux.
- Tests : 401, 403, 404, redirections, coupure en cours d'envoi, annulation.

### 1.8 API cliente et publication
- `GitRemote`, `GetBranchAsync`, `PushAsync`, création et mise à jour de branche.
- Tests de bout en bout avec `git http-backend` : dépôt vide, deuxième version, branche déplacée, refus par un hook, dépôt SHA-256.
- README avec un exemple exécuté en CI.
- Publication sur NuGet par *trusted publishing*, donc sans clé d'API stockée, déclenchée par un tag.

Ordre : 1.1 → 1.2 → 1.3, puis 1.4, 1.5 et 1.6 en parallèle, puis 1.7 et 1.8.

### Limites assumées du lot 1
- L'application fournit l'arborescence **complète** à chaque version ; un fichier absent est donc supprimé.
- Tous les fichiers sont renvoyés à chaque push, même inchangés.
- Une version identique à la précédente crée quand même un commit, car l'arbre distant n'est pas lu.

Le lot 2 lève ces trois limites.

## 9. Stratégie de test

1. **Unitaires** : formats, cas limites, entrées invalides.
2. **Croisés** : GitEngineSharp écrit et Git vérifie, puis l'inverse, sur la plus ancienne version de Git retenue et la plus récente.
3. **Fuzzing** : aucune entrée ne doit provoquer de boucle, de plantage ou d'allocation non bornée.
4. **Forges réelles** : exécution planifiée sur des dépôts dédiés, hors des pull requests pour ne pas exposer de jeton.

## 10. Risques

| Risque | Réponse |
|---|---|
| `sha1dc` en C# trop lent | Mesurer dès l'étape 1.2 ; vectoriser la vérification ; hacher plusieurs objets en parallèle |
| Écarts de comportement entre forges | Tests sur de vraies forges avant la version 0.1 |
| Contamination par la GPL | Règle de la section 2, rappelée dans `CONTRIBUTING.md` et vérifiée en revue |
| Ampleur de « 100 % compatible » | Compatibilité garantie par fonction livrée, avec un tableau public des fonctions prises en charge |

## 11. Points à trancher

1. **Forges à tester en priorité** : GitHub, GitLab, Azure DevOps, autre ? Hypothèse retenue : GitHub et GitLab.
2. **Arborescence complète au lot 1** : est-ce suffisant pour l'application de génération ? Sinon, une partie du lot 2 passe avant la version 0.1.
3. **Programmes externes** (hooks, filtres) : confirmer qu'ils restent exclus. C'est la seule limite volontaire à la compatibilité avec Git sur une copie de travail.
