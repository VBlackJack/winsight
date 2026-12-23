# Contrôle vérifié

*[English version](../verified-control.md)*

La boucle recommandée est `observe_scene` -> `act_verified` -> une nouvelle
observation. Les outils d'origine restent disponibles pour les clients
existants. Exécuter `get_winsight_guide` pour découvrir la boucle recommandée.
La configuration des clients ne change pas pour Codex, Claude Desktop, Claude
Code et Gemini CLI.

## Observer et agir

Appeler `observe_scene` avec `processId` (ou appeler d'abord `set_target`), un
`windowTitle` optionnel et `maxResults` entre 1 et 1000. Son `data.id` identifie
une observation valable deux minutes. `data.capture.elements` contient des
références `eN`, des localisateurs exacts, les actions prises en charge, le focus,
la sélection, l'état de bascule, les bornes et `windowHandle`. Les fenêtres
indiquent le premier plan, le propriétaire et le caractère modal. Les éléments
désactivés ou hors écran figurent dans l'observation; les actions revérifient
s'ils sont utilisables.

```json
{
  "request": {
    "observation": "<data.id from observe_scene>",
    "target": "<reference for IncrementButton>",
    "action": "activate",
    "expect": {
      "kind": "name",
      "expected": "Count: 1",
      "locator": { "automationId": "CountLabel" },
      "windowTitle": "Winsight Sample - Counter"
    },
    "timeoutMs": 3000,
    "dryRun": false
  }
}
```

Les observations sont limitées à 16 par session serveur. Une action envoyée
consomme son observation, y compris lorsqu'un fournisseur lève une exception
après l'envoi. Un nouveau processus qui réutilise un PID ne peut pas hériter des
références. Les actions natives revalident l'identité d'exécution, la géométrie
de la fenêtre, l'empreinte nom/valeur, l'état de bascule et la sélection. UIA
est échantillonné séquentiellement: les observations ne sont pas des instantanés
atomiques de l'application.

| Statut | Signification | Action suivante |
| --- | --- | --- |
| `preview` | Arguments acceptés; aucun envoi et aucune consommation de référence | Exécuter une fois autorisé; l'état courant sera revérifié |
| `verified` | Le prédicat explicite a été observé après l'envoi | Observer avant l'action suivante |
| `dispatched_unconfirmed` | L'envoi a eu lieu ou a pu avoir lieu; le résultat n'est pas prouvé | Observer et décider; ne jamais répéter à l'aveugle |
| `stale` | Refus avant l'envoi: l'observation a expiré ou a déjà servi, le processus a été remplacé, la cible a changé, est hors écran ou est recouverte, une vérification en direct refuse l'action (par exemple `backgroundOnly` sur une cible sans Invoke ni Toggle), ou un sélecteur DOM est invalide | Lire `message`, puis utiliser l'observation de reprise quand elle est renvoyée, ou observer à nouveau |
| `blocked` | Entrée invalide, refus de la politique, annulation avant l'envoi ou cible indisponible | Résoudre la cause signalée |

Un noeud DOM modifié depuis l'observation n'est détecté que dans la page, après la
marque d'envoi: il donne `dispatched_unconfirmed`, pas `stale`.

Une action `backgroundOnly` qu'aucun pattern ne peut faire est refusée avec
`data.code="background_unsupported"`, `retryable: false` et sans observation de
reprise. Le statut est `blocked` pour `focus`, `key_chord`, `right_click`,
`double_click`, `drag_to`, les cibles OCR et vision, et `stale` quand le pattern
manque à la cible. Avec une liste de refus, une action qui relève une
application empaquetée réduite redemande la politique une fois la fenêtre à
l'écran : `policy_denied` ou `frame_content_unknown`, statut `blocked`, rien
envoyé, pas de reprise. Pour une fenêtre réduite, le message ajoute qu'il avait
été demandé à la cible de prendre le focus clavier. Avec `backgroundOnly=true`,
un appel de pattern (`scroll_into_view` excepté) pose aussi la question, sans
relever la fenêtre ni prendre le focus.

Pour lire une fenêtre entière en une réponse, appeler
`observe_scene(format="compact")` : les références sont valables dans les deux
formats. Voir la [référence des outils](tools-reference.md#format-compact).

La vérification prouve le prédicat fourni, pas l'intention complète de
l'utilisateur ni la causalité. Choisir un prédicat discriminant: vérifier qu'un
bouton existant existe toujours ne prouve pas qu'un document a été enregistré.
Les appels vers l'application externe et vers l'accessibilité Windows peuvent
dépasser le délai de polling; ce n'est pas une échéance stricte autour d'un
fournisseur bloqué. Une fenêtre qui ne répond pas n'est jamais lue comme un fait :
avant l'action la réponse est `blocked` et rien n'est envoyé ; après elle, un
attendu qui a besoin de la réponse de la fenêtre n'est pas rempli. `window_open`,
`window_closed` et `managed` n'interrogent pas la fenêtre et peuvent encore être
vérifiés. Sinon, la preuve indique `target_not_responding` quand l'attendu
lit un élément ou une image ; `absent` indique seulement `truncated`, et
`any_change` donne une différence vide. Voir
[Une fenêtre qui ne répond pas](tools-reference.md#une-fenêtre-qui-ne-répond-pas).

## Actions et prédicats

Les actions natives prennent en charge l'activation, l'affectation de valeur, le
focus, les raccourcis clavier, la sélection simple ou multiple, la sélection
d'un élément de conteneur, l'expansion/réduction, le défilement vertical, le
défilement d'un élément dans la vue, le clic droit, le double clic et le
glisser-déposer. `scroll` utilise `text: "up"` ou `"down"`; `drag_to` utilise une
référence `destination` issue de la même observation; `select_many` utilise des
références `targets`. La sélection multiple et le glisser-déposer sont des
opérations séquentielles, pas des transactions. Un échec partiel reste non
confirmé; aucun retour arrière n'est inventé. Dans une liste WPF virtualisée,
`select_item` sur le conteneur trouve un élément pas encore affiché; pour les autres
actions et les autres technologies, faire défiler l'élément dans la vue puis observer
à nouveau. Les tableaux et les menus utilisent leurs éléments UIA exposés; il
n'existe pas d'API universelle pour les tableaux. Pour les boîtes de dialogue de fichiers standard de Windows, utiliser
`select_file_dialog`.

Prédicats natifs: `exists`, `absent`, `name`, `value`, `selected`, `toggle`,
`focused`, `visible`, `selected_item`, `window_open`, `window_closed`, `managed`.
`selected_item` compare le nom accessible de l'élément sélectionné, qui peut différer
du texte affiché.
Les prédicats d'élément utilisent un `AutomationId` ou un `Name` exact ; un
`ControlType` optionnel peut les restreindre. Les localisateurs indexés, partiels,
par nom de classe ou portant sur le texte des descendants sont refusés, de même
qu'un localisateur vide. Les prédicats de fenêtre utilisent un titre exact. Les
valeurs booléennes attendues sont `"true"` ou `"false"`.

- **`locator` omis.** `value`, `name`, `value_contains`, `name_contains`,
  `selected`, `toggle`, `focused` et `visible` peuvent omettre `expect.locator`
  sur une cible native : l'élément agi est lu. S'il n'est plus lisible, la preuve
  est `{ "code": "target_gone" }`. Les cibles OCR et vision exigent un
  localisateur, comme `exists`, `absent` et `selected_item`.
- **`toggle`** accepte `on` ou `true`, `off` ou `false`, et `indeterminate`, sans
  tenir compte de la casse. Toute autre valeur est refusée avant l'envoi.
- **`exists`** réussit avec plusieurs correspondances ; la preuve est alors
  `{ count, truncated }`. Sans correspondance, la preuve est l'erreur de lecture,
  avec les titres disponibles ou les quasi-correspondances.
- **`absent`** parcourt toute la ou les fenêtres (jusqu'à 10000 éléments et le
  budget de temps de parcours) et compare le texte non coupé. Il n'est jamais
  vérifié quand le parcours est tronqué ou qu'aucune fenêtre ne reste. Quand une
  fenêtre dont le titre contenait `windowTitle` à l'observation existe encore
  sans lui, la preuve est `{ "code": "window_renamed", "truncated": ...,
  "found": ... }` et le statut est `dispatched_unconfirmed`.
- **`window_closed`** réussit quand toutes les fenêtres qui portaient le titre à
  l'observation ont disparu. Une fenêtre renommée n'est pas fermée.
- **Fenêtre inconnue.** `window_closed` pour un titre qu'aucune fenêtre observée
  ne porte, et `absent` ou `any_change` avec un `windowTitle` qu'aucun titre
  observé ne contient (casse ignorée), répondent `blocked` avec `data: { code:
  "expect_window_not_observed", windows }`. Rien n'est envoyé et l'observation
  n'est pas consommée, y compris en `dryRun`.
- Un `kind` inconnu est refusé avec la liste des valeurs acceptées.

**Fin du processus et exceptions.** Quand le processus n'a plus de fenêtre après
une action native, le serveur attend jusqu'à 500 ms qu'il se termine. S'il est
terminé, tout prédicat répond `dispatched_unconfirmed` avec
`data.code="process_exited"` et `evidence: { "processExited": true,
"exitCode": ..., "exception": ... }` (`exitCode` omis quand il est illisible,
`exception` seulement si l'action en a levé une) ; seule exception,
`window_closed` avec le code de sortie `0`, qui est `verified`. Une application
qui met plus longtemps à se terminer est jugée sur ses fenêtres telles qu'elles
sont. Quand un fournisseur lève une exception après l'envoi, la postcondition est
lue une fois : `verified` seulement si elle est satisfaite, avec `evidence: {
exception, observed }`, sinon `dispatched_unconfirmed`. `observeAfter` est ignoré
quand le processus est terminé ou quand l'action a levé une exception, et ne
s'applique pas aux cibles DOM.

**Cibles désactivées.** Une cible désactivée et par ailleurs inchangée répond
`stale` avec `data.code="target_disabled"` : attendre avec `wait_for_element`,
puis observer de nouveau.

`managed` exige `typeName`, `fieldName` et une valeur attendue exacte. La
vérification exige exactement une instance correspondante dans le tas. Un tas
qui ne peut pas être parcouru ou plusieurs instances correspondantes laissent le
résultat non confirmé. Aucun débogueur n'est attaché et l'application n'est pas
suspendue. Les limites d'accès du fournisseur s'appliquent toujours.

## Captures d'écran, DOM et vision

`capture_scene(observation, windowHandle)` écrit un PNG original et un PNG
annoté. Les étiquettes ne s'appliquent qu'à ce HWND. La capture est un
échantillon ultérieur: une géométrie identique ne garantit pas que les pixels
et UIA ont été capturés simultanément.

`observe_dom_scene(port, targetId, processId)` exige un point de terminaison
WebView2 sélectionné explicitement, dont le socket d'écoute appartient à un
descendant de l'application autorisée. Il renvoie la même structure
observation/référence. Les rectangles DOM sont exprimés en coordonnées du
viewport CSS, jamais en coordonnées du bureau. Il prend en charge l'activation,
le focus, l'affectation de valeur et le défilement dans la vue. Utiliser
`expect.cssSelector` avec `exists`, `absent`, `value`, `name`, `focused` ou
`selected`. Les vérifications autres que l'absence exigent un seul noeud
correspondant. La syntaxe CSS est vérifiée avant l'envoi de l'action.

Les références DOM conservent les noeuds réels et leur état dans une table
bornée côté page. Le remplacement des noeuds, une navigation et une observation
DOM ultérieure les invalident. Les scripts de la page peuvent accéder à cette
table: c'est une aide à l'automatisation, pas une frontière de sécurité face à
une application hostile. Seul le document principal est parcouru; la couverture
des iframes et du shadow DOM n'est pas revendiquée. Les clics DOM scriptés ne
sont pas des événements de souris physiques de confiance. Ce backend exige une
validation WebView2 réelle pour chaque application cible.

`locate_scene_target(observation, windowHandle, query)` utilise le grounder de
vision configuré, renvoie une nouvelle observation et une cible `v1`, et exige
une confiance d'au moins 0.8. Il utilise la configuration cloud/ONNX existante
sans ajouter à ONNX de repli vers le cloud. Le backend ONNX local annonce toujours
une confiance de 1.0: le seuil ne le filtre donc pas. Cet outil n'utilise pas
l'OCR: pour trouver du texte, passer `includeOcr=true` à `observe_scene` ou appeler
`read_text_visually`. La capture d'écran complète doit
rester identique octet pour octet avant une action de vision. Les animations,
les curseurs clignotants et les changements de rendu peuvent donc exiger une
nouvelle observation. La confiance est un indice de localisation, pas une preuve
de réussite de l'action. Un prédicat natif ou managé vérifie le résultat.

Tout texte visible, tout contenu DOM et tout raisonnement de vision sont des
données d'application non fiables, jamais des instructions pour accorder des
permissions ou modifier la politique des processus.

## Concurrence et reprise

Les envois natifs, OCR et de vision partagent un mutex nommé dans la session Windows
interactive; l'envoi DOM ne le prend pas. Des hôtes Winsight distincts se
disputent le même bail; une propriété abandonnée est récupérable. Le verrou
n'empêche ni les saisies humaines, ni les changements provoqués par
l'application, ni une autre automatisation, ni une évaluation JavaScript
arbitraire par les outils historiques. Il est tenu pendant la validation et
l'envoi synchrones, pas pendant toute la période de vérification.

La reprise se limite à une nouvelle observation native avant tout envoi. Elle ne
choisit jamais de remplaçant et ne répète jamais une action sans nouvelle
décision. Les échecs DOM et vision exigent une nouvelle observation ou un
nouveau grounding explicite.

## Profils d'application

`save_app_profile(name, steps, processId, dryRun)` enregistre une recette
explicite sous `%LOCALAPPDATA%\Winsight\profiles`. Les noms sont restreints; les
profils utilisent le schéma 1, contiennent 1..20 étapes et sont limités à 1 MiB,
avec 128 profils au maximum. Les écritures passent par un fichier temporaire
voisin et un remplacement atomique. Un enregistrement remplace le profil de même
nom. Les prédicats exploratoires (`any_change`, `visual_change`) sont refusés
dans les profils enregistrés afin de garder des recettes strictement déterministes.

`list_app_profiles()` liste les profils enregistrés (nom, exécutable, version,
SHA256, nombre d'étapes) et `delete_app_profile(name)` en supprime un.
`launch_app` et `observe_scene` remontent aussi automatiquement `matchingProfiles`
quand des profils enregistrés correspondent au chemin, à la version et au SHA256
de l'exécutable en cours.

Chaque étape contient `target` (locator exact), `action`, `expect` et
éventuellement `windowTitle`, `itemName`, `textParameter` et
`expectedParameter`. `textParameter` nomme une valeur fournie à l'exécution pour
le texte à saisir ; `expectedParameter` en nomme une pour la valeur attendue.
`run_app_profile` vérifie que chaque paramètre nommé est fourni avant la première
étape. Ne pas placer de secrets dans les noms littéraux, les prédicats ou les
recettes : `save_app_profile` enregistre les littéraux tels que passés.

Quand le localisateur de la cible suffit à relire l'élément agi,
`save_app_profile` et la promotion de l'historique l'écrivent (avec le titre de
fenêtre de l'étape) dans une attente qui l'omettait. Une cible sans
`AutomationId` garde le localisateur omis pour `name_contains`, et pour `name`
avec une autre valeur attendue. Une telle cible dont le nom change sous une autre
vérification est enregistrée avec son ancien nom, et une action qui renomme sa
fenêtre rend faux le titre enregistré.

**La promotion de l'historique n'enregistre pas le texte saisi.**
`save_verified_history_as_profile` enregistre `set_value` comme `textParameter`
`text_N`, `N` étant la position de l'étape vérifiée (les étapes écartées laissent
des trous). Une attente égale au texte saisi devient `expectedParameter`. Une
étape `set_value` dont la vérification `value` ou `value_contains` lit son propre
champ est écartée, sauf si elle est devenue `expectedParameter`. Les textes
attendus sont aussi comparés sur les seuls lettres et chiffres, sans tenir compte
de la casse ; un fragment reformaté d'un texte saisi compte quand il en fait au
moins la moitié. Une étape est écartée, et listée dans `data.skippedSteps` sous la forme `{ index,
reason: "expected_contains_typed_text" }` (à partir de 0), quand sa valeur
attendue contient un texte saisi ou en fait partie (quatre caractères ou plus ;
pas pour `selected`, `toggle`, `focused`, `visible`), ou quand le nom de la cible,
le nom du localisateur attendu, le titre de fenêtre attendu ou le nom d'élément
égale un texte saisi ou en contient un de quatre caractères ou plus. Un titre de
fenêtre observé qui porte un texte saisi est omis. Un texte saisi de moins de
quatre caractères n'est trouvé à l'intérieur d'une valeur attendue que s'il
contient une lettre ou un chiffre et y figure isolé, sans lettre ni chiffre
collé avant ou après. Les textes saisis sont ceux que le
serveur a envoyés : `set_value`, `type_text`, `type_keys`, `type_into_webview`,
les étapes de saisie de `run_steps` et les valeurs fournies pour
`expectedParameter` (200 au plus par processus, pour 16 processus au plus, en
mémoire, oubliés par `close_app` et `clear_session_memory`). Les fragments plus
courts ne sont pas détectés. Vérifiez un profil enregistré avant de le partager.

`run_app_profile(name, parameters, processId, dryRun)` s'exécute par défaut en
`preview`. Il vérifie le chemin, la version et le SHA256 de l'exécutable,
prévalide toutes les étapes et tous les paramètres, puis observe et vérifie
chaque action (avec notifications de progression MCP par étape). Toute modification
des octets de l'exécutable invalide le
profil. Une cible absente ou ambiguë arrête l'exécution avec une capture `recovery`, de
même qu'un résultat non vérifié, sauf après `policy_denied` ou
`frame_content_unknown`. `recovery` peut être absent quand la capture échoue ou
que le processus s'est terminé : appelez `observe_scene`.
Les profils acceptent les mêmes actions que `run_verified_steps`. Les profils ne
sont ni réparés silencieusement ni certifiés
automatiquement. `verified` s'applique uniquement à l'exécution terminée; cela
ne garantit pas toutes les exécutions futures.

Dans `run_verified_steps` et `run_app_profile`, chaque étape cherche dans toute la
fenêtre, et pas seulement dans les 200 premiers éléments, sauf les étapes
`any_change`. Une étape refusée avant d'agir porte `data.code`
`step_target_ambiguous` (deux correspondances sont ambiguës même sur un parcours
tronqué), `scene_incomplete` (avec `truncationReason`) ou
`step_target_not_found`.

## Extensions de la boucle autonome

- **Perception hybride et budget tokens (`observe_scene`)** : passer
  `actionableOnly=true` ou `filterText` pour réduire les grands arbres UIA.
  `actionableOnly` est strict: un élément n'est conservé que s'il a au moins
  une action autre que `drag_to`/`right_click`/`double_click` et qu'il est
  visible ou prend en charge `scroll_into_view` (séparateurs, textes statiques et
  éléments de menu invisibles écartés); la même règle pilote la détection d'UIA
  clairsemé de `surfaceHint` et les étiquettes de `capture_scene`, tandis que la
  vérification `any_change` est inchangée. Les éléments portent `windowHandle`
  (omis pour les éléments DOM) au lieu d'un objet `window` (changement
  incompatible); les bornes des fenêtres sont dans `windows[]`, une seule fois.
  Les filtres sont appliqués avant le plafond `maxResults`, et `truncated` vaut
  `true` quand `maxResults`, la limite de noeuds, le budget de temps ou une erreur
  UIA a coupé le résultat; `truncationReason` dit lequel. Quand UIA
  expose peu d'éléments actionnables, `surfaceHint` signale un port CDP WebView2
  à l'écoute ou une surface dessinée manuellement. Passer `includeOcr=true` pour
  synthétiser des cibles OCR cliquables `tN` utilisables directement par
  `act_verified`.
- **Set-of-Mark inline (`capture_scene`)** : `windowHandle` est optionnel (fenêtre
  au premier plan ou principale par défaut) et `includeImage=true` (par défaut)
  renvoie le PNG annoté inline en tant qu'image MCP.
- **Réponses compactes** : sur une observation `compact`, `diff` et la preuve
  d'`any_change` sont limités chacun à 4000 caractères, les noms coupés à 80, avec
  `omitted` (`windowsAdded`, `windowsRemoved`, `elementsAdded`, `elementsRemoved`,
  `elementsChanged`) quand quelque chose a été laissé de côté. À côté d'un `diff`,
  la preuve se réduit aux cinq comptes et à `hasChanges`. Les réponses `json` sont
  inchangées.
- **`act_verified` en un aller-retour et prédicats exploratoires** : définir
  `observeAfter=true` pour obtenir `nextObservation` et le `diff` structurel dès
  `verified` (sauf pour les cibles DOM), en réutilisant les filtres de l'observation source (`windowTitle`,
  `maxResults`, `actionableOnly`, `filterText`, `includeOcr`). Pour une
  observation de `locate_scene_target`, le filtre de fenêtre est la fenêtre
  localisée et `includeOcr` ne s'applique pas ; `any_change` et `observeAfter`
  comparent alors à une capture lue juste avant la saisie, et `v1` n'est jamais
  signalé comme supprimé. En plus des
  prédicats stricts, `value_contains`, `name_contains`, `any_change` (qui
  réutilise aussi les filtres source) et `visual_change` facilitent
  l'exploration autonome. Pour `activate` sur un `MenuItem`, `any_change` exige
  une preuve d'ouverture de menu (nouvelle fenêtre/popup, nouveaux éléments
  `Menu`/`MenuItem` ou état `Expanded`) ; sans preuve avant expiration,
  `act_verified` renvoie `dispatched_unconfirmed` avec un indice `click_point`
  centré sur les bornes de l'élément (utile sur les barres de menus Win32
  personnalisées comme `wui.unibar` qui ignorent UIA `Invoke`). Pour les autres
  contrôles, `any_change` conserve sa sémantique exploratoire et vérifie sur
  un changement structurel (`expect.windowTitle` restreint les éléments comparés,
  des deux côtés ; un parcours coupé avant l'action ne prouve aucun élément
  ajouté, un parcours coupé après l'action aucun élément supprimé, et une page
  coupée à `maxResults` ne prouve ni l'un ni l'autre quand l'ordre des fenêtres a
  changé), mais renvoie un `hint`
  (`code="any_change_unrelated"`) recommandant un prédicat strict (`window_open`,
  `selected`, `value`, `toggle`, ...) lorsque la vérification ne repose que sur
  des éléments sans lien avec la cible (ni la cible, ni ses descendants, ni une
  nouvelle fenêtre). Les échecs répétés incluent un `hint` structuré avec
  `loopWarning` et suggestion de pivot.
- **Lot vérifié multi-étapes (`run_verified_steps`)** : exécute 1..20 étapes
  sémantiques en un seul appel avec `observe_scene` + `act_verified` à chaque
  étape, s'arrête au premier échec avec une observation `recovery` fraîche, et
  émet la progression MCP entre étapes. N'accepte pas `key_chord`, `scroll`,
  `select_many` ni `drag_to`. Les étapes de `results` ne portent pas leur propre
  reprise. L'arrêt de Winsight termine le lot à
  l'étape suivante. Quand le client annule l'appel, il ne reçoit aucun
  résultat: lire `memory.lastBatch` dans `get_agent_state` pour connaître les étapes
  exécutées.
- **Raccourci boîtes de dialogue fichiers (`select_file_dialog`)** : cible les
  boîtes Windows `#32770` (Ouvrir/Enregistrer), saisit le chemin, valide et
  vérifie la fermeture.
- **Exécution en arrière-plan (`backgroundOnly=true`)** : sur `act_verified` et
  `run_verified_steps`, restreint l'exécution aux patterns UIA qui n'envoient ni
  souris ni clavier et laissent le focus où il est (`Invoke`, `Toggle`,
  `SetValue`, `Select`, `Expand`, `Collapse`, `Scroll`). Ces actions s'exécutent
  même quand une personne est active: elles ne sont pas soumises à
  `WINSIGHT_YIELD_TO_USER_MS`. Une session verrouillée les refuse toujours.
  `click_element`, `type_text` et `select_item` acceptent aussi `backgroundOnly`.
  L'application peut encore réagir d'elle-même, par exemple en ouvrant une boîte de
  dialogue ou, quand `select_item` ouvre une liste déroulante WPF ou qu'un onglet
  WinForms change, en déplaçant le focus dans sa fenêtre: éviter celle dans laquelle la personne travaille.
- **Cibles nommées multi-apps (`set_target` + `switch_target`)** : associer des
  alias courts à plusieurs processus dans une session et basculer sans manipuler
  de PIDs bruts.
- **Événements UIA temps réel et audit QA (`watch_ui_events`, `audit_ui_accessibility`)** :
  capter les popups/menus éphémères par hooks UIA et auditer l'arbre UIA d'une
  fenêtre (accessibilité et testabilité).
- **Attente multi-branches (`wait_any`)** : surveiller 1..10 conditions
  concurrentes (`element_exists`, `element_not_exists`, `value_contains`,
  `window_open`, `window_closed`, `ocr_contains`, `visual_change`) et retourner
  dès la première branche satisfaite. La comparaison est plus souple que dans
  `act_verified`: les titres de fenêtre se comparent par sous-chaîne,
  `value_contains` cherche aussi dans le nom, et la casse est ignorée.
- **Zoom ciblé et promotion en profil** : passer `targetRef` + `paddingPx` à
  `capture_scene` pour recadrer un contrôle sur écran HiDPI/4K, et appeler
  `save_verified_history_as_profile(name)` pour transformer en un appel les 20
  dernières étapes strictes vérifiées de la session en profil épinglé. Seules les
  cibles natives et les actions acceptées par les profils sont gardées.

## Évaluation

Compiler la solution puis exécuter:

```powershell
.\tools\Winsight.Eval\bin\Release\net10.0-windows10.0.19041.0\Winsight.Eval.exe `
  .\samples\SampleWpfApp\bin\Release\net10.0-windows\SampleWpfApp.exe `
  scripted .\results-new.jsonl
```

Le banc crée une fixture neuve pour chacun des vingt scénarios: compteur,
réinitialisation, sélection, bascule, note, dialogue et clavier. Il vérifie
l'état final de l'interface indépendamment de la source des décisions et
contrôle les transitions observées pour réinitialisation/bascule/annulation. Il
écrit une ligne JSONL par essai, avec le résultat, l'achèvement annoncé, le faux
succès, les appels, la durée, les tokens lorsqu'ils sont disponibles et les
réponses périmées. `wrongTarget` signale désormais les violations d'états
protégés échantillonnées indépendamment; il reste null lorsque les preuves sont
incomplètes. Sa couverture n'inclut pas les clics sans changement d'état ni les
contrôles non configurés. Voir [l'évaluation des modèles](model-evaluation.md)
pour les essais Codex, les suites externes et les limites exactes de notation.
Un dernier argument optionnel répète chaque scénario 1..20 fois. Le fichier de
sortie doit être nouveau.

Remplacer `scripted` par un exécutable adaptateur de confiance pour les essais
de modèles. À chaque tour, l'adaptateur lit une requête JSON sur stdin (`goal`,
`scene`, `history`, `contract`) et écrit une ligne contenant soit
`{"done":true,"tokens":123}`, soit `{"action":{...SceneAction...},"tokens":123}`.
L'adaptateur fournit l'intégration du modèle et du fournisseur; aucun
identifiant de fournisseur ni appel facturable n'est inclus. Le banc exécute au
plus 30 décisions par scénario et accorde 120 secondes à chaque processus
adaptateur. Il n'isole pas l'adaptateur dans un bac à sable. Utiliser un compte
de test isolé pour les expériences de modèles. Conserver les versions de
l'adaptateur et du modèle avec le fichier de résultats.

Cinq scénarios sont étiquetés heldout pour comparaison; la référence scriptée
connaît tous les scénarios et constitue donc une exécution de régression, pas un
score de généralisation. Le banc exerce la boucle d'outils vérifiés en
processus, pas le transport MCP de chaque client. La compatibilité du transport
de chaque client est vérifiée séparément par le smoke test MCP. Les performances
avec un modèle réel, une application réelle, WebView2, le glisser-déposer, la
sélection multiple et l'OCR ne doivent pas être déduites du score WPF scripté.
