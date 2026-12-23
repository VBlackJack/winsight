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

namespace Winsight.Mcp.Tools;

/// <summary>The kinds a native expectation may name, and what each one needs.</summary>
internal static class ExpectationKinds
{
    public const string Exists = "exists";
    public const string Absent = "absent";
    public const string Value = "value";
    public const string Name = "name";
    public const string ValueContains = "value_contains";
    public const string NameContains = "name_contains";
    public const string Selected = "selected";
    public const string Toggle = "toggle";
    public const string Focused = "focused";
    public const string Visible = "visible";
    public const string SelectedItem = "selected_item";
    public const string WindowOpen = "window_open";
    public const string WindowClosed = "window_closed";
    public const string Managed = "managed";
    public const string AnyChange = "any_change";
    public const string VisualChange = "visual_change";

    public const string LocatorRequiredMessage = "Exact AutomationId or Name locator is required.";

    public const string ToggleRefusedMessage = "Toggle expectation accepts on, off, true, false or indeterminate.";

    private const string PlaceholderText = "preview";
    private const string PlaceholderBoolean = "true";

    private static readonly string[] All =
    [
        Exists, Absent, Value, Name, ValueContains, NameContains, Selected, Toggle, Focused, Visible,
        SelectedItem, WindowOpen, WindowClosed, Managed, AnyChange, VisualChange,
    ];

    // Without a locator these read the element that was acted on.
    private static readonly string[] ActedElement =
    [
        Value, Name, ValueContains, NameContains, Selected, Toggle, Focused, Visible,
    ];

    public static string UnknownKindMessage { get; } = $"Unknown expectation kind. Accepted: {string.Join(", ", All)}.";

    public static bool IsKnown(string? kind) => All.Contains(kind, StringComparer.Ordinal);

    public static bool MayOmitLocator(string? kind) => ActedElement.Contains(kind, StringComparer.Ordinal);

    /// <summary>A value that passes validation for an expected text supplied only at run time.</summary>
    public static string Placeholder(string? kind) =>
        kind is Selected or Focused or Visible or Toggle ? PlaceholderBoolean : PlaceholderText;

    /// <summary>One vocabulary for a toggle state, in any case, mapped to the names UI Automation uses.</summary>
    public static bool TryParseToggle(string? text, out string? state)
    {
        state = text?.ToLowerInvariant() switch
        {
            "on" or "true" => "On",
            "off" or "false" => "Off",
            "indeterminate" => "Indeterminate",
            _ => null,
        };
        return state is not null;
    }
}
