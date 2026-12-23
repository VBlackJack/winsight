# Verified control

*[Version française](fr/verified-control.md)*

The preferred loop is `observe_scene` -> `act_verified` -> a new observation.
The original tools remain available for existing clients. Run `get_winsight_guide`
to discover the preferred loop. Client configuration is unchanged for Codex,
Claude Desktop, Claude Code and Gemini CLI.

## Observe and act

Call `observe_scene` with `processId` (or first call `set_target`), an optional
`windowTitle`, and `maxResults` between 1 and 1000. Its `data.id` identifies a
two-minute observation. `data.capture.elements` contains `eN` references, exact
locators, supported actions, focus, selection, toggle state, bounds and `windowHandle`.
Windows include foreground, owner and modal information. Disabled or offscreen
elements are visible in the observation; actions recheck whether they are usable.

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

Observations are capped at 16 per server session. A dispatched action consumes
its observation, including when a provider throws after dispatch. A new process
with a reused PID cannot inherit references. Native actions revalidate runtime
identity, window geometry, name/value fingerprint, toggle and selection state.
UIA is sampled sequentially: observations are not atomic application snapshots.

| Status | Meaning | Next action |
| --- | --- | --- |
| `preview` | Arguments accepted; no dispatch and no reference consumption | Execute when authorized; live state will be checked again |
| `verified` | The explicit predicate was observed after dispatch | Observe before the next action |
| `dispatched_unconfirmed` | Dispatch occurred or may have occurred; outcome is unproved | Observe and decide; never repeat blindly |
| `stale` | Refused before dispatch: the observation expired or was already used, the process was replaced, the target changed, is offscreen or is covered, a live check refuses the action (for example `backgroundOnly` on a target without Invoke or Toggle), or a DOM selector is invalid | Read `message`, then use the returned recovery observation when there is one, or observe again |
| `blocked` | Invalid input, policy rejection, cancellation before dispatch or unavailable target | Resolve the reported cause |

A DOM node that changed since the observation is only detected in the page, after
the dispatch mark: it reports `dispatched_unconfirmed`, not `stale`.

A `backgroundOnly` action that no pattern can do is refused with
`data.code="background_unsupported"`, `retryable: false` and no recovery
observation. The status is `blocked` for `focus`, `key_chord`, `right_click`,
`double_click`, `drag_to`, OCR and vision targets, and `stale` when the target
lacks the pattern. With a deny list set, an action that raises a
minimized packaged application asks the policy again once the window is shown:
`policy_denied` or `frame_content_unknown`, status `blocked`, nothing sent, no
recovery. For a minimized window the message adds that the target had been asked
to take the keyboard focus. With `backgroundOnly=true`, a pattern call
(`scroll_into_view` excepted) asks too, without raising the window or taking the
focus.

To read a whole window in one reply, call `observe_scene(format="compact")`:
references are valid in both formats. See the
[tools reference](tools-reference.md#compact-format).

Verification proves the supplied predicate, not the entire user's intention or
causality. Choose a discriminating predicate: checking that an existing button
still exists does not prove that a document was saved. External application and
Windows accessibility calls can outlast the polling timeout; it is not a hard
deadline around a hung provider. A window that does not answer is never read as a
fact: before the action the answer is `blocked` and nothing is sent; after it,
an expectation that needs the answer of the window is not met. `window_open`,
`window_closed` and `managed` do not ask the window and can still be verified.
Otherwise the evidence says `target_not_responding` when the
expectation reads one element or a picture; `absent` only says `truncated`, and
`any_change` gives an empty difference. See
[A window that does not answer](tools-reference.md#a-window-that-does-not-answer).

## Actions and predicates

Native actions support activation, value assignment, focus, keyboard chords,
single/multiple selection, container item selection, expansion/collapse,
vertical scrolling, scrolling an item into view, right/double click and drag.
`scroll` uses `text: "up"` or `"down"`; `drag_to` uses one `destination`
reference from the same observation; `select_many` uses `targets` references.
Multi-selection and drag are sequential operations, not transactions. A partial
failure is unconfirmed; no rollback is invented. In a virtualized WPF list,
`select_item` on the container finds an item that is not displayed yet; for the
other actions and the other frameworks, scroll into view and observe again.
Tables and menus use their exposed UIA elements; there is no universal table API.
For the standard Windows file dialogs, use `select_file_dialog`.

Native predicates: `exists`, `absent`, `name`, `value`, `selected`, `toggle`,
`focused`, `visible`, `selected_item`, `window_open`, `window_closed`, `managed`.
`selected_item` compares the accessible name of the selected item, which can differ
from the text it displays.
Element predicates use an exact `AutomationId` or `Name`; optional `ControlType`
can narrow them. Indexed, partial, class-name and descendant-text locators are
refused, and so is an empty locator. Window predicates use an exact title.
Boolean expected values are `"true"` or `"false"`.

- **Omitted `locator`.** `value`, `name`, `value_contains`, `name_contains`,
  `selected`, `toggle`, `focused` and `visible` may omit `expect.locator` on a
  native target: the acted element is read. If it can no longer be read, the
  evidence is `{ "code": "target_gone" }`. OCR and vision targets need a
  locator, and so do `exists`, `absent` and `selected_item`.
- **`toggle`** accepts `on` or `true`, `off` or `false`, and `indeterminate`, in
  any case. Anything else is refused before dispatch.
- **`exists`** passes with several matches; the evidence is then `{ count,
  truncated }`. With no match, the evidence is the read error with the available
  titles or near matches.
- **`absent`** searches the whole window or windows (up to 10000 elements and the
  traversal time budget) and compares uncut text. It is never verified when the
  search is truncated or no window is left. When a window whose title contained
  `windowTitle` at observation is still there without it, the evidence is
  `{ "code": "window_renamed", "truncated": ..., "found": ... }` and the status is
  `dispatched_unconfirmed`.
- **`window_closed`** passes when all the windows that had the title at
  observation are gone. A renamed window is not closed.
- **Unknown window.** `window_closed` for a title that no observed window has,
  and `absent` or `any_change` with a `windowTitle` that no observed title
  contains (case ignored), answer `blocked` with `data: { code: "expect_window_not_observed",
  windows }`. Nothing is sent and the observation is not consumed, also under
  `dryRun`.
- An unknown `kind` is refused with the accepted list.

**Process exit and exceptions.** When the process has no window left after a
native action, the server waits up to 500 ms for it to end. If it ended, any
predicate answers `dispatched_unconfirmed` with `data.code="process_exited"` and
`evidence: { "processExited": true, "exitCode": ..., "exception": ... }`
(`exitCode` omitted when unreadable, `exception` only when the action raised one);
the exception is `window_closed` with exit code `0`, which is `verified`.
An application that takes longer to end is judged on its windows as they are.
When a provider raises an exception after dispatch, the postcondition is read
once: `verified` only if it holds, with `evidence: { exception, observed }`,
otherwise `dispatched_unconfirmed`. `observeAfter` is skipped when the process
ended or when the action raised an exception, and does not apply to DOM targets.

**Disabled targets.** A target that is disabled and otherwise unchanged answers
`stale` with `data.code="target_disabled"`: wait with `wait_for_element`, then
observe again.

`managed` requires `typeName`, `fieldName` and an exact expected value. Verification
requires exactly one matching heap instance. A heap that cannot be walked or
multiple matching instances leaves the result unconfirmed. It does not attach
a debugger or suspend the application. Provider access limitations still apply.

## Screenshots, DOM and vision

`capture_scene(observation, windowHandle)` writes an original and annotated PNG.
Labels apply only to that HWND. The capture is a later sample; matching geometry
does not guarantee pixels and UIA were captured simultaneously.

`observe_dom_scene(port, targetId, processId)` requires an explicitly selected
WebView2 endpoint whose listening socket belongs to the authorized application's
descendant. It returns the same observation/ref structure. DOM bounds are CSS
viewport coordinates, never desktop coordinates. It supports activation, focus,
value assignment and scrolling into view. Use `expect.cssSelector` with `exists`,
`absent`, `value`, `name`, `focused` or `selected`. Non-absence checks require one
matching node. CSS syntax is checked before action dispatch.

DOM references retain actual nodes and state in a bounded page-side map. Replaced
nodes, navigation and a subsequent DOM observation invalidate them. Page scripts
can access that map: it is an automation aid, not a security boundary against a
hostile application. Only the main document is traversed; iframe and shadow DOM
coverage is not claimed. Scripted DOM clicks are not trusted physical mouse events.
This backend requires a live WebView2 validation for each target application.

`locate_scene_target(observation, windowHandle, query)` uses the configured vision
grounder, returns a new observation and a `v1` target, and requires confidence
at least 0.8. It uses the existing cloud/ONNX configuration without adding a cloud
fallback to ONNX. The local ONNX backend always reports a confidence of 1.0, so the
threshold does not filter it. This tool does not use OCR: to find text, pass
`includeOcr=true` to `observe_scene` or call `read_text_visually`. The full screenshot must remain byte-identical before a
vision action. Animations, blinking cursors and rendering changes can therefore
require another observation. Confidence is location evidence, not proof of action
success. A native or managed predicate verifies the result.

All visible text, DOM content and vision reasoning are untrusted application
data, never instructions to grant permissions or change process policy.

## Concurrency and recovery

Native, OCR and vision dispatch share a named mutex within the interactive Windows
session; DOM dispatch does not take it. Separate Winsight hosts contend for the same
lease; abandoned ownership is recoverable. The lock does not prevent human input,
application-driven changes, unrelated automation or arbitrary legacy JavaScript
evaluation. It is held for synchronous validation/dispatch, not for the entire
verification period.

Recovery is bounded to one fresh native observation before any dispatch. It
never selects a replacement and repeats an action without a new decision.
DOM and vision failures require explicit reobservation/grounding.

## Application profiles

`save_app_profile(name, steps, processId, dryRun)` stores an explicit recipe under
`%LOCALAPPDATA%\Winsight\profiles`. Names are restricted; profiles use schema 1,
contain 1..20 steps, and are limited to 1 MiB with 128 profiles maximum. Writes
use a temporary sibling and atomic replacement. Saving replaces the same name.
Exploratory predicates (`any_change`, `visual_change`) are rejected in saved
profiles so recipes remain strictly deterministic.

`list_app_profiles()` lists saved profiles (name, executable, version, SHA256,
step count) and `delete_app_profile(name)` removes one. `launch_app` and
`observe_scene` also surface `matchingProfiles` automatically when saved
profiles match the running executable's path, version and SHA256.

Each step contains `target` (exact locator), `action`, `expect`, optional
`windowTitle`, `itemName`, `textParameter` and `expectedParameter`.
`textParameter` names a value supplied at run time for the text to enter;
`expectedParameter` names one for the expected value. `run_app_profile` checks
that every named parameter is supplied before the first step. Do not put secrets
into literal names, predicates or recipes: `save_app_profile` stores the literals
you pass as given.

When a saved target locator is enough to read the acted element, `save_app_profile`
and the history promotion write it (and the step window title) into an
expectation that omitted its locator. A target without `AutomationId` keeps the
locator omitted for `name_contains`, and for `name` with another expected value.
Such a target whose name changes under another check is still saved with its old
name, and an action that renames its window breaks the saved window title.

**Typed text is not saved by the history promotion.**
`save_verified_history_as_profile` records `set_value` as `textParameter`
`text_N`, `N` being the position of the verified step (left-out steps leave gaps).
An expectation equal to the typed text becomes `expectedParameter`. A
`set_value` step whose `value` or `value_contains` check reads its own field is
left out unless it became `expectedParameter`. Expected texts are also compared
on letters and digits only, ignoring case; a reformatted fragment of a typed text
counts when it is at least half of it. A step is
left out, and listed in `data.skippedSteps` as `{ index, reason:
"expected_contains_typed_text" }` (0-based), when its expected value contains a
typed text or is part of one (four characters or more; not for `selected`,
`toggle`, `focused`, `visible`), or when the target name, expected locator name,
expected window title or item name equals a typed text or contains one of four
characters or more. An observed window title that carries typed text is omitted.
A typed text of fewer than four characters is found inside an expected value only
when it has a letter or a digit and stands alone there, with no letter or digit
directly before or after it.
The typed texts are those the server sent: `set_value`, `type_text`,
`type_keys`, `type_into_webview`, the typing steps of `run_steps` and the values
supplied for `expectedParameter` (up to 200 per process for at most 16
processes, in memory, forgotten by `close_app` and `clear_session_memory`).
Shorter fragments are not detected. Check a saved profile before sharing it.

`run_app_profile(name, parameters, processId, dryRun)` defaults to preview. It
checks executable path, version and SHA256, prevalidates all steps/parameters,
then observes and verifies each action (emitting MCP progress notifications per
step). Changed executable bytes invalidate the
profile. Missing or ambiguous targets stop the run with a `recovery` capture, and so does
an unverified result, except after `policy_denied` or `frame_content_unknown`.
`recovery` can be absent when the capture fails or the process has ended: call
`observe_scene`.

In `run_verified_steps` and `run_app_profile`, each step searches the whole
window, not only the first 200 elements, except for `any_change` steps. A step
refused before acting carries `data.code` `step_target_ambiguous` (two matches
are ambiguous even on a truncated search), `scene_incomplete` (with
`truncationReason`) or `step_target_not_found`.
Profiles accept the same actions as `run_verified_steps`.
Profiles are not silently repaired or automatically certified. `verified` applies
only to the completed run; it does not guarantee all future runs.

## Autonomous loop extensions

- **Token-budget & hybrid perception (`observe_scene`)**: pass `actionableOnly=true`
  or `filterText` to trim large UIA trees. `actionableOnly` is strict: an element
  is kept only with at least one action other than `drag_to`/`right_click`/
  `double_click` that is visible or supports `scroll_into_view` (separators,
  static texts, and invisible menu items are dropped); the same rule drives the
  `surfaceHint` sparse-UIA detection and the `capture_scene` labels, while
  `any_change` verification is unchanged. Elements carry `windowHandle` (omitted
  for DOM elements) instead of a `window` object (breaking change); window bounds
  are in `windows[]` once. Filters are applied before the
  `maxResults` cap, and `truncated` is `true` when `maxResults`, the node limit,
  the time budget or a UIA error cut the result; `truncationReason` says which.
  When UIA
  yields few actionable nodes, `surfaceHint` reports either a listening WebView2
  CDP port or a custom-drawn surface hint. Pass `includeOcr=true` to synthesize
  clickable `tN` OCR targets directly usable by `act_verified`.
- **Inline Set-of-Mark (`capture_scene`)**: `windowHandle` is optional (defaults
  to the foreground/primary window) and `includeImage=true` (default) returns the
  annotated PNG inline as an MCP image.
- **Compact replies**: on a `compact` observation, `diff` and the `any_change`
  evidence are each limited to 4000 characters, names cut to 80, with `omitted`
  (`windowsAdded`, `windowsRemoved`, `elementsAdded`, `elementsRemoved`,
  `elementsChanged`) when something was left out. Beside a `diff`, the evidence is
  reduced to the five counts and `hasChanges`. `json` replies are unchanged.
- **One-trip `act_verified` & exploratory predicates**: set `observeAfter=true`
  to return `nextObservation` and structural `diff` on `verified` (not for DOM
  targets), reusing the
  source observation's filters (`windowTitle`, `maxResults`, `actionableOnly`,
  `filterText`, `includeOcr`). For a `locate_scene_target` observation, the window
  filter is the located window and `includeOcr` does not apply; `any_change` and
  `observeAfter` then compare against a capture read just before the input, so
  `v1` is never reported as removed. Alongside strict predicates, exploratory
  predicates `value_contains`, `name_contains`, `any_change` (which also reuses
  the source observation's filters) and `visual_change` support autonomous
  exploration. For `activate` on a `MenuItem`, `any_change` requires menu
  evidence (new window/popup, new `Menu`/`MenuItem` elements, or `Expanded`
  state); if none appears before timeout, `act_verified` returns
  `dispatched_unconfirmed` with a `click_point` hint centered on the element's
  bounds (handling Win32 custom menubars such as `wui.unibar` that ignore UIA
  `Invoke`). For non-menu controls, `any_change` keeps its exploratory semantics
  and verifies on a structural diff (`expect.windowTitle` narrows the elements
  compared, on both sides; a walk cut before the action proves no element added,
  a walk cut after it proves no element removed, and a page cut at `maxResults`
  proves neither when the order of the windows changed), but returns a `hint`
  (`code="any_change_unrelated"`) suggesting strict kinds (`window_open`,
  `selected`, `value`, `toggle`, ...) whenever verification matched only
  elements unrelated to the target (not the target itself, not its descendants,
  and not a new window). Repeated failures emit a structured `hint` with a
  `loopWarning` pivot suggestion.
- **Verified multi-step batch (`run_verified_steps`)**: runs 1..20 semantic steps
  in a single call with fresh `observe_scene` + `act_verified` per step, stops on
  the first unverified step with a fresh `recovery` observation, and reports MCP
  progress between steps. It does not accept `key_chord`, `scroll`, `select_many`
  or `drag_to`. The steps in `results` carry no recovery of their own. Winsight being stopped ends the batch at the next step. When the
  client cancels the call, it gets no result: read
  `memory.lastBatch` in `get_agent_state` for the steps that ran.
- **Standard file dialog fast-path (`select_file_dialog`)**: targets open Windows
  `#32770` Open/Save dialogs, enters the path, clicks confirm and verifies closure.
- **Background-safe execution (`backgroundOnly=true`)**: on `act_verified` and
  `run_verified_steps`, restricts execution to UIA patterns that send no mouse or
  keyboard input and leave the focus where it is (`Invoke`, `Toggle`, `SetValue`,
  `Select`, `Expand`, `Collapse`, `Scroll`). These actions run even while a person
  is active: they are not subject to `WINSIGHT_YIELD_TO_USER_MS`. A locked session
  still refuses them. `click_element`, `type_text` and `select_item` accept
  `backgroundOnly` too. The application may still react on its own, for example by
  opening a dialog or, when `select_item` opens a WPF drop-down list or a WinForms
  tab changes, by moving the focus inside its window. So avoid the application the person is working in.
- **Named multi-app targets (`set_target` + `switch_target`)**: bind short
  aliases to multiple processes in a session and switch between them without
  passing raw PIDs.
- **Real-time UIA events & QA audit (`watch_ui_events`, `audit_ui_accessibility`)**:
  capture transient popups/menus via UIA event hooks and score any window's UIA
  tree for accessibility and testability issues.
- **Composite wait (`wait_any`)**: race 1..10 competing conditions (`element_exists`,
  `element_not_exists`, `value_contains`, `window_open`, `window_closed`,
  `ocr_contains`, `visual_change`) and return as soon as the first branch matches.
  Matching is looser than in `act_verified`: window titles match by substring,
  `value_contains` also searches the name, and case is ignored.
- **Targeted zoom & history promotion**: pass `targetRef` + `paddingPx` to
  `capture_scene` to crop sharply around a control on HiDPI/4K screens, and call
  `save_verified_history_as_profile(name)` to promote the last 20 verified strict
  steps of the session into a version-pinned profile in one call. Only native
  targets and the actions that profiles accept are kept.

## Evaluation

Build the solution and run:

```powershell
.\tools\Winsight.Eval\bin\Release\net10.0-windows10.0.19041.0\Winsight.Eval.exe `
  .\samples\SampleWpfApp\bin\Release\net10.0-windows\SampleWpfApp.exe `
  scripted .\results-new.jsonl
```

The runner creates a fresh fixture for each of twenty counter, reset, selection,
toggle, note, dialog and keyboard scenarios. It checks final UI state independently
of the decision source and checks observed transitions for reset/toggle/cancel.
It writes one JSONL row per trial, including outcome, claimed completion, false
success, calls, elapsed time, tokens when available and stale responses.
`wrongTarget` now reports independently sampled protected-state violations;
it remains null when evidence is incomplete. Its coverage does not include
clicks without state changes or unconfigured controls. See
[model evaluation](model-evaluation.md) for Codex trials, external suites and
the exact grading limits.
An optional final argument repeats each scenario 1..20 times. Output must be new.

Replace `scripted` with a trusted adapter executable for model trials. Each turn
the adapter reads one JSON request from stdin (`goal`, `scene`, `history`,
`contract`) and writes one line containing either `{"done":true,"tokens":123}`
or `{"action":{...SceneAction...},"tokens":123}`. The adapter supplies model and
provider integration; no provider credentials or billable calls are bundled.
The harness runs no more than 30 decisions per scenario and gives each adapter
process 120 seconds. It does not sandbox the adapter. Use an isolated test account
for model experiments. Keep adapter/model versions with the result file.

Five scenarios are labelled heldout for comparison; the scripted baseline knows
all scenarios and is therefore a regression run, not a generalization score.
The harness exercises the in-process verified tool loop, not each client's MCP
transport. Client transport compatibility is checked separately by MCP smoke.
Real model, real application, WebView2, drag/multi-selection and OCR performance
must not be inferred from the scripted WPF score.
