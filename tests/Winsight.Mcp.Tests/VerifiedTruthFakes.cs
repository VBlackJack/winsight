// Copyright 2026 Julien Bombled
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Text.Json;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A driver over a scripted scene that pages and truncates like the real one. Nothing is dispatched.</summary>
internal sealed class TruthDriver : ISceneDriver
{
    public const long MainHandle = 42;
    public const string MainTitle = "App - Main";

    private static readonly WindowBounds Bounds = new(0, 0, 800, 600);

    public List<SceneElement> Elements { get; } = [Element("e1", "Button", "Save")];

    public string Title { get; set; } = MainTitle;

    /// <summary>The walk itself was cut, whatever the number of elements asked for.</summary>
    public bool WalkCut { get; set; }

    /// <summary>The answer of a locator search when it must differ from the page.</summary>
    public Func<ElementLocator, IReadOnlyList<SceneElement>>? Matching { get; set; }

    public Func<SceneElement, ElementState?> Pinned { get; set; } = _ => null;

    /// <summary>What Act does; by default it dispatches and succeeds.</summary>
    public Func<Action, OperationResult> OnAct { get; set; } = dispatch =>
    {
        dispatch();
        return OperationResult.Ok();
    };

    public int Acts { get; private set; }

    public List<SceneAction> Actions { get; } = [];

    public SceneCapture Capture(int processId, string? title, int maximum, TimeSpan? timeBudget = null, TimeProvider? timeProvider = null)
    {
        bool cut = WalkCut || Elements.Count > maximum;
        string? reason = WalkCut ? TraversalTruncationReasons.TimeBudget : cut ? TraversalTruncationReasons.MaxResults : null;
        return new SceneCapture(Windows(processId), Elements.Take(maximum).ToList(), cut, "uia", TruncationReason: reason);
    }

    public SceneCapture CaptureMatching(int processId, string? title, ElementLocator target, TimeSpan? timeBudget = null)
    {
        IReadOnlyList<SceneElement> matches = Matching?.Invoke(target)
            ?? Elements.Where(e => LocatorMatcher.Matches(target, e.Locator.AutomationId, e.Name, null, e.Role)).ToList();
        return new SceneCapture(Windows(processId), matches, WalkCut, "uia",
            TruncationReason: WalkCut ? TraversalTruncationReasons.TimeBudget : null);
    }

    public ElementState? ReadPinned(int processId, SceneElement element) => Pinned(element);

    public OperationResult Act(SceneElement node, SceneAction action, IReadOnlyList<SceneElement> additional, Action beforeDispatch)
    {
        Actions.Add(action);
        return OnAct(() =>
        {
            beforeDispatch();
            Acts++;
        });
    }

    public WindowDescriptor Window(int processId, long handle, string title) =>
        new(processId, handle, title, "app", handle == MainHandle, 0, 0, 800, 600);

    private WindowDescriptor[] Windows(int processId) => [Window(processId, MainHandle, Title)];

    public static SceneElement Element(string reference, string role, string name, string source = "uia") =>
        new(reference, source, role, name, null, true, true, false, null, Bounds, ["activate", "set_value"],
            new WindowIdentity(Environment.ProcessId, MainHandle, Bounds),
            new ElementLocator(Name: name, ControlType: role), "id-" + reference);

    public static ElementState State(string name = "Save", string? value = null, string? toggle = null) =>
        new("", name, "Button", "Button", MainTitle, true, true, false, value, toggle, null, null, 0, 0, 800, 600);
}

/// <summary>The verified tools over a <see cref="TruthDriver"/>, with no desktop state and no real window.</summary>
internal sealed class TruthHarness
{
    public TruthHarness()
    {
        SceneServices baseline = SceneServices.Default;
        SceneServices services = new(
            Driver, baseline.Windows, baseline.ManagedState, baseline.ElementState,
            baseline.WebView2, baseline.Capture, baseline.Invoker, baseline.VisualDiffer, baseline.Ocr,
            baseline.Profiles, Memory)
        {
            EvaluateSessionLock = () => null,
            EvaluateYield = () => null,
            ListWindows = pid => Current ?? [Driver.Window(pid, TruthDriver.MainHandle, Driver.Title)],
            ProbeExit = (_, _) => _probe?.Invoke() ?? (Driver.Acts > 0 ? Exit : null),
        };
        Store = new SceneStore(services);
    }

    private Func<ProcessExit?>? _probe;

    public TruthDriver Driver { get; } = new();

    /// <summary>Answer the exit probe from a script instead of <see cref="Exit"/>.</summary>
    public void UseExitProbe(Func<ProcessExit?> probe) => _probe = probe;

    public SessionMemory Memory { get; } = new();

    public SceneStore Store { get; }

    /// <summary>The windows seen after the action; the observed ones when null.</summary>
    public IReadOnlyList<WindowDescriptor>? Current { get; set; }

    /// <summary>How the process ended once the action was sent; still running when null.</summary>
    public ProcessExit? Exit { get; set; }

    public SceneStore.Entry Observe() => VerifiedSceneTool.Capture(Store, Environment.ProcessId, title: null);

    public async Task<JsonElement> Act(
        SceneExpectation expect, string action = "activate", string? text = null, SceneStore.Entry? entry = null, bool dryRun = false)
    {
        SceneStore.Entry observation = entry ?? Observe();
        SceneAction request = new(observation.Id, "e1", action, expect, Text: text, TimeoutMs: 1, DryRun: dryRun);
        return GuardrailScope.Parse(await VerifiedSceneTool.Execute(Store, request, TestContext.Current.CancellationToken));
    }

    public static string Status(JsonElement result) => result.GetProperty("status").GetString()!;
}
