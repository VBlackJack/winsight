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

/// <summary>A driver over several windows that filters, pages and cuts captures like the real one.</summary>
internal sealed class WindowedDriver : ISceneDriver
{
    public const long MainHandle = 42;
    public const long OtherHandle = 43;
    public const string MainTitle = "App - Main";
    public const string OtherTitle = "App - Settings";

    private static readonly WindowBounds Bounds = new(0, 0, 800, 600);

    public List<(long Handle, string Title)> Windows { get; } = [(MainHandle, MainTitle)];

    public List<SceneElement> Elements { get; } = [];

    /// <summary>Why the walk of the current capture is cut, else null.</summary>
    public Func<string?> WalkReason { get; set; } = () => null;

    /// <summary>Runs before every page capture and may throw.</summary>
    public Action BeforeCapture { get; set; } = () => { };

    /// <summary>Runs before every locator search and may throw.</summary>
    public Action BeforeSearch { get; set; } = () => { };

    /// <summary>What the application does with the input.</summary>
    public Action OnAct { get; set; } = () => { };

    public Func<SceneElement, ElementState?> Pinned { get; set; } = _ => null;

    public int Acts { get; private set; }

    public SceneCapture Capture(int processId, string? title, int maximum, TimeSpan? timeBudget = null, TimeProvider? timeProvider = null)
    {
        BeforeCapture();
        List<SceneElement> walked = Walked(title);
        string? walk = WalkReason();
        bool cut = walk is not null || walked.Count > maximum;
        return new SceneCapture(
            Descriptors(processId), walked.Take(maximum).ToList(), cut, "uia",
            TruncationReason: walk ?? (cut ? TraversalTruncationReasons.MaxResults : null));
    }

    public SceneCapture CaptureMatching(int processId, string? title, ElementLocator target, TimeSpan? timeBudget = null)
    {
        BeforeSearch();
        List<SceneElement> matches = Walked(title)
            .Where(e => LocatorMatcher.Matches(target, e.Locator.AutomationId, e.Name, null, e.Role))
            .ToList();
        return new SceneCapture(Descriptors(processId), matches, false, "uia");
    }

    public ElementState? ReadPinned(int processId, SceneElement element) => Pinned(element);

    public OperationResult Act(SceneElement node, SceneAction action, IReadOnlyList<SceneElement> additional, Action beforeDispatch)
    {
        beforeDispatch();
        Acts++;
        OnAct();
        return OperationResult.Ok();
    }

    public WindowDescriptor[] Descriptors(int processId) => Windows
        .Select(w => new WindowDescriptor(processId, w.Handle, w.Title, "app", w.Handle == MainHandle, 0, 0, 800, 600))
        .ToArray();

    public void Add(int count, string role = "Button", long window = MainHandle)
    {
        for (int i = 0; i < count; i++)
        {
            Elements.Add(Element("e" + (Elements.Count + 1), role, role + " " + (Elements.Count + 1), window));
        }
    }

    public static SceneElement Element(string reference, string role, string name, long window = MainHandle) =>
        new(reference, "uia", role, name, null, true, true, false, null, Bounds, ["activate", "set_value"],
            new WindowIdentity(Environment.ProcessId, window, Bounds),
            new ElementLocator(Name: name, ControlType: role), "id-" + reference);

    private List<SceneElement> Walked(string? title) => Windows
        .Where(w => title is null || w.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
        .SelectMany(w => Elements.Where(e => e.Window.Handle == w.Handle))
        .ToList();
}

/// <summary>The verified tools over a <see cref="WindowedDriver"/>.</summary>
internal sealed class WindowedHarness
{
    private bool _ended;

    public WindowedHarness()
    {
        SceneServices baseline = SceneServices.Default;
        SceneServices services = new(
            Driver, baseline.Windows, baseline.ManagedState, baseline.ElementState,
            baseline.WebView2, baseline.Capture, baseline.Invoker, baseline.VisualDiffer, baseline.Ocr,
            baseline.Profiles, Memory)
        {
            EvaluateSessionLock = () => null,
            EvaluateYield = () => null,
            ListWindows = pid => Driver.Descriptors(pid),
            ProbeExit = (_, _) => _ended ? new ProcessExit(0) : null,
        };
        Store = new SceneStore(services);
    }

    public WindowedDriver Driver { get; } = new();

    public SessionMemory Memory { get; } = new();

    public SceneStore Store { get; }

    /// <summary>From now on the exit probe says the process ended.</summary>
    public void EndProcess() => _ended = true;

    public SceneStore.Entry Observe(string? title = null, string? filterText = null) =>
        VerifiedSceneTool.Capture(Store, Environment.ProcessId, title, filterText: filterText);

    public async Task<JsonElement> Act(SceneExpectation expect, SceneStore.Entry? entry = null, bool observeAfter = false)
    {
        SceneStore.Entry observation = entry ?? Observe();
        SceneAction request = new(
            observation.Id, observation.Capture.Elements[0].Ref, "activate", expect, TimeoutMs: 1, ObserveAfter: observeAfter);
        return GuardrailScope.Parse(await VerifiedSceneTool.Execute(Store, request, TestContext.Current.CancellationToken));
    }
}
