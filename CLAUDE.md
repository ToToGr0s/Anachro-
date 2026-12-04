# Anachro — règles du projet (lues par Claude pendant les reviews)

## ⛔ Règle n° 1 : interdit de modifier le code d'un autre
**Personne — ni un dev, ni son Claude — n'édite, ne réécrit, ne déplace, ne renomme ou ne supprime un fichier créé par un autre dev** (script, prefab, UXML/USS, scène, ScriptableObject…), même pour corriger un bug ou « juste une ligne ».
- À qui est le fichier : son auteur dans `git log --format=%an -- <fichier>` (le premier commit), sinon le responsable du dossier (voir Arborescence).
- Besoin d'un changement dans le fichier d'un autre (API, event, champ, bug) : **s'arrêter et demander à Théo**, qui voit avec le dev concerné. Ne pas contourner en copiant ou en dupliquant son code.
- Claude : si une tâche oblige à toucher le fichier d'un autre, ne pas le faire ; dire lequel, pourquoi et quoi changer, puis attendre.
- En review : signaler le problème dans le fichier d'un autre, ne jamais le corriger à sa place.

Jeu Unity 3D, multijoueur en ligne (4 à 8 joueurs), FishNet v4 + Steam (FishySteamworks), l'hôte fait serveur.
Équipe : Théo (online + level design, valide toutes les PR), Célian (joueur & gameplay), Olivier (PNJ, monde, UI, audio), Hugo et JB (art).

## Arborescence
- `Assets/_Project/Scripts/{Core,Network,Gameplay,Npc,World,UI,Editor}` — namespace = dossier (`Anachronism.Network`, …).
- Responsables : Network → Théo · Gameplay → Célian · Npc / World / UI → Olivier. Modifier le fichier d'un autre : interdit (voir Règle n° 1).
- `Assets/ThirdParty/` (FishNet, etc.) : ne jamais modifier.
- 2 asmdefs seulement : `Anachronism.Runtime` et `Anachronism.Editor`.

## Nommage
- PascalCase : classes, méthodes, propriétés, events, enums, constantes, `static readonly`.
- `_camelCase` : tous les champs privés, y compris `[SerializeField] private`.
- camelCase : paramètres et variables locales.
- Interfaces `I…`, booléens `Is/Has/Can…`, events au passé (`PhaseChanged`) et handlers `On…`.
- RPC FishNet : suffixe `ServerRpc`, `ObserversRpc`, préfixe `Target` pour les TargetRpc.
- Accessibilité toujours explicite. Jamais de champ public : `[SerializeField] private` + propriété.
- 1 classe publique par fichier, fichier = nom de la classe.

### Préfixes des assets (fichiers Unity)
| Asset | Préfixe | Exemple |
|---|---|---|
| Material | `M_` | `M_Grass` |
| Texture 2D | `T_` | `T_IconPlayer` |
| Audio | `A_` | `A_Footstep` |
| Prefab / GameObject | `GO_` | `GO_Tree` |
| ScriptableObject | `SO_` | `SO_HunterConfig` |
| ShaderGraph | `SG_` | `SG_Highlight` |
| ShaderMaterial | `SM_` | `SM_Highlight` |
| Input Action | `InpA_` | `InpA_PlayerController` |
| Sound | `Sd_` | `Sd_Gunshot` |

## Règles de code
1. Pas de `Find` / `FindObjectOfType` / `GetComponent` dans `Update` (références par l'inspecteur ou cache dans `Awake`).
2. Singletons : seulement `MatchManager` et les services de `Core/`.
3. Valeurs d'équilibrage dans des ScriptableObjects, rien en dur.
4. Découplage par events C#. Monde / UI / audio écoutent `MatchManager`, ne le modifient jamais.
5. L'UI ne touche jamais l'état réseau (UI → gameplay → RPC).
6. Règles partagées client/serveur (ex : validité d'une pose) = fonctions pures.
7. Commentaires = le pourquoi. `// TODO (Prénom) :` pour le travail restant.

## Règles réseau (prioritaires en review)
1. L'hôte décide de tout : phases, rôles, pose, tirs, munitions, capture, victoire. Le client envoie des intentions, jamais des résultats.
2. Toute RPC client → serveur est hostile : vérifier rôle, phase, cadence, distance, état.
3. Aucun secret en SyncVar : rôle via `TargetRpc` uniquement ; « est un anachronisme » reste côté serveur.
4. SyncVar = état persistant, RPC = événement ; animations et FX calculés en local.
5. PNJ et méchant : synchronisation STRICTEMENT identique (même NetworkTransform, même fréquence, Animator piloté par la vitesse). Seule exception voulue : la poussée (voir « Décisions de game design »).
6. Temps de jeu en ticks (`TimeManager`), pas `Time.time` côté client.
7. Code exécuté des deux côtés protégé par `IsServerInitialized` / `IsOwner` ; méthodes serveur marquées `[Server]`.
8. Seul point client-autoritaire accepté : le mouvement des joueurs.
9. Vocal de proximité sans indicateur de parole au-dessus des têtes.

## Décisions de game design (voulues : ne jamais les signaler, ni en review ni ailleurs)
- **Poussée PNJ / fugitif** : un joueur qui bouscule un PNJ l'écarte ; un fugitif, lui, ne se fait pas pousser. C'est voulu, façon Prop Hunt : le chasseur peut bousculer quelqu'un pour vérifier si c'est un PNJ ou un joueur, et le fugitif doit faire semblant de se laisser pousser pour ne pas se faire repérer. Ce n'est ni une fuite d'information ni une violation de la règle réseau 5.

## Git
- Branches : `main` (buildable, releases), `Dev` (intégration, part de `main`), `Feat-<sujet>` / `Fix-<sujet>` créées depuis `Dev`, PR vers `Dev`.
- Titre de PR = `type: sujet` (feat, fix, perf, refactor, ld, art, docs, chore). Merge en « Squash and merge ».
- Toujours committer les `.meta`. Binaires (fbx, png, wav…) en Git LFS. Scènes partagées : prévenir + `git lfs lock`.

## Ce que la review doit vérifier en priorité
1. Fichier d'un autre dev modifié, renommé, déplacé ou supprimé (Règle n° 1) : 🔴 bloquant, nommer le fichier et son auteur.
2. Violations des règles réseau (triche possible, secret qui fuit, RPC non validée, code serveur exécuté côté client).
3. Bugs probables (null, ordre d'initialisation réseau, spawn avant que l'objet soit réseau, ownership).
4. Performance dans `Update` / boucles par frame.
5. Nommage et organisation.
6. Ce qui manque : validation, gestion d'erreur, cas limites (déconnexion, hôte qui quitte), `.meta`, description de PR.
