# Runbook UIA de Winsight

*[English version](../runbook.md)*

## Boucle d'agent recommandée

Utilisez d'abord les outils vérifiés:

1. Quand la cible est inconnue, `observe_desktop`. Puis `launch_app`, par `path`
   ou par le nom d'une application installée avec `app`, ou `list_windows` puis
   `set_target`.
2. `observe_scene` pour obtenir des références de cible à durée de vie limitée,
   les fenêtres, les états et les actions prises en charge; `format="compact"`
   pour lire une fenêtre entière.
3. `act_verified` avec une postcondition explicite, avec `dryRun=true` pour
   prévisualiser, puis avec `dryRun=false`.
4. Observez de nouveau après chaque envoi. Ne répétez jamais à l'aveugle une
   action `dispatched_unconfirmed`.
5. `run_verified_steps` pour plusieurs étapes en un appel. Après un lot annulé ou
   perdu, lisez `memory.lastBatch` dans `get_agent_state` avant de le relancer: la
   saisie de l'étape interrompue a pu déjà partir.
6. `save_app_profile` et `run_app_profile` pour un parcours à réutiliser.

Pour écrire plutôt un scénario: `observe`, `plan_steps` avec l'objectif de
l'utilisateur, puis `run_steps` avec `dryRun=true` avant `dryRun=false`, et
`repair_locator` quand un élément est introuvable ou qu'un localisateur est ambigu.

`get_winsight_guide` renvoie la boucle recommandée et les règles de reprise via
MCP. Utilisez-le quand un agent doit se rétablir sans documentation externe dans
son contexte.

`plan_steps` est volontairement prudent pour les contrôles de sélection. Si
l'objectif ressemble à "sélectionner" ou si le meilleur candidat est un
combo/liste/onglet, l'ébauche clique sur le candidat et définit
`requiresReview=true`; observez les options ouvertes, puis utilisez
`select_item` ou une étape `select` de `run_steps` avec un `itemName` explicite.

## Bureau partagé

L'écran peut être utilisé par une personne ou par une autre session d'agent.

1. `get_user_activity` avant de prendre la souris ou le clavier; `humanIdleMs`
   est le temps écoulé depuis la dernière saisie humaine, hors saisies de
   Winsight, `sessionLockSource` (`wts`, `input_desktop`, `unknown`) confirme
   comment `sessionLocked` a été déterminé, et `diagnostics` fournit
   `inputKind`, `cursorMoved`, `inputHookActive`, `inputHookWarning` et
   `recentInputs`.
2. Après `user_active` ou `foreground_changed`, appelez `wait_for_user_idle`
   avec un vrai délai (par exemple `idleMs=3000`, `timeoutMs=30000`), puis
   `observe_scene` avant d'agir. Avec `WINSIGHT_YIELD_TO_USER_MS` défini, ne
   l'appelez pas avant chaque action ; sans elle, appelez-le une fois avant la
   première action.
3. Conservez `run_steps stopOnForegroundChange=true` (la valeur par défaut): un
   lot s'arrête avec `foreground_changed` avant de toucher à nouveau l'écran
   quand quelqu'un prend le premier plan.
4. Définissez `WINSIGHT_YIELD_TO_USER_MS` (par exemple `5000`) dans
   l'environnement du serveur pour que tout outil qui modifie l'écran échoue
   avec `user_active` tant qu'une personne est active. Seules les actions
   `backgroundOnly=true` s'exécutent encore: elles n'envoient ni souris ni clavier
   et ne prennent pas le focus.
5. Si des entrées fantômes réinitialisent `humanIdleMs`, activez
   `WINSIGHT_INPUT_HOOK=1` dans l'environnement serveur pour séparer les
   entrées matérielles des injections tierces (`other_injected`) via
   `LLMHF_INJECTED` / `LLKHF_INJECTED`. Si Windows retire silencieusement le
   hook (par exemple après `LowLevelHooksTimeout`),
   `diagnostics.inputHookActive` passe à `false` et
   `diagnostics.inputHookWarning` signale la cause. Sur les postes équipés d'un
   jiggler souris USB matériel, activez
   `WINSIGHT_IGNORE_PERIODIC_MICRO_MOVES=1` (et optionnellement
   `WINSIGHT_PERIODIC_MICRO_MOVE_MAX_PX`, `15` px par défaut, et
   `WINSIGHT_PERIODIC_MICRO_MOVE_TOLERANCE_PCT`, `25`% par défaut) afin que les
   petits mouvements souris réguliers soient classés en `periodic_micro_move`
   sans réinitialiser `humanIdleMs`. Un échantillonneur léger en arrière-plan
   (`WINSIGHT_ACTIVITY_SAMPLE_MS`, `250` ms par défaut, `0` désactive) alimente
   le détecteur et `recentInputs` entre les appels d'outils. Tant que
   `sessionLocked` vaut `true`, tous les outils d'entrée UI refusent avec
   `session_locked` tandis que les outils en lecture seule restent disponibles.
   Pour un contournement journalisé de `user_active` sur la session, jamais de
   `session_locked`, l'utilisateur peut activer `WINSIGHT_YIELD_OVERRIDE=1` dans la
   configuration hôte (jamais via un argument d'outil).
6. Pour capturer les menus, listes déroulantes ou info-bulles flottants
   au-dessus d'une fenêtre, passez `captureSource="screen"` à
   `capture_screenshot`, `capture_scene` ou `observe(includeScreenshot=true)`
   (toujours refusé si la fenêtre est masquée ou réduite; refusé si un autre
   processus la recouvre, sauf avec `allowOccluded=true`). Pour borner les parcours UIA sur
   les très grandes applications, configurez
   `WINSIGHT_SCENE_TRAVERSAL_BUDGET_MS` (`5000` ms par défaut); lorsqu'il est
   atteint, `observe_scene`, `inspect_ui_tree`, `describe_ui`, `snapshot_ui` et
   `diff_ui` renvoient `truncated=true` avec `truncationReason="time_budget"`, et
   `diff_ui` répond `inconclusive` au lieu de `no_change`.

Pour les interfaces dessinées par le GPU sans arbre d'automatisation (iced,
winit, egui), cliquez avec `click_point focusWindow=true`. Le pointeur se pose
sur le point avant l'appui (`settleMs`, 150 ms par défaut); augmentez cette
valeur si l'application s'affiche plus lentement. Saisissez avec `type_keys`,
synchronisez avec des étapes `wait_visual_change` et `wait_visual_stable` au
lieu de pauses fixes, et vérifiez le texte avec `read_text_visually` ou une
étape `assert` avec l'opérateur `text_visible`.

Après une recompilation de Winsight, redémarrez la session client. Une session
en cours conserve le processus serveur avec lequel elle a démarré, et sa liste
d'outils, jusqu'à sa reconnexion. `get_winsight_guide` le montre:
`server.registeredTools` est ce que cette session peut appeler, et
`server.newerBuildAvailable` vaut true quand `tools\run-mcp.ps1` l'a démarrée
depuis une sortie recompilée depuis. Un outil cité dans la documentation mais
absent de `registeredTools` signifie la même chose.

## Arrêter et reprendre

1. Pour arrêter toute action de tous les serveurs Winsight du compte utilisateur,
   choisir "Arrêter Winsight" dans le menu Démarrer (ajouté par l'installeur), ou
   lancer `winsight-mcp.exe --stop` avec son chemin complet. Il n'est pas dans le
   PATH. Après l'installeur :
   `& "$env:LOCALAPPDATA\Programs\Winsight\winsight-mcp.exe" --stop`. Avec
   l'archive portable, c'est le même fichier dans le dossier où elle a été
   extraite.
2. Les lectures et les attentes fonctionnent toujours. Une saisie en cours
   s'arrête entre deux caractères ; un glisser en cours est annulé avant le dépôt.
3. Pour autoriser de nouveau les actions, choisir "Reprendre Winsight", ou lancer
   le même `winsight-mcp.exe` avec `--resume`. Aucun outil ni redémarrage ne le
   fait.

## Refus et résultats inattendus

| Code | Que faire |
| ---- | --------- |
| `stopped_by_user` | Ne pas réessayer. Prévenir la personne et attendre qu'elle reprenne. |
| `policy_denied` | La liste de refus ou une liste d'autorisation exclut cette cible. Prévenir la personne ; ne pas la contourner avec un autre outil. |
| `own_host_protected` | La cible est l'application qui héberge le serveur. Travailler sur une autre application, ou demander à la personne de définir `WINSIGHT_ALLOW_OWN_HOST=1` et de redémarrer le client. |
| `target_disabled` | Rien n'a été envoyé. `wait_for_element` jusqu'à l'activation, puis `observe_scene`. |
| `process_exited` | L'application s'est terminée après l'action. Lire `evidence.exitCode`, puis `list_windows` ou `launch_app`. Ne pas répéter l'action. |
| `window_renamed` | La fenêtre existe encore sous un autre titre. `observe_scene`, puis vérifier avec le nouveau titre. |
| `expect_window_not_observed` | L'attente désigne une fenêtre qui n'a pas été observée. Reprendre un titre de `data.windows`, ou observer de nouveau. Rien n'a été envoyé. |
| `app_not_found` | Rien n'a été démarré. Rappeler `launch_app` avec l'`appId` exact d'un des `data.candidates`, ou utiliser `path`. |
| `app_ambiguous` | Rien n'a été démarré. Choisir un des `data.candidates` par son `appId`. Si la liste est vide, ne pas réessayer avec ce nom. |
| `activation_unconfirmed` | L'application peut encore démarrer. Ne pas rappeler `launch_app` tout de suite ; vérifier avec `list_windows`. |
| `desktop_changed` | Les fenêtres n'ont cessé de bouger pendant la copie d'écran. Rappeler `observe_desktop`. |
| `capture_point_unowned` | Rien n'a été envoyé. Le message dit de quel cas il s'agit. Fenêtre dessinée d'un autre processus : passer `data.processId` avec le même `captureId`. Fenêtre qui n'a donné aucun pixel : attendre et rappeler `observe_desktop`, ou la cibler et utiliser `capture_screenshot` avec `captureSource="screen"`. Fenêtre que Windows étire (`retryable: false`) : attendre ne sert à rien, la cibler et utiliser `capture_screenshot` avec `captureSource="screen"`. Fenêtre masquée ou pixel vide : `set_target` sur le processus visé puis `observe_desktop` à nouveau. |
| `background_unsupported` | Rien n'a été envoyé. Rappeler le même outil sans `backgroundOnly`, qui prend alors le focus, le pointeur ou le clavier. |
| `shared_host_process` | Le processus (`ApplicationFrameHost`, `explorer`) affiche aussi d'autres applications. Fermer une fenêtre avec `close_app(windowHandle)`, pris dans `list_windows` ou `data.suggestedArgs`. |
| `frame_content_unknown` | Avec une liste de refus, l'application empaquetée de la fenêtre est illisible. Restaurer la fenêtre si elle est réduite, observer, puis réessayer. |
| `target_process_replaced` | Le processus de la cible s'est terminé et son identifiant a été réutilisé. Rappeler `set_target`. |

## Limites connues

- Une fenêtre que Windows étire à l'échelle de son écran est unie dans l'image
  composée par `observe_desktop`. Utiliser `observe_scene`, ou
  `capture_screenshot` avec `captureSource="screen"`.
- Tant qu'une liste de refus est définie, une application empaquetée réduite doit
  être restaurée avant que `close_app` puisse la fermer.
- Les programmes lancés en administrateur sont hors d'atteinte depuis une session
  normale, comme l'écran de verrouillage et les invites UAC.

## Piloter UIA via MCP

Ne scriptez pas UIA en imbriquant du PowerShell ad hoc dans une session
d'agent. Utilisez plutôt le serveur MCP Winsight. Les scripts UIA en PowerShell
imbriqué masquent les échecs derrière des frontières de processus, entrent en
concurrence pour le focus du bureau et contournent la frontière des outils qui
convertit les échecs COM/UIA en JSON `OperationResult` récupérable.

Pour le débogage bas niveau, utilisez `inspect_ui_tree` pour découvrir les
localisateurs, puis pilotez la cible avec les outils MCP:

```json
{
  "tool": "send_key_chord",
  "arguments": {
    "processId": 14820,
    "chord": "Ctrl+Shift+N",
    "windowTitle": "Winsight Sample"
  }
}
```

```json
{
  "tool": "type_text",
  "arguments": {
    "processId": 14820,
    "automationId": "NoteInput",
    "text": "hello from UIA",
    "windowTitle": "Note",
    "focusWindow": true
  }
}
```

```json
{
  "tool": "wait_for_element",
  "arguments": {
    "processId": 14820,
    "automationId": "NoteInput",
    "condition": "value_equals",
    "expectedValue": "hello from UIA",
    "windowTitle": "Note"
  }
}
```

```json
{
  "tool": "wait_for_element",
  "arguments": {
    "processId": 14820,
    "automationId": "CountLabel",
    "condition": "stable_for",
    "stableForMs": 350,
    "pollIntervalMs": 50
  }
}
```

```json
{
  "tool": "hover_element",
  "arguments": {
    "processId": 14820,
    "automationId": "IncrementButton",
    "expectedTooltipText": "Increment counter by one"
  }
}
```

Pour les contrôles WPF dont le `Name` parent est un nom de type de view-model
et dont le libellé visible se trouve dans un élément enfant, utilisez
`descendantText` avec un critère de restriction habituel:

```json
{
  "tool": "get_element_state",
  "arguments": {
    "processId": 14820,
    "controlType": "Button",
    "descendantText": "Semantic Child Label"
  }
}
```

## Régression de l'audit de sécurité et portes de validation de la vision

Pour l'installation par l'utilisateur final, utilisez
`Winsight-Setup-<version>-win-x64.exe` et le guide anglais/français
`docs/installation.html`. L'installation s'effectue par utilisateur. Pour
l'empaquetage, installez Inno Setup 6.3 ou plus récent et lancez `tools/build-setup.ps1` depuis
Windows PowerShell 5.1 ou ultérieur. Utilisez un `-OutputDirectory` neuf pour
chaque build. La sortie comprend l'EXE d'installation, le ZIP portable,
`BUILD-COMMIT.txt` et `SHA256SUMS.txt`. Ensuite,
`tools/test-setup-update.ps1 -PayloadDirectory <OutputDirectory>\winsight-<version>-win-x64`
installe une copie de test depuis le dossier qui vient d'être construit, puis la met à jour pendant que des
serveurs tournent. Elle a sa propre identité et ne touche ni à l'installation réelle
ni aux réglages des clients.

Emplacements de configuration des clients:

| Client | Configuration utilisateur |
|---|---|
| Codex | `%USERPROFILE%\.codex\config.toml` (ou `CODEX_HOME`) |
| Claude Desktop | `%APPDATA%\Claude\claude_desktop_config.json` |
| Claude Code | `%USERPROFILE%\.claude.json` (ou `CLAUDE_CONFIG_DIR`) |
| Gemini CLI | `%USERPROFILE%\.gemini\settings.json` (ou `%GEMINI_CLI_HOME%\.gemini\settings.json`) |

L'installation préserve les autres entrées de serveur et les paramètres des
clients, mais peut normaliser la mise en forme. Fermez les clients avant toute
modification. Elle valide tous les fichiers sélectionnés avant d'écrire,
enregistre des sauvegardes à côté des fichiers et consigne les chemins traités
avec succès pour la désinstallation. Un échec de déclaration est signalé dans
l'assistant et renvoie le code de sortie 3 en mode silencieux; les journaux se
trouvent sous `%LOCALAPPDATA%\Winsight\logs`. Une déclaration Winsight en
conflit doit être supprimée dans le client avant de réessayer. La
désinstallation agit après confirmation, refuse les erreurs de configuration et
préserve les entrées redirigées ailleurs.

Une mise à jour ferme les serveurs Winsight en cours d'exécution du dossier mis à
jour, et aucun ne peut redémarrer tant que les fichiers ne sont pas remplacés: un
client qui essaie reçoit une erreur, redémarrez-le donc ensuite. Si un serveur ne
peut pas être fermé, par exemple parce qu'il a été lancé en tant qu'administrateur,
l'installeur ne modifie aucun fichier et le dit; en mode silencieux, il renvoie le
code de sortie 7. `/NOCLOSEAPPLICATIONS` ne ferme rien et donne le même refus tant
qu'un serveur tourne. Pour une mise à jour sans surveillance, passez
`/VERYSILENT /SUPPRESSMSGBOXES`. Si un autre programme tient un fichier de
Winsight pendant la copie, l'installeur demande de le fermer; avec `/SUPPRESSMSGBOXES`,
il s'arrête avec le code de sortie 5. Après toute copie interrompue,
`winsight-mcp.exe` manque: relancez l'installeur.

Une désinstallation faite pendant que des serveurs tournent nettoie les réglages des
clients mais laisse les fichiers utilisés, et les serveurs continuent: fermez
d'abord les clients.

Les formats de configuration ont été vérifiés par rapport à la documentation
officielle:
[documentation Codex](https://developers.openai.com/codex/mcp),
[documentation Claude Code](https://code.claude.com/docs/en/mcp),
[configuration Claude Desktop](https://modelcontextprotocol.io/docs/develop/connect-local-servers)
et [documentation Gemini CLI](https://geminicli.com/docs/tools/mcp-server/).

Lancez `dotnet test Winsight.slnx -c Release` sur un bureau Windows interactif.
`FieldReportScenarioTests` couvre sur des fenêtres réelles les correctifs du
rapport de terrain de la 0.5.0 (masque de bordure de la capture d'écran, repli
de langue OCR, retrait des titres, `actionableOnly` strict, `region_uniform`).
`AuditSafetyRegressionTests` et `AuditSafetyScenarioTests` couvrent la politique
de processus, la fermeture non forcée, les références en simulation, les échecs
de trace, l'unicité des artefacts, l'occlusion et les captures visuelles
périmées. L'option `--refuse-close` de l'exemple est une fixture de test qui
annule la fermeture; le nettoyage ne termine explicitement que les processus
appartenant aux tests.

Quand des hôtes MCP actifs verrouillent les sorties habituelles, compilez et
testez avec le même répertoire `--artifacts-path`. Définissez
`WINSIGHT_SAMPLE_APP_PATH` sur le `SampleWpfApp.exe` fraîchement compilé dans ce
répertoire pour que les tests E2E exercent l'exemple correspondant.

Les vrais tests d'intégration de la vision portent `Category=Vision`. Sans leurs
fixtures, ils sont signalés **Skipped**, jamais **Passed**. Pour valider le
modèle, provisionnez:

- `WINSIGHT_VISION_ONNX_PATH`: répertoire du modèle local exporté.
- `WINSIGHT_VISION_TEST_IMAGE`: capture d'écran de référence.
- `WINSIGHT_VISION_REF_DIR`: sortie du processeur de référence, y compris
  `pixel_values.f32`.

Lancez ensuite `dotnet test Winsight.slnx -c Release --filter Category=Vision --logger trx`.
N'acceptez cette porte de validation du modèle que lorsque les trois tests
sélectionnés réussissent sans aucun test ignoré. L'exécution CI ordinaire
conserve les artefacts TRX même au vert, afin que l'absence de fixtures reste
visible. Les tests de sécurité avec un grounder factice n'établissent pas la
précision du modèle.

`find_element_visually` conserve le HWND capturé, le PID propriétaire et le
rectangle. Une fenêtre déplacée, redimensionnée, désactivée, masquée ou détruite
exige une nouvelle capture. Un clic refusé renvoie `success: false` avec les
détails de l'ancrage et du clic. Utilisez `windowTitle` pour sélectionner
explicitement la fenêtre principale ou la fenêtre modale voulue.
`act_and_observe` rejette les identifiants de processus contradictoires entre
l'appel externe et l'étape.

Les écritures de traces et de relectures se font au mieux: un échec de stockage
préserve le résultat d'origine de l'outil, et une relecture indisponible n'a pas
de `tracePath`. Les noms de fichiers des captures d'écran incluent un suffixe
unique pour que des captures rapides en lot ne s'écrasent pas mutuellement.

## Hôtes connus qui rejettent les entrées synthétiques

Certaines applications hôtes Windows amènent Windows à rejeter les déplacements
de pointeur Win32 synthétiques (`SendInput` et `SetCursorPos`, où
`SetCursorPos` renvoie `FALSE` avec `GetLastError() == 0`) lorsqu'une VM
allumée est affichée dans l'onglet actif de la fenêtre au premier plan, quelle
que soit la façon dont elle a pris le premier plan et que le curseur soit dans
la fenêtre ou en dehors, même à niveau d'intégrité Medium identique.

La liste des hôtes est configurable via
`WINSIGHT_SYNTHETIC_INPUT_REJECTING_HOSTS` (noms de processus séparés par des
virgules, sans `.exe`, valeur par défaut `vmware,vmware-vmx,vmplayer`; une
valeur vide désactive la liste par défaut).

| Processus | Comportement observé | Contournements recommandés |
|---|---|---|
| `vmware`, `vmware-vmx`, `vmplayer` (VMware Workstation / Player) | Lorsqu'une VM allumée est affichée dans l'onglet actif de la fenêtre au premier plan, tous les déplacements synthétiques de pointeur échouent (`SetCursorPos` renvoie `FALSE`, `err=0`) et les outils pointeur renvoient `foreground_rejects_synthetic_input`. L'interface hôte VMware sans VM en cours d'exécution dans l'onglet actif accepte les entrées synthétiques. Aucune préférence connue de VMware ne corrige le cas d'une VM allumée. Les outils clavier (`send_key_chord`, `type_keys`, repli clavier de `type_text`) s'exécutent normalement et joignent un avertissement `foreground_may_reject_synthetic_input`. | Basculer vers un autre onglet (sans VM allumée) ou mettre une autre fenêtre au premier plan. Utiliser les patrons UI Automation (`click_element`, `select_item`, `act_verified` avec actions UIA) pour l'interface hôte de VMware, et `vmsight` pour les entrées dans la VM invitée. |

Utilisez `diagnose_pointer` pour comparer les quatre méthodes de déplacement du
pointeur face à la fenêtre de premier plan courante, `ClipCursor`,
`GetCursorInfo` et le contexte d'entrée du processus.

