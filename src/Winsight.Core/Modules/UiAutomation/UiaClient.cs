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

using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// The only place that creates a UI Automation client. By default UI Automation
/// focuses a target before most pattern calls, which would move the keyboard of
/// the person using the desktop. The setting cannot be turned off for one action
/// only: on a WPF window, the first client of this process that reaches the window
/// decides for the later ones, and that client is usually an observation.
/// So it is off everywhere, and an ordinary action focuses its target itself.
/// </summary>
internal static class UiaClient
{
    public static UIA3Automation Create()
    {
        UIA3Automation automation = new();
        automation.NativeAutomation2.AutoSetFocus = 0;
        return automation;
    }

    /// <summary>
    /// Focuses an element just before the pattern call of an ordinary action, never
    /// for a background-only one. Best effort: many elements refuse the focus and
    /// still accept the call, and a stale element fails on the call itself.
    /// </summary>
    public static void FocusBeforePattern(AutomationElement element)
    {
        try
        {
            // Not element.Focus(): FlaUI attaches to the input queue of the target's window.
            element.FrameworkAutomationElement.SetFocus();
        }
        catch (Exception ex) when (
            SafeUiaProperties.IsIgnorableUiaException(ex) || ex is NotImplementedException or ArgumentException)
        {
            // The action does not depend on the focus. A provider may answer with any COM error,
            // which .NET turns into these types.
        }
    }
}
