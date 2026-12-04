using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BatchPdfPublisher.BuildingModel;

namespace BatchPdfPublisher.Views
{
    public partial class ProjectWorkspaceWindow
    {
        internal void SelectDrawingScope(string identity)
        {
            var scope = Scopes.Items.Cast<ProjectDrawingScope>()
                .FirstOrDefault(item => item.Identity == identity || item.FloorId != null &&
                    (identity ?? "").StartsWith(item.Identity + "/to/", StringComparison.Ordinal));
            if (scope != null) Scopes.SelectedItem = scope;
        }

        private void Scope_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (_workspace != null) RenderFields();
        }

        private void RenderFields()
        {
            FieldRows.Children.Clear();
            if (_workspace.Fields.Count == 0)
            {
                FieldRows.Children.Add(new TextBlock { Text = "尚未配置图框类目。", Margin = new Thickness(3, 7, 0, 0) });
                return;
            }
            var scope = Scopes.SelectedItem as ProjectDrawingScope;
            var title = FieldRow();
            title.Background = (Brush)Resources["Soft"];
            AddColumn(title, HeaderCell("类目"), 0);
            AddColumn(title, HeaderCell("填入图框的文字"), 1);
            FieldRows.Children.Add(title);
            foreach (var field in _workspace.Fields)
            {
                var grid = FieldRow();
                var textbox = new TextBox
                {
                    Text = field.Read(_project.Name, scope), Margin = new Thickness(0, 0, 7, 0),
                    AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 85,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                };
                System.Windows.Automation.AutomationProperties.SetName(textbox, field.Name);
                textbox.TextChanged += (sender, args) => { field.Write(scope, textbox.Text); SetDirty(true); };
                AddColumn(grid, new TextBlock
                {
                    Text = field.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = field.Name, Margin = new Thickness(0, 0, 7, 0)
                }, 0);
                AddColumn(grid, textbox, 1);
                var button = new Button
                {
                    Content = "从 CAD 获取", IsEnabled = _pickText != null,
                    ToolTip = _pickText == null ? "在 CAD 或独立工作台的当前图纸中拾取文字" : "点选文字或图块属性",
                    Foreground = (Brush)Resources["BlueInk"]
                };
                ToolTipService.SetShowOnDisabled(button, true);
                button.Click += async (sender, args) => await PickTextAsync(textbox);
                AddColumn(grid, button, 2);
                FieldRows.Children.Add(grid);
            }
        }

        private async Task PickTextAsync(TextBox row)
        {
            if (_busy) return;
            try
            {
                _busy = true;
                var value = await _pickText(this);
                if (value != null) row.Text = value;
                else Status.Text = "未读取文字";
            }
            catch (Exception error) { Status.Text = error.Message; }
            finally { _busy = false; }
        }

        private static TextBlock HeaderCell(string text) =>
            new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };

        private static Grid FieldRow()
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 4), MinHeight = 35 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star), MinWidth = 67 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
            return grid;
        }

        private void ManageFields_Click(object sender, RoutedEventArgs args)
        {
            var fields = _workspace.Fields.Select(field => field.Copy()).ToList();
            var rows = new StackPanel();
            var panel = new StackPanel();
            var head = FieldRow();
            AddColumn(head, HeaderCell("类目名称"), 0);
            AddColumn(head, HeaderCell("默认取值"), 1);
            panel.Children.Add(head);
            panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 345, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var choices = new[]
            {
                new SourceChoice(ProjectDrawingSource.Manual, "手填或拾取"), new SourceChoice(ProjectDrawingSource.Project, "项目列表名称"),
                new SourceChoice(ProjectDrawingSource.Subproject, "当前子项目"), new SourceChoice(ProjectDrawingSource.Building, "当前楼栋"),
                new SourceChoice(ProjectDrawingSource.Floor, "当前楼层")
            };
            TextBox AddRow(ProjectDrawingField field)
            {
                var row = FieldRow();
                var input = new TextBox { Text = field.Name ?? "", Margin = new Thickness(0, 0, 7, 0) };
                input.TextChanged += (s, e) => field.Name = input.Text;
                AddColumn(row, input, 0);
                var choice = new ComboBox
                {
                    ItemsSource = choices, DisplayMemberPath = "Name", SelectedValuePath = "Source",
                    SelectedValue = field.Source, Margin = new Thickness(0, 0, 7, 0)
                };
                choice.SelectionChanged += (s, e) => { if (choice.SelectedValue is ProjectDrawingSource source) field.Source = source; };
                AddColumn(row, choice, 1);
                AddColumn(row, ActionButton("移除", () => { fields.Remove(field); rows.Children.Remove(row); }), 2);
                rows.Children.Add(row);
                return input;
            }
            foreach (var field in fields) AddRow(field);
            panel.Children.Add(ActionButton("＋ 添加类目", () =>
            {
                var field = new ProjectDrawingField();
                fields.Add(field);
                AddRow(field).Focus();
            }));
            if (!EditDialog("管理图框类目", panel, "应用", () => fields.All(field => !string.IsNullOrWhiteSpace(field.Name))
                && fields.Select(field => field.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == fields.Count,
                "类目名称不能为空或重复。")) return;
            _workspace.Fields = fields;
            RenderFields();
            SetDirty(true);
        }

        private sealed class SourceChoice
        {
            public ProjectDrawingSource Source { get; }
            public string Name { get; }
            public SourceChoice(ProjectDrawingSource source, string name) { Source = source; Name = name; }
        }
    }
}
