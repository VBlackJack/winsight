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

using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace Winsight.Samples.WpfLab;

/// <summary>
/// Virtualized controls that display only a few of their items, each with a
/// readout of its selection and scroll position.
/// </summary>
internal sealed class LongListsWindow : Window
{
    private const string WindowTitle = "Winsight Lab - Long lists";
    // Small enough to stay on a 1024x768 screen at 200 % scaling.
    private const int WindowWidth = 500;
    private const int WindowHeight = 380;
    private const int Columns = 5;
    private const int ListHeight = 90;
    private const int GroupedListHeight = 120;
    private const int DropDownHeight = 80;
    private const int CellMargin = 4;
    private const int RowCount = 60;
    private const int ArchiveCount = 5;
    private const int HugeRowCount = 5000;
    private const int ClosedGroupCount = 12;
    private const int OpenGroupCount = 3;
    private const string ClosedGroup = "Closed";
    private const string OpenGroup = "Open";
    private const string RowPrefix = "Row ";
    private const string ArchivePrefix = "Old ";
    private const string IconText = "icon";
    private const string WithdrawnText = "Withdrawn";
    private const string NoSelection = "-";

    private readonly UniformGrid _cells = new() { Columns = Columns };

    public LongListsWindow()
    {
        Title = WindowTitle;
        Width = WindowWidth;
        Height = WindowHeight;
        Left = 0;
        Top = 0;

        Button focusTarget = new() { Content = "Focus target", Margin = new Thickness(CellMargin) };
        AutomationProperties.SetAutomationId(focusTarget, "LongListsFocus");
        DockPanel.SetDock(focusTarget, Dock.Top);
        DockPanel root = new();
        root.Children.Add(focusTarget);
        root.Children.Add(_cells);
        Content = root;

        AddScrolling("LongPlainList", new ListBox { ItemsSource = Names(RowPrefix, RowCount) });
        AddScrolling("LongMemberList", new ListBox
        {
            ItemsSource = Rows(RowCount),
            DisplayMemberPath = nameof(LongRow.Name),
        });
        AddScrolling("LongNamedList", CreateNamedList());
        AddCombo("LongCombo", CreateVirtualizingCombo(Names(RowPrefix, RowCount)));
        AddScrolling("LongTree", CreateTree());
        AddScrolling("LongGrid", CreateGrid());
        AddScrolling("HugeList", new ListBox
        {
            ItemsSource = Rows(HugeRowCount),
            DisplayMemberPath = nameof(LongRow.Name),
        });
        AddScrolling("LongGroupedList", CreateGroupedList(), GroupedListHeight);
        AddCombo("PlainCombo", new ComboBox { ItemsSource = new[] { null, "Alpha", "Beta" } });
        // The application keeps the last item of these three out of sight.
        AddCombo("CollapsedCombo", new ComboBox
        {
            ItemsSource = new object[] { "Alpha", "Beta", CollapsedEntry("Alphabet") },
        });
        // Containers that the application creates itself answer before they are displayed.
        AddCombo("LongDeclaredCombo", CreateVirtualizingCombo(Names(RowPrefix, RowCount)
            .Select(name => new ComboBoxItem { Content = name })
            .Append(CollapsedEntry(WithdrawnText))
            .ToArray()));
        AddScrolling("LongDeclaredTree", new TreeView
        {
            ItemsSource = Names(RowPrefix, RowCount)
                .Select(name => new TreeViewItem { Header = name })
                .Append(new TreeViewItem { Header = WithdrawnText, Visibility = Visibility.Collapsed })
                .ToArray(),
        });
    }

    private static ComboBoxItem CollapsedEntry(string text) =>
        new() { Content = text, Visibility = Visibility.Collapsed };

    private static ComboBox CreateVirtualizingCombo(IEnumerable items) => new()
    {
        ItemsSource = items,
        ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel))),
        MaxDropDownHeight = DropDownHeight,
    };

    private static string[] Names(string prefix, int count) => Enumerable.Range(1, count)
        .Select(i => prefix + i.ToString(CultureInfo.InvariantCulture))
        .ToArray();

    private static LongRow[] Rows(int count) =>
        Names(RowPrefix, count).Select(name => new LongRow(name)).ToArray();

    private static ListBox CreateNamedList()
    {
        FrameworkElementFactory panel = new(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        FrameworkElementFactory icon = new(typeof(TextBlock));
        icon.SetValue(TextBlock.TextProperty, IconText);
        icon.SetValue(MarginProperty, new Thickness(0, 0, CellMargin, 0));
        panel.AppendChild(icon);
        FrameworkElementFactory name = new(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(LongRow.Name)));
        panel.AppendChild(name);

        Style container = new(typeof(ListBoxItem));
        container.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(LongRow.Name))));
        return new ListBox
        {
            ItemsSource = Rows(RowCount),
            ItemTemplate = new DataTemplate { VisualTree = panel },
            ItemContainerStyle = container,
        };
    }

    // The closed group is never expanded; the open one is expanded by its trigger.
    private static ListBox CreateGroupedList()
    {
        ListCollectionView view = new(Group(ClosedGroup, ClosedGroupCount)
            .Concat(Group(OpenGroup, OpenGroupCount))
            .ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(LongRow.Group)));

        FrameworkElementFactory expander = new(typeof(Expander), "expander");
        expander.SetBinding(HeaderedContentControl.HeaderProperty, new Binding(nameof(CollectionViewGroup.Name)));
        expander.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        ControlTemplate template = new(typeof(GroupItem)) { VisualTree = expander };
        DataTrigger open = new() { Binding = new Binding(nameof(CollectionViewGroup.Name)), Value = OpenGroup };
        open.Setters.Add(new Setter(Expander.IsExpandedProperty, true, "expander"));
        template.Triggers.Add(open);
        Style container = new(typeof(GroupItem));
        container.Setters.Add(new Setter(TemplateProperty, template));

        ListBox list = new()
        {
            ItemsSource = view,
            DisplayMemberPath = nameof(LongRow.Name),
            // Otherwise WPF selects the first row of the view.
            IsSynchronizedWithCurrentItem = false,
        };
        list.GroupStyle.Add(new GroupStyle { ContainerStyle = container });
        return list;
    }

    private static IEnumerable<LongRow> Group(string group, int count) =>
        Names(group + " ", count).Select(name => new LongRow(name, group));

    private static TreeView CreateTree()
    {
        FrameworkElementFactory name = new(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(LongNode.Name)));
        Style container = new(typeof(TreeViewItem));
        container.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(LongNode.IsExpanded))));
        return new TreeView
        {
            ItemTemplate = new HierarchicalDataTemplate
            {
                ItemsSource = new Binding(nameof(LongNode.Children)),
                VisualTree = name,
            },
            ItemContainerStyle = container,
            ItemsSource = new[]
            {
                // The collapsed node comes first so that it is displayed.
                new LongNode("Archive", Leaves(ArchivePrefix, ArchiveCount)),
                new LongNode("Servers", Leaves(RowPrefix, RowCount)) { IsExpanded = true },
            },
        };
    }

    private static LongNode[] Leaves(string prefix, int count) =>
        Names(prefix, count).Select(name => new LongNode(name, [])).ToArray();

    private static DataGrid CreateGrid()
    {
        DataGrid grid = new()
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            ItemsSource = Names(RowPrefix, RowCount).Select(name => new LongGridRow(name)).ToArray(),
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(LongGridRow.Name)) });
        return grid;
    }

    private void AddScrolling(string automationId, Control control, int height = ListHeight)
    {
        control.Height = height;
        VirtualizingPanel.SetIsVirtualizing(control, true);
        TextBlock state = AddCell(automationId, control);
        int offset = 0;
        void Refresh() => state.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"selected={DisplayName(control is Selector list ? list.SelectedItem : ((TreeView)control).SelectedItem)} offset={offset}");

        if (control is Selector selector)
        {
            selector.SelectionChanged += (_, _) => Refresh();
        }
        else
        {
            ((TreeView)control).SelectedItemChanged += (_, _) => Refresh();
        }
        control.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            offset = (int)e.VerticalOffset;
            Refresh();
        }));
        Refresh();
    }

    private void AddCombo(string automationId, ComboBox combo)
    {
        TextBlock state = AddCell(automationId, combo);
        void Refresh() => state.Text =
            $"selected={DisplayName(combo.SelectedItem)} open={(combo.IsDropDownOpen ? "true" : "false")}";

        combo.SelectionChanged += (_, _) => Refresh();
        combo.DropDownOpened += (_, _) => Refresh();
        combo.DropDownClosed += (_, _) => Refresh();
        Refresh();
    }

    private TextBlock AddCell(string automationId, Control control)
    {
        AutomationProperties.SetAutomationId(control, automationId);
        TextBlock state = new();
        AutomationProperties.SetAutomationId(state, automationId + "State");
        StackPanel cell = new() { Margin = new Thickness(CellMargin) };
        cell.Children.Add(state);
        cell.Children.Add(control);
        _cells.Children.Add(cell);
        return state;
    }

    private static string DisplayName(object? item) => item switch
    {
        string text => text,
        LongRow row => row.Name,
        LongNode node => node.Name,
        LongGridRow row => row.Name,
        ContentControl { Content: string text } => text,
        HeaderedItemsControl { Header: string text } => text,
        _ => NoSelection,
    };

    // Before it is displayed, an item is known by this key, not by the text it shows.
    private sealed class LongRow(string name, string group = "")
    {
        public string Name { get; } = name;

        public string Group { get; } = group;

        public override string ToString() => "Key " + Name;
    }

    private sealed class LongGridRow(string name)
    {
        public string Name { get; } = name;

        public override string ToString() => Name;
    }

    private sealed class LongNode(string name, LongNode[] children)
    {
        public string Name { get; } = name;

        public LongNode[] Children { get; } = children;

        public bool IsExpanded { get; set; }

        public override string ToString() => Name;
    }
}
