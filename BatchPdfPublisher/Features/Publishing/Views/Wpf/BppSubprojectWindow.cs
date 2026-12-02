using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;

namespace BatchPdfPublisher.Views
{
    internal sealed class BppSubprojectWindow : Window
    {
        private readonly string _folder;
        private readonly ProjectProfile _project;
        private readonly int _revision;
        private readonly HashSet<string> _savedIds;
        private readonly ObservableCollection<BuildingSubproject> _rows;
        private readonly List<BuildingModelCatalogEntry> _models;
        private readonly DataGrid _grid = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            SelectionMode = DataGridSelectionMode.Single, Margin = new Thickness(0, 6, 0, 10)
        };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap };

        internal BppSubprojectWindow(string folder, ProjectProfile project)
        {
            _folder = folder;
            _project = project;
            var saved = BuildingModelCatalog.Subprojects(folder, out _revision);
            _savedIds = new HashSet<string>(saved.Select(row => row.Id));
            _rows = new ObservableCollection<BuildingSubproject>(saved);
            _models = BuildingModelCatalog.List(folder);

            Title = "子项目与正式模型 · " + project.Name;
            Width = 880;
            Height = 590;
            MinWidth = 660;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/BatchPdfPublisher;component/Features/Publishing/Views/Wpf/BppTheme.xaml", UriKind.Relative)
            });
            SetResourceReference(StyleProperty, typeof(Window));
            BppDialog.ConfigureWindow(this);

            var root = new DockPanel { Margin = new Thickness(16) };
            var header = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            header.Children.Add(new TextBlock
            {
                Text = "子项目与正式模型", FontSize = 21, FontWeight = FontWeights.SemiBold
            });
            var tools = new WrapPanel { Margin = new Thickness(0, 9, 0, 2) };
            tools.Children.Add(Button("新建子项目", () => Add(new BuildingSubproject())));
            tools.Children.Add(Button("载入旧分组", LoadLegacy));
            tools.Children.Add(Button("移除待新增项", RemoveDraft));
            header.Children.Add(tools);
            root.Children.Add(header);

            var footer = new DockPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(actions, Dock.Right);
            var cancel = Button("取消", () => DialogResult = false);
            cancel.IsCancel = true;
            actions.Children.Add(cancel);
            var save = Button("保存子项目", Save);
            save.SetResourceReference(StyleProperty, "BppPrimary");
            actions.Children.Add(save);
            footer.Children.Add(actions);
            _status.Text = "在表中填写名称和栋号，再为每栋楼选择正式模型。";
            footer.Children.Add(_status);
            root.Children.Add(footer);

            var choices = new List<ModelChoice> { new ModelChoice(null, "未绑定") };
            choices.AddRange(_models.Where(model => model.Available).Select(model =>
                new ModelChoice(model.Id, model.Name + " · " + Path.GetDirectoryName(model.ModelPath))));
            choices.AddRange(saved.Where(row => row.ModelId != null && !choices.Any(choice => Same(choice.Id, row.ModelId)))
                .Select(row => new ModelChoice(row.ModelId, "原绑定模型不可用 · " + row.DisplayName)));
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = "栋号", Binding = new Binding(nameof(BuildingSubproject.Number)), Width = 88
            });
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = "子项目名称", Binding = new Binding(nameof(BuildingSubproject.Name)),
                Width = new DataGridLength(2, DataGridLengthUnitType.Star)
            });
            _grid.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "正式建筑模型", ItemsSource = choices, DisplayMemberPath = nameof(ModelChoice.Label),
                SelectedValuePath = nameof(ModelChoice.Id),
                SelectedValueBinding = new Binding(nameof(BuildingSubproject.ModelId)),
                Width = new DataGridLength(3, DataGridLengthUnitType.Star)
            });
            _grid.ItemsSource = _rows;
            _grid.SelectionChanged += (sender, args) => ShowCandidates();
            root.Children.Add(_grid);
            Content = root;
        }

        private static Button Button(string label, Action click)
        {
            var button = new Button { Content = label };
            button.Click += (sender, args) => click();
            return button;
        }

        private void Add(BuildingSubproject row)
        {
            _rows.Add(row);
            _grid.SelectedItem = row;
            _grid.ScrollIntoView(row);
        }

        private void RemoveDraft()
        {
            if (_grid.SelectedItem is BuildingSubproject row && !_savedIds.Contains(row.Id))
                _rows.Remove(row);
            else
                _status.Text = "请选择本次新建或从旧分组载入的待新增项。";
        }

        private void LoadLegacy()
        {
            var names = (_project.BuildingOrder ?? new List<string>())
                .Concat(_project.SelectedPublishBuildings ?? new List<string>())
                .Concat((_project.SavedSheets ?? new List<SheetCatalogItem>()).Select(sheet => sheet.Building))
                .ToList();
            string stairWarning = null;
            try
            {
                // Read the project-local preset without invoking the stair editor's migration.
                var safeName = _project.Name.Trim();
                foreach (var character in Path.GetInvalidFileNameChars())
                    safeName = safeName.Replace(character, '_');
                if (safeName.Length > 60)
                    safeName = safeName.Substring(0, 60);
                var preset = Path.Combine(UserDataPaths.RootDirectory, "楼梯大样", "项目", safeName, "最近使用方案.json");
                if (File.Exists(preset))
                    using (var stream = new FileStream(preset, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        names.Add(((StairPreset)new DataContractJsonSerializer(typeof(StairPreset)).ReadObject(stream))?.BuildingNumber);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SerializationException)
            {
                stairWarning = " 楼梯最近方案读取失败：" + error.Message;
            }

            int added = 0;
            foreach (var name in names.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (_rows.Any(row => Same(row.Name, name) || Same(row.Number, name)))
                    continue;
                Add(new BuildingSubproject { Name = name });
                added++;
            }
            _status.Text = added == 0 ? "没有可新增的旧分组。" + stairWarning
                : $"已载入 {added} 个待确认子项目。选中一行可查看模型候选。" + stairWarning;
        }

        private void ShowCandidates()
        {
            if (!(_grid.SelectedItem is BuildingSubproject row))
                return;
            var sourceDrawings = (_project.SavedSheets ?? new List<SheetCatalogItem>())
                .Where(sheet => Same(sheet.Building, row.Name) || Same(sheet.Building, row.Number))
                .Select(sheet => sheet.SourceFile)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList();
            var candidates = _models.Where(model => model.Available && (Same(model.Name, row.Name) ||
                Same(model.Name, row.Number) || model.Drawings.Any(drawing => sourceDrawings.Any(path => Same(path, drawing.Path)))))
                .Select(model => model.Name).ToList();
            _status.Text = candidates.Count == 0 ? "请根据工程核对并选择正式模型。"
                : "可能匹配的模型：" + string.Join("、", candidates) + "。请核对后选择。";
        }

        private void Save()
        {
            if (!_grid.CommitEdit(DataGridEditingUnit.Cell, true) || !_grid.CommitEdit(DataGridEditingUnit.Row, true))
                return;
            try
            {
                BuildingModelCatalog.SaveSubprojects(_folder, _revision, _rows);
                DialogResult = true;
            }
            catch (Exception error) { _status.Text = error.Message; }
        }

        private static bool Same(string a, string b) =>
            !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        [DataContract]
        private sealed class StairPreset
        {
            [DataMember] public string BuildingNumber { get; set; }
        }

        internal sealed class ModelChoice
        {
            internal ModelChoice(string id, string label) { Id = id; Label = label; }
            public string Id { get; }
            public string Label { get; }
        }
    }
}
