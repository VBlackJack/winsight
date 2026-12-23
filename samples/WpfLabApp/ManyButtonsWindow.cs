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

using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Winsight.Samples.WpfLab;

/// <summary>More buttons than one scene lists, and a readout of the last one pressed.</summary>
internal sealed class ManyButtonsWindow : Window
{
    private const string WindowTitle = "Winsight Lab - Many buttons";
    private const int ButtonCount = 250;
    private const int WindowWidth = 640;
    private const int WindowHeight = 480;
    private const string NoneText = "Pressed: none";

    public ManyButtonsWindow()
    {
        Title = WindowTitle;
        Width = WindowWidth;
        Height = WindowHeight;
        Left = 0;
        Top = 0;

        TextBlock pressed = new() { Text = NoneText };
        AutomationProperties.SetAutomationId(pressed, "ManyButtonsPressed");
        WrapPanel buttons = new();
        for (int i = 1; i <= ButtonCount; i++)
        {
            string number = i.ToString(CultureInfo.InvariantCulture);
            Button button = new() { Content = "Item " + number };
            AutomationProperties.SetAutomationId(button, "ManyButton" + number);
            button.Click += (_, _) => pressed.Text = "Pressed: " + number;
            buttons.Children.Add(button);
        }
        DockPanel.SetDock(pressed, Dock.Top);
        DockPanel root = new();
        root.Children.Add(pressed);
        root.Children.Add(new ScrollViewer { Content = buttons });
        Content = root;
    }
}
