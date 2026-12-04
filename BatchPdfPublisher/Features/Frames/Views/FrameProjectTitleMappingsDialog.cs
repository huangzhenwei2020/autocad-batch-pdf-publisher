using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;

namespace BatchPdfPublisher.Views
{
    internal static class FrameProjectTitleMappingsDialog
    {
        internal static bool Show(Window owner, FrameProjectTitle title, FrameDefinition frame,
            IReadOnlyList<FrameTitleAttribute> attributes)
        {
            var window = BppDialog.Create("图框属性对应", 740, 480);
            window.SetResourceReference(FrameworkElement.StyleProperty, typeof(Window));
            var root = new DockPanel { Margin = new Thickness(12) };
            window.Content = root;

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            header.Children.Add(Label(frame.SelectionName, bold: true));
            header.Children.Add(Label(title.Project.Name + " · 保存后，同一工程再次使用此图框时会自动应用。"));
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var cancel = new Button { Content = "取消", MinWidth = 76, IsCancel = true };
            var save = new Button { Content = "保存对应", MinWidth = 100, IsDefault = true };
            save.SetResourceReference(FrameworkElement.StyleProperty, "BppPrimary");
            actions.Children.Add(cancel);
            actions.Children.Add(save);
            DockPanel.SetDock(actions, Dock.Right);
            footer.Children.Add(actions);
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            error.SetResourceReference(TextBlock.ForegroundProperty, "BppMuted");
            footer.Children.Add(error);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var table = new StackPanel();
            table.Children.Add(Row(Label("项目类目", bold: true), Label("当前资料", bold: true), Label("图框属性", bold: true)));
            root.Children.Add(new ScrollViewer { Content = table, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var pickers = new List<(ProjectDrawingField Field, ComboBox Picker)>();
            foreach (var field in title.Workspace.Fields)
            {
                var auto = FrameProjectTitle.AutoTag(field, frame, attributes);
                var options = new List<TagOption>
                {
                    new TagOption(null, auto == null ? "自动匹配" : "自动 · " + auto),
                    new TagOption("", "不写入")
                };
                options.AddRange(attributes.Select(item => new TagOption(item.Tag, item.Tag)));
                title.Mappings.TryGetValue(field.Id, out var saved);
                var selected = options.FirstOrDefault(item => string.Equals(item.Tag, saved, StringComparison.OrdinalIgnoreCase));
                if (selected == null)
                {
                    selected = new TagOption(saved, "缺失 · " + saved);
                    options.Add(selected);
                }
                var picker = new ComboBox { ItemsSource = options, DisplayMemberPath = "Caption", SelectedItem = selected };
                System.Windows.Automation.AutomationProperties.SetName(picker, field.Name + "对应属性");
                picker.SelectionChanged += (sender, args) => picker.ToolTip = (picker.SelectedItem as TagOption)?.Caption;
                picker.ToolTip = selected.Caption;
                table.Children.Add(Row(Label(field.Name), Label(field.Read(title.Project.Name, title.Scope)), picker));
                pickers.Add((field, picker));
            }

            save.Click += (sender, args) =>
            {
                var draft = new Dictionary<string, string>(title.Mappings, StringComparer.OrdinalIgnoreCase);
                foreach (var (field, picker) in pickers)
                {
                    var tag = ((TagOption)picker.SelectedItem).Tag;
                    if (tag == null) draft.Remove(field.Id);
                    else draft[field.Id] = tag;
                }
                var repeated = pickers.Select(row => draft.TryGetValue(row.Field.Id, out var tag)
                        ? tag : FrameProjectTitle.AutoTag(row.Field, frame, attributes))
                    .Where(tag => !string.IsNullOrEmpty(tag))
                    .GroupBy(tag => tag, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(group => group.Count() > 1);
                if (repeated != null)
                {
                    error.Text = "属性「" + repeated.Key + "」对应了多个类目，请调整后保存。";
                    return;
                }
                try { title.SaveMappings(draft); }
                catch (Exception exception) { error.Text = exception.Message; return; }
                window.DialogResult = true;
            };
            return BppDialog.Show(window, owner) == true;
        }

        private static Border Row(UIElement field, UIElement value, UIElement mapping)
        {
            var row = new Grid { MinHeight = 40 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            row.Children.Add(field);
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            Grid.SetColumn(mapping, 2);
            row.Children.Add(mapping);
            var border = new Border { Child = row, BorderThickness = new Thickness(0, 0, 0, 1) };
            border.SetResourceReference(Border.BorderBrushProperty, "BppBorder");
            return border;
        }

        private static TextBlock Label(string text, bool bold = false) => new TextBlock
        {
            Text = text, ToolTip = text, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };

        private sealed class TagOption
        {
            internal TagOption(string tag, string caption) { Tag = tag; Caption = caption; }
            internal string Tag { get; }
            public string Caption { get; }
        }
    }
}
