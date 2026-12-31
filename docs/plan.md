# GitEngineSharp : conception et plan

Rédigé le 31 décembre 2026.

Ce document décrit la conception et les décisions. Le travail à faire est suivi dans les issues du [jalon 1.0.0](https://github.com/mgrosperrin/gitenginesharp/milestone/1) : une issue par lot, une sous-issue par étape, avec leurs dépendances. Les règles de contribution sont dans `AGENTS.md`.

## 1. Objectif

Une bibliothèque cliente Git écrite entièrement en .NET. Elle ne dépend que de .NET 11 : aucun binaire natif embarqué, aucun appel à un `git` ou un `ssh` installé.

La cible est la bibliothèque complète, version 1.0. Trois usages servent à vérifier que le périmètre est suffisant :

| Usage | Ce qu'il demande au moteur |
|---|---|
| **Génération d'applications** : publier du code généré sans rien écrire sur le disque | Commit en mémoire, push |
| **Calcul de version** à partir de l'historique, comme GitVersion | Tags, branches, parcours de l'historique, base commune, distance entre commits |
| **Gestion du travail** : mettre à jour la branche courante par rapport à `main` | Fetch, copie de travail, fusion, regroupement de commits, rebase, conflits, push forcé protégé |

La bibliothèque fournit les fonctions Git. Les règles propres à chaque application, comme le calcul du numéro de version, restent dans l'application.

### Hors périmètre

- La CLI Git et un serveur Git. Le découpage ne les empêche pas, mais aucun code ni aucune abstraction n'est ajouté en prévision.
- L'exécution de programmes externes : hooks, filtres `clean`/`smudge`, credential helpers, pilotes de diff ou de merge. Les lancer réintroduirait une dépendance à la machine. Ce choix vaut pour le moment et pourra être revu.
- Git LFS, qui est un protocole distinct de Git.

Quand une opération dépend d'un de ces éléments, elle échoue par défaut avec une erreur explicite (voir ci-dessous).

### Ce que veut dire « 100 % compatible »

Pour chaque fonction livrée :

1. ce que GitEngineSharp écrit est accepté par le Git officiel, `git fsck --strict` compris ;
2. ce que le Git officiel écrit est lu correctement ;
3. à contenu égal, les identifiants d'objets sont identiques ;
4. **un dépôt sur disque est utilisé comme le ferait Git**, fichiers d'état internes compris : `ORIG_HEAD`, `FETCH_HEAD`, `MERGE_HEAD`, `MERGE_MSG`, reflogs, état d'un rebase ou d'un cherry-pick en cours. Une opération commencée par un outil peut être terminée par l'autre ;
5. une fonction non prise en charge produit une erreur explicite, jamais un résultat approximatif, sauf si l'application a demandé de l'ignorer.

Les packs ne seront pas identiques octet par octet à ceux de Git : le format ne l'impose pas.

### Fonctions non prises en charge : échouer clairement

Rien ne doit laisser croire qu'une opération a réussi si une partie a été ignorée. Le mécanisme a trois éléments.

**1. Une erreur explicite.** `GitFeatureNotSupportedException` indique la fonction en cause, ce qui l'a révélée (fichier, clé de configuration, URL) et, si possible, quoi faire. Elle est levée **avant toute modification** du dépôt, de la copie de travail ou du serveur. Elle ne concerne que les opérations qui en dépendent : un dépôt dont l'origine est en SSH s'ouvre et se lit normalement.

**2. Une propriété à côté de chaque méthode concernée.** L'application sait ainsi, avant d'appeler, si l'opération est prise en charge dans ce dépôt :

```csharp
if (remote.IsFetchSupported)          // false si l'origine est en SSH
    await remote.FetchAsync(ct);
```

- La propriété tient compte de la configuration du dépôt et des options choisies.
- Elle ne fait ni accès réseau ni parcours de fichiers, et ne lève pas d'exception.
- `false` garantit que l'appel échouera. `true` signifie qu'aucun obstacle n'est connu : un checkout peut encore découvrir un fichier LFS dans le commit demandé, et échouera alors avant toute modification.

**3. Une option pour les fonctions facultatives.** Elle se choisit à la création du point d'entrée : ouverture, création ou clone d'un dépôt, ou client distant en mémoire.

```csharp
await using var repository = await GitRepository.OpenAsync(path, new GitRepositoryOptions
{
    Lfs = GitUnsupportedFeatureBehavior.Ignore,    // Error par défaut
    Hooks = GitUnsupportedFeatureBehavior.Ignore,
}, ct);
```

Une fonction est facultative si l'opération garde un sens sans elle. Dans le mode « ignorer », la bibliothèque agit comme si la fonction n'était pas configurée.

| Situation | Opérations concernées | Facultative | Si ignorée |
|---|---|---|---|
| Origine en SSH, en `git://` ou via un programme d'aide (URL évaluée après `insteadOf`, `pushInsteadOf` et `pushurl`) | Fetch, clone, push | Non | |
| Git LFS (`filter=lfs`), même si LFS n'est pas installé | Checkout, ajout, commit en mémoire | **Oui** | Le contenu est lu et écrit tel quel : pointeur au checkout, fichier complet stocké dans Git à l'ajout |
| Autre filtre externe | Checkout, ajout | **Oui** | Contenu non transformé, même si le filtre est déclaré obligatoire |
| Hook actif que l'opération devrait déclencher | Commit, fusion, rebase, checkout, push | **Oui** | Hook non exécuté |
| Pilote de diff ou de merge externe | Diff, fusion, rebase | **Oui** | Moteur interne utilisé |
| Signature exigée sans fonction de signature fournie | Commit, tag, rebase | **Oui** | Objet créé sans signature |
| Références de remplacement (`refs/replace`) | Lecture de l'historique | **Oui** | Objets d'origine utilisés |
| Clone partiel, *sparse checkout*, index partagé ou partiel | Celles dont le résultat en dépend | Non | |
| Instruction de rebase non prise en charge, comme `exec` | Reprise du rebase | Non | |
| Extension ou version de format inconnue | Ouverture du dépôt | Non | |

Trois précisions :

- Lire un objet brut par son identifiant rend toujours son contenu exact, y compris un pointeur LFS : c'est bien ce que Git a stocké.
- Une option qui ne fait qu'accélérer Git, comme `fsmonitor`, est ignorée sans erreur, car le résultat reste le même. Une clé de configuration inconnue est ignorée, comme dans Git.
- Ignorer LFS à l'ajout peut faire entrer de gros fichiers dans l'historique. La documentation de l'option doit le signaler.

Au début de chaque lot, les options de Git qui touchent aux fonctions livrées sont recensées. Chacune est soit prise en charge, soit signalée par une erreur, soit classée sans effet sur le résultat. Un test couvre chaque cas d'erreur.

## 2. Décisions

| Sujet | Décision |
|---|---|
| Plateforme | `net11.0` uniquement |
| Packages | `GitEngineSharp.Core` et `GitEngineSharp.Client` |
| Transport | HTTPS avec jeton d'abord ; SSH plus tard, derrière la même abstraction |
| Périmètre de référence | La version 1.0 ; les lots ne fixent qu'un ordre de construction |
| Forges testées | GitHub et Azure DevOps |
| Hooks, filtres externes, Git LFS | Exclus pour le moment : erreur par défaut, ignorables par option |
| Suivi du travail | Issues GitHub : lots, étapes et dépendances |
| Branches | `<type>/<version cible>/<nom>`, avec `features` ou `bugfixes` |
| Dépôt sur disque | Même comportement que Git, fichiers d'état internes compris |
| Stash, sous-modules, *worktrees* | Inclus dans la version 1.0 |
| Hachage | SHA-1 et SHA-256 prévus dès le type `ObjectId` |
| Git officiel | Référence dans les tests, jamais utilisé à l'exécution |
| Licence | MIT, déjà en place |

SHA-256 est prévu dès le départ car Git annonce qu'il deviendra le format par défaut des nouveaux dépôts dans Git 3.0, tout comme `reftable` pour les références. L'ajouter après coup imposerait de changer un type public présent partout.

### Licence : une règle à respecter

Git est sous GPLv2, GitEngineSharp sous MIT. Traduire du code de Git en C# risquerait de soumettre la bibliothèque à la GPL. Donc :

- on implémente à partir des **spécifications** (`gitformat-*`, `gitprotocol-*`) et du **comportement observé** ;
- le code de Git peut être lu pour lever une ambiguïté, mais il n'est ni copié ni transposé ;
- les tests de Git servent à recenser les cas à couvrir ; nos tests sont réécrits ;
- le moteur de diff de Git, `xdiff`, est sous LGPL : même règle ;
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

### Dépôt en mémoire et dépôt sur disque

Les objets et les références sont lus à travers deux abstractions, chacune avec une version en mémoire et une version sur disque. L'historique, la base commune, la fusion et le rebase s'appuient dessus : ils fonctionnent donc aussi **sans copie de travail**. Seuls l'index, le status et le checkout exigent un disque.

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
| Checkout hors du dépôt via un lien symbolique | Vérification de chaque dossier parent avant écriture |
| Perte de travail local | Checkout, fusion et rebase refusés s'ils écrasent des modifications non enregistrées |
| Push forcé qui efface le travail d'un autre | Toujours lié à l'état attendu de la branche ; pas de push forcé sans condition |
| Sous-module hostile (nom, chemin ou URL piégés) | Noms et chemins validés, URL limitées aux transports autorisés, profondeur d'imbrication bornée |
| Jeton envoyé au serveur d'un sous-module | Identifiants demandés à l'application pour chaque origine, jamais réutilisés d'une origine à l'autre |
| Configuration hostile d'un dépôt | Aucun programme lancé ; propriétaire du dépôt vérifié, comme `safe.directory` |
| Texte hostile du serveur | Messages exposés comme données non fiables, caractères de contrôle neutralisés |

Le SHA-1 rapide de .NET est réservé aux sommes de contrôle des packs, qui ne servent pas à identifier un objet. Git autorise la même distinction.

## 6. Performance

- Lecture et écriture en flux avec `System.IO.Pipelines` : un push ne garde jamais le pack entier en mémoire.
- `ObjectId` est une structure sans allocation ; tampons issus d'`ArrayPool` ; analyse sur `Span<byte>`.
- Compression en parallèle des objets volumineux si les mesures le justifient.
- Les deltas ne sont pas produits au lot 1 : le protocole ne les exige pas. Le pack est plus gros mais valide.
- Le parcours de l'historique utilise le `commit-graph` de Git quand il est présent.

Mesures avec BenchmarkDotNet : push de 100 fichiers, de 10 000 petits fichiers et d'un fichier de 500 Mo ; parcours de 100 000 commits ; status sur 50 000 fichiers. Le premier relevé sert de référence. Les objectifs chiffrés seront fixés ensuite, en comparant à `git` et à LibGit2Sharp dans le seul projet de benchmark.

En cas de conflit entre vitesse et sécurité, la sécurité l'emporte : la détection de collision n'est pas désactivable.

## 7. Périmètre de la version 1.0 et lots

Chaque lot donne une préversion NuGet utilisable (`1.0.0-alpha.1`, `1.0.0-alpha.2`…), mais seule la version 1.0.0 couvre les trois usages de façon stable.

| Lot | Issue | Contenu | Terminé quand |
|---|---|---|---|
| **1. Créer et pousser** | [#2](https://github.com/mgrosperrin/gitenginesharp/issues/2) | Objets Git, commit en mémoire, écriture de pack et push HTTPS. | Une application publie deux versions successives sur un vrai serveur, sans rien écrire sur le disque. |
| **2. Lire et parcourir** | [#3](https://github.com/mgrosperrin/gitenginesharp/issues/3) | Fetch et clone en mémoire, lecture de packs, tags, historique et base commune. | On modifie un seul fichier d'un dépôt distant et on le pousse, sans disque. |
| **3. Dépôt sur disque** | [#4](https://github.com/mgrosperrin/gitenginesharp/issues/4) | Configuration, objets, références, reflog et verrous, avec le même comportement que Git. | Git et GitEngineSharp utilisent tour à tour le même dépôt. |
| **4. Copie de travail** | [#5](https://github.com/mgrosperrin/gitenginesharp/issues/5) | Index, status, checkout, worktrees et règles de fichiers. | Le status est le même que celui de Git sur les dépôts de test. |
| **5. Comparer et fusionner** | [#6](https://github.com/mgrosperrin/gitenginesharp/issues/6) | Diff, renommages, fusion à trois voies et conflits. | Les arbres et les conflits sont ceux de Git sur le corpus de fusions. |
| **6. Réécrire l'historique** | [#7](https://github.com/mgrosperrin/gitenginesharp/issues/7) | Cherry-pick, revert, regroupement de commits, rebase et stash. | Les arbres sont ceux de Git sur le corpus de rebases, conflits compris. |
| **7. Sous-modules** | [#8](https://github.com/mgrosperrin/gitenginesharp/issues/8) | Ajout, mise à jour, status et fusion des sous-modules. | Git et GitEngineSharp gèrent tour à tour les mêmes sous-modules, imbriqués compris. |
| **8. Stabiliser et publier la 1.0.0** | [#9](https://github.com/mgrosperrin/gitenginesharp/issues/9) | Performance, sécurité, documentation et API définitive. | Les trois usages ont chacun un exemple complet testé en CI, et la version 1.0.0 est publiée. |

Le contenu détaillé, les critères de fin et les dépendances de chaque étape sont dans les sous-issues. Une étape correspond à une pull request, tests compris. Les dépendances entre étapes priment sur l'ordre des lots : une étape du lot 5 peut commencer tôt si rien ne la bloque.

Le calcul de version est couvert par l'étape 3.9 ([#37](https://github.com/mgrosperrin/gitenginesharp/issues/37)), la gestion du travail par l'étape 6.8 ([#61](https://github.com/mgrosperrin/gitenginesharp/issues/61)).

### Points de conception propres à certains lots

- **Lot 1** : l'application fournit l'arborescence complète à chaque version, tous les fichiers sont renvoyés, et une version identique crée quand même un commit. L'étape 2.8 ([#27](https://github.com/mgrosperrin/gitenginesharp/issues/27)) lève ces trois limites.
- **Lot 2** : un historique tronqué est signalé. Beaucoup de CI ne récupèrent que les derniers commits, ce qui donnerait un numéro de version faux sans avertissement.
- **Lot 6** : rebase et cherry-pick existent aussi en mémoire. L'application peut savoir s'il y aura un conflit avant de toucher à la copie de travail.
- **Lot 7** : jusqu'à ce lot, une opération qui devrait mettre à jour un sous-module échoue avec une erreur explicite.
- **Signature** : création et vérification passent par des fonctions fournies par l'application, puisque lancer `gpg` est exclu.

### Après la version 1.0

SSH, clone partiel, *sparse checkout*, hooks, filtres et Git LFS si le besoin se confirme.

## 8. Stratégie de test

1. **Unitaires** : formats, cas limites, entrées invalides.
2. **Croisés** : GitEngineSharp écrit et Git vérifie, puis l'inverse, sur la plus ancienne version de Git retenue et la plus récente.
3. **Fuzzing** : aucune entrée ne doit provoquer de boucle, de plantage ou d'allocation non bornée.
4. **Forges réelles** : GitHub et Azure DevOps, en exécution planifiée sur des dépôts dédiés, hors des pull requests pour ne pas exposer de jeton.
5. **Scénarios** : un exemple par usage (génération, version, gestion du travail), exécuté en CI dès que son dernier lot est livré.
6. **Erreurs explicites** : pour chaque ligne du tableau de la section 1, un test de la propriété, de l'erreur, de l'absence de modification et du mode « ignorer ».
7. **Reprise croisée** : une opération arrêtée sur conflit par un outil est terminée par l'autre, dans les deux sens.

## 9. Risques

| Risque | Réponse |
|---|---|
| `sha1dc` en C# trop lent | Mesurer dès l'étape 1.2 ; vectoriser la vérification ; hacher plusieurs objets en parallèle |
| Écarts de comportement entre forges | Tests sur de vraies forges avant la première préversion |
| Fusions différentes de celles de Git | Corpus de fusions réelles rejouées par les deux moteurs ; tout écart bloque la CI |
| Fichiers d'état du rebase modifiés par une nouvelle version de Git | Tests croisés sur la version la plus récente ; état inconnu refusé |
| Azure DevOps sans protocole v2 (non vérifié) | Protocole d'origine pris en charge dès le lot 2 |
| Contamination par la GPL | Règle de la section 2, rappelée dans `AGENTS.md` et `CONTRIBUTING.md` et vérifiée en revue |
| Ampleur de « 100 % compatible » | Compatibilité garantie par fonction livrée, avec un tableau public des fonctions prises en charge |
