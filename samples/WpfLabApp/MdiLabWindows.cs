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

using System.Drawing;
using System.Windows.Forms;

namespace Winsight.Samples.WpfLab;

/// <summary>
/// A WinForms MDI frame with one child window, plus a modeless dialog owned by
/// the frame: the two kinds of window UI Automation nests under another one.
/// </summary>
internal static class MdiLabWindows
{
    private const string FrameTitle = "Winsight Lab - MDI";
    private const string ChildTitle = "MDI child";
    private const string DialogTitle = "Winsight Lab - MDI dialog";
    private const int FrameWidth = 500;
    private const int FrameHeight = 380;
    private const int ChildWidth = 420;
    private const int ChildHeight = 260;
    private const int DialogWidth = 260;
    private const int DialogHeight = 120;
    private const int DialogOffset = 520;
    private const int ControlWidth = 180;
    private const int ControlHeight = 30;
    private const int ControlSpacing = 40;
    private const int ControlMargin = 12;
    private const int LongTextLength = 600;
    private const char LongTextFill = 'x';

    public static void Show()
    {
        Form frame = new()
        {
            Text = FrameTitle,
            IsMdiContainer = true,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(0, 0),
            Size = new Size(FrameWidth, FrameHeight),
        };
        CreateChild(frame).Show();
        frame.Show();
        CreateDialog().Show(frame);
    }

    private static Form CreateChild(Form frame)
    {
        Form child = new()
        {
            MdiParent = frame,
            Name = "MdiChild",
            Text = ChildTitle,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(0, 0),
            Size = new Size(ChildWidth, ChildHeight),
        };
        Label state = Place(new Label { Name = "MdiClickState", Text = "not clicked" }, row: 0);
        Button button = Place(new Button { Name = "MdiChildButton", Text = "Child button" }, row: 1);
        button.Click += (_, _) => state.Text = "clicked";
        child.Controls.Add(state);
        child.Controls.Add(button);
        child.Controls.Add(Place(new Button { Name = "MdiDisabledButton", Text = "Disabled button", Enabled = false }, row: 2));
        child.Controls.Add(Place(new TextBox { Name = "MdiLongText", Text = new string(LongTextFill, LongTextLength) }, row: 3));
        return child;
    }

    private static Form CreateDialog()
    {
        Form dialog = new()
        {
            Text = DialogTitle,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(DialogOffset, 0),
            Size = new Size(DialogWidth, DialogHeight),
        };
        dialog.Controls.Add(Place(new Button { Name = "MdiDialogButton", Text = "Dialog button" }, row: 0));
        return dialog;
    }

    private static T Place<T>(T control, int row)
        where T : Control
    {
        control.SetBounds(ControlMargin, ControlMargin + (row * ControlSpacing), ControlWidth, ControlHeight);
        return control;
    }
}
