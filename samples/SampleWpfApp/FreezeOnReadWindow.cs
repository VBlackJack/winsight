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

using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Winsight.Samples.SimpleCounter;

/// <summary>
/// A window that stops answering as soon as a UI Automation client reads the name of its last button.
/// </summary>
internal sealed class FreezeOnReadWindow : Window
{
    private const string WindowTitle = "Winsight Sample - Freezes when read";
    private const double WindowWidth = 320;
    private const double WindowHeight = 240;
    private const double ContentMargin = 16;

    public FreezeOnReadWindow()
    {
        Title = WindowTitle;
        Width = WindowWidth;
        Height = WindowHeight;
        StackPanel panel = new() { Margin = new Thickness(ContentMargin) };
        panel.Children.Add(Named(new Button { Content = "First ordinary" }, "FirstOrdinaryButton"));
        panel.Children.Add(Named(new Button { Content = "Second ordinary" }, "SecondOrdinaryButton"));
        panel.Children.Add(Named(new FreezingButton { Content = "Freezes" }, "FreezeOnReadButton"));
        Content = panel;
    }

    private static Button Named(Button button, string automationId)
    {
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private sealed class FreezingButton : Button
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new FreezingPeer(this);
    }

    private sealed class FreezingPeer(Button owner) : ButtonAutomationPeer(owner)
    {
        // Longer than every bound of the scenarios, and short enough that the process
        // does not outlive a test host that died.
        private static readonly TimeSpan FreezeDuration = TimeSpan.FromSeconds(120);

        // The method through which WPF serves a property to a UI Automation client.
        private const string ClientReadMethod = "GetPropertyValue";

        protected override string GetNameCore()
        {
            // WPF reads names itself while it lays a window out, as soon as some client listens to
            // events: that read must not freeze, or the window would hang before anything asked.
            if (!new StackTrace().GetFrames().Any(
                    frame => frame.GetMethod() is { Name: ClientReadMethod } method &&
                        method.DeclaringType == typeof(AutomationPeer)))
            {
                return base.GetNameCore();
            }
            // Thread.Sleep and not a managed wait, which on an STA thread still answers sent messages.
            Thread.Sleep(FreezeDuration);
            Environment.Exit(0);
            return string.Empty;
        }
    }
}
