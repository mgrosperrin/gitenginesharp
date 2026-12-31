# GitEngineSharp : conception et plan

Statut : proposition, à valider avant d'écrire du code. Rédigé le 31 décembre 2026.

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

Quand une opération dépend d'un de ces éléments, elle échoue avec une erreur explicite (voir ci-dessous).

### Ce que veut dire « 100 % compatible »

Pour chaque fonction livrée :

1. ce que GitEngineSharp écrit est accepté par le Git officiel, `git fsck --strict` compris ;
2. ce que le Git officiel écrit est lu correctement ;
3. à contenu égal, les identifiants d'objets sont identiques ;
4. **un dépôt sur disque est utilisé comme le ferait Git**, fichiers d'état internes compris : `ORIG_HEAD`, `FETCH_HEAD`, `MERGE_HEAD`, `MERGE_MSG`, reflogs, état d'un rebase ou d'un cherry-pick en cours. Une opération commencée par un outil peut être terminée par l'autre ;
5. une fonction non prise en charge produit une erreur explicite, jamais un résultat approximatif.

Les packs ne seront pas identiques octet par octet à ceux de Git : le format ne l'impose pas.

### Fonctions non prises en charge : échouer clairement

Rien ne doit laisser croire qu'une opération a réussi si une partie a été ignorée.

- L'erreur est une exception dédiée, `GitFeatureNotSupportedException`. Elle indique la fonction en cause, ce qui l'a révélée (fichier, clé de configuration, URL) et, si possible, quoi faire.
- Elle est levée **avant toute modification** du dépôt, de la copie de travail ou du serveur.
- Elle ne concerne que les opérations qui en dépendent. Un dépôt dont l'origine est en SSH s'ouvre et son historique se lit normalement ; seuls fetch et push échouent.

| Situation | Comportement |
|---|---|
| Origine en SSH (`ssh://` ou `git@hôte:chemin`), en `git://` ou via un programme d'aide | Erreur au fetch, au clone et au push. L'URL est évaluée après application de `insteadOf`, `pushInsteadOf` et `pushurl` |
| Fichier géré par Git LFS (`filter=lfs`) | Erreur au checkout, à l'ajout et au commit en mémoire, **même si LFS n'est pas installé**. Git laisserait dans ce cas un fichier pointeur sans rien dire |
| Autre filtre, pilote de diff ou de merge externe configuré | Erreur sur les opérations concernées |
| Hook actif que l'opération devrait déclencher | Erreur, sauf si l'application demande explicitement d'ignorer les hooks |
| Signature exigée sans fonction de signature fournie | Erreur au commit |
| Clone partiel, *sparse checkout*, références de remplacement (`refs/replace`) | Erreur sur les opérations dont le résultat en dépend |
| Extension de dépôt inconnue ou version de format inconnue | Dépôt refusé à l'ouverture, comme l'exige la spécification |

Deux précisions :

- Lire un objet brut par son identifiant rend toujours son contenu exact, y compris un pointeur LFS : c'est bien ce que Git a stocké.
- Une option qui ne fait qu'accélérer Git, comme `fsmonitor`, peut être ignorée, car le résultat reste le même. Une clé de configuration inconnue est ignorée, comme dans Git.

Au début de chaque lot, les options de Git qui touchent aux fonctions livrées sont recensées. Chacune est soit prise en charge, soit signalée par une erreur, soit classée sans effet sur le résultat. Un test couvre chaque cas d'erreur.

## 2. Décisions

| Sujet | Décision |
|---|---|
| Plateforme | `net11.0` uniquement |
| Packages | `GitEngineSharp.Core` et `GitEngineSharp.Client` |
| Transport | HTTPS avec jeton d'abord ; SSH plus tard, derrière la même abstraction |
| Périmètre de référence | La version 1.0 ; les lots ne fixent qu'un ordre de construction |
| Forges testées | GitHub et Azure DevOps |
| Hooks et filtres externes | Exclus pour le moment, avec erreur explicite |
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

L'ordre des lots suit les dépendances techniques. Chacun donne une préversion NuGet utilisable, mais seule la version 1.0 couvre les trois usages de façon stable.

| Lot | Contenu | Terminé quand |
|---|---|---|
| **1. Créer et pousser** (0.1) | Objets, commit en mémoire, écriture de pack, push HTTPS | Une application publie deux versions successives sur un vrai serveur, sans disque |
| **2. Lire et parcourir** (0.2) | Fetch et clone en mémoire, lecture de packs et deltas, tags, historique, base commune | On modifie un seul fichier d'un dépôt distant et on le pousse |
| **3. Dépôt sur disque** (0.3) | Objets libres, index de packs, références, reflog, configuration, verrous | Git et GitEngineSharp utilisent tour à tour le même dépôt |
| **4. Copie de travail** (0.4) | Index, status, checkout, *worktrees*, `.gitignore`, `.gitattributes`, fins de ligne | Même status que Git sur les dépôts de test |
| **5. Comparer et fusionner** (0.5) | Diff, renommages, fusion à trois voies, conflits | Mêmes arbres et mêmes conflits que Git sur le corpus de fusions |
| **6. Réécrire l'historique** (0.6) | Cherry-pick, revert, regroupement de commits, rebase, stash, reprise après conflit | Mêmes arbres que Git sur le corpus de rebases, conflits compris |
| **7. Sous-modules** (0.7) | Ajout, initialisation, mise à jour, status, fusion | Git et GitEngineSharp gèrent tour à tour les mêmes sous-modules, imbriqués compris |
| **8. Stabiliser** (1.0) | API figée, deltas à l'écriture, documentation, revue de sécurité | Les trois usages ont chacun un exemple complet, testé en CI |

Le calcul de version est couvert à la fin du lot 3, la gestion du travail à la fin du lot 6.

### Lot 2 : lire et parcourir
- Fetch et clone, complets ou limités en profondeur.
- Protocole v2, avec repli sur le protocole d'origine pour les serveurs qui ne le proposent pas.
- Tags légers et annotés : lecture, création, push, suppression.
- Parcours par date, par ordre topologique ou en ne suivant que le premier parent ; bornes et filtre par chemin.
- Base commune entre deux commits, y compris quand il y en a plusieurs.
- Distance entre un commit et un tag, et tag le plus proche (équivalent de `git describe`).
- **Historique tronqué** : signalé explicitement. Beaucoup de CI ne récupèrent que les derniers commits, ce qui donnerait un numéro de version faux sans avertissement.
- Push forcé protégé, équivalent de `--force-with-lease`.

### Lot 3 : dépôt sur disque
- Création et ouverture, depuis la copie principale, un *worktree* ou un sous-module.
- Objets empruntés à un autre dépôt (`alternates`).
- `HEAD` détaché, fréquent en CI.
- Références en fichiers, `packed-refs` et `reftable` ; reflog écrit à chaque déplacement de branche.
- Lecture de la configuration système, utilisateur et dépôt, avec les inclusions.
- Relations de suivi entre branches locales et distantes.
- Verrous et écritures atomiques compatibles avec un Git exécuté en parallèle.

### Lot 4 : copie de travail
- Lecture et écriture de l'index, ajout et retrait de fichiers, commit depuis l'index.
- Changement de branche et `reset`, sans perte de modifications locales.
- *Worktrees* : création, liste, déplacement, verrouillage, suppression et nettoyage. Une branche déjà ouverte dans une copie de travail ne peut pas l'être dans une autre.
- Particularités de Windows et macOS : casse, liens symboliques, droit d'exécution, normalisation Unicode.

### Lot 5 : comparer et fusionner
- Diff entre arbres, index et copie de travail ; diff de texte.
- Détection des renommages, avec les seuils par défaut de Git.
- Fusion avec avance rapide, commit de fusion ou regroupement en un seul commit (`--squash`).
- Conflits exposés comme des données, et écrits dans l'index et les fichiers comme le fait Git.

### Lot 6 : réécrire l'historique
- Cherry-pick et revert.
- Rebase sur une autre branche, y compris avec `--onto`.
- Rebase piloté par une liste d'opérations fournie par l'application : garder, changer le message, regrouper, supprimer, réordonner.
- Commits déjà présents dans la branche cible ignorés, comme le fait Git.
- Arrêt sur conflit, puis reprise, saut du commit ou abandon avec retour à l'état initial.
- **Reprise croisée avec Git** : un rebase, une fusion ou un cherry-pick arrêté par GitEngineSharp peut être repris par `git`, et inversement. Une partie des fichiers d'état est peu documentée : leur format sera établi par observation et vérifié sur plusieurs versions de Git. Si l'état contient une instruction non prise en charge, comme `exec`, la reprise est refusée sans rien modifier.
- **Stash** : création, liste, application, suppression, avec l'index et les fichiers non suivis. Les entrées sont celles de Git (`refs/stash` et son reflog).
- Mise de côté automatique avant un rebase (`--autostash`), puis restauration à la fin ou à l'abandon.

Rebase et cherry-pick existent aussi en mémoire : l'application peut savoir s'il y aura un conflit avant de toucher à la copie de travail.

### Lot 7 : sous-modules
- Lecture et écriture de `.gitmodules`, URL relatives comprises.
- Ajout, initialisation, synchronisation des URL, mise à jour, retrait ; traitement récursif sur demande.
- Prise en compte dans le status, le diff, le checkout et la fusion.
- Avant un push, contrôle que les commits référencés sont disponibles sur le serveur du sous-module, équivalent de `--recurse-submodules=check`.
- Sous-module en SSH : erreur explicite qui nomme le sous-module.

Jusqu'à ce lot, une opération qui devrait mettre à jour un sous-module échoue avec une erreur explicite.

### Signature des commits
La vérification et la création passent par une fonction fournie par l'application, puisque lancer `gpg` est exclu. Si la configuration du dépôt exige une signature et qu'aucune fonction n'est fournie, le commit échoue avec une erreur explicite.

### Après la version 1.0
SSH, clone partiel, *sparse checkout*, hooks, filtres et Git LFS si le besoin se confirme. D'ici là, chacun donne une erreur explicite.

## 8. Lot 1 en détail

Chaque étape correspond à une pull request, tests compris. Les lots suivants seront détaillés de la même façon avant leur démarrage.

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
- Transport non pris en charge : erreur dès la création du client.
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
4. **Forges réelles** : GitHub et Azure DevOps, en exécution planifiée sur des dépôts dédiés, hors des pull requests pour ne pas exposer de jeton.
5. **Scénarios** : un exemple par usage (génération, version, gestion du travail), exécuté en CI dès que son dernier lot est livré.
6. **Erreurs explicites** : un test par ligne du tableau de la section 1, qui vérifie aussi que rien n'a été modifié.
7. **Reprise croisée** : une opération arrêtée sur conflit par un outil est terminée par l'autre, dans les deux sens.

## 10. Risques

| Risque | Réponse |
|---|---|
| `sha1dc` en C# trop lent | Mesurer dès l'étape 1.2 ; vectoriser la vérification ; hacher plusieurs objets en parallèle |
| Écarts de comportement entre forges | Tests sur de vraies forges avant la version 0.1 |
| Fusions différentes de celles de Git | Corpus de fusions réelles rejouées par les deux moteurs ; tout écart bloque la CI |
| Fichiers d'état du rebase modifiés par une nouvelle version de Git | Tests croisés sur la version la plus récente ; état inconnu refusé |
| Azure DevOps sans protocole v2 (non vérifié) | Protocole d'origine pris en charge dès le lot 2 |
| Contamination par la GPL | Règle de la section 2, rappelée dans `CONTRIBUTING.md` et vérifiée en revue |
| Ampleur de « 100 % compatible » | Compatibilité garantie par fonction livrée, avec un tableau public des fonctions prises en charge |

## 11. Points à trancher

Réglés : usages, forges, comportement identique à Git sur disque, stash, sous-modules et *worktrees* inclus, erreurs explicites.

Hypothèse retenue, à confirmer :

- **Dépôt avec des hooks actifs** : l'opération échoue par défaut, et l'application peut demander explicitement de les ignorer. Sans cette option, l'outil de gestion du travail serait inutilisable sur ces dépôts ; sans l'erreur, un contrôle comme `pre-commit` serait contourné en silence.
