using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using BatchPdfPublisher.BuildingModel;

namespace BatchPdfPublisher.Views
{
    public partial class ProjectWorkspaceWindow
    {
        private List<BuildingModelCatalogEntry> _models;
        private readonly Dictionary<string, List<StoreyModel>> _storeys =
            new Dictionary<string, List<StoreyModel>>(StringComparer.OrdinalIgnoreCase);

        private IReadOnlyList<StoreyModel> LoadFloors(BuildingSubproject building)
        {
            if (building.ModelId == null)
                return (building.DrawingFloors ?? new List<ProjectDrawingFloor>()).Select(floor =>
                    new StoreyModel { Id = floor.Id, Name = floor.Name }).ToList();
            if (_storeys.TryGetValue(building.ModelId, out var floors)) return floors;
            var model = _models?.FirstOrDefault(entry => entry.Available && entry.Id == building.ModelId);
            floors = new List<StoreyModel>();
            if (model != null)
            {
                try { floors = BuildingModelJson.LoadModel(model.ModelPath).Storeys.OrderBy(item => item.Elevation).ToList(); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is System.Runtime.Serialization.SerializationException || error is InvalidOperationException)
                { Status.Text = "正式模型楼层读取失败 · " + error.Message; }
            }
            _storeys[building.ModelId] = floors;
            return floors;
        }

        internal static List<ProjectDrawingScope> BuildScopes(ProjectDrawingWorkspace workspace,
            Func<BuildingSubproject, IReadOnlyList<StoreyModel>> loadFloors)
        {
            var entries = new List<ProjectDrawingScope> { new ProjectDrawingScope { Caption = "工程总图" } };
            foreach (var group in workspace.Groups)
            {
                entries.Add(new ProjectDrawingScope { Caption = group.Name, Group = group });
                foreach (var building in workspace.Buildings.Where(item => item.GroupId == group.Id))
                {
                    var caption = group.Name + " / " + building.DisplayName;
                    entries.Add(new ProjectDrawingScope { Caption = caption, Group = group, Building = building });
                    entries.AddRange(loadFloors(building).Select(floor => new ProjectDrawingScope
                    {
                        Caption = caption + " / " + floor.Name, Group = group, Building = building, FloorId = floor.Id, FloorName = floor.Name
                    }));
                }
            }
            return entries;
        }

        private void RefreshScopes()
        {
            var id = (Scopes.SelectedItem as ProjectDrawingScope)?.Identity;
            var scopes = BuildScopes(_workspace, LoadFloors);
            Scopes.ItemsSource = scopes;
            Scopes.SelectedItem = scopes.FirstOrDefault(item => item.Identity == id) ?? scopes[0];
            GroupCount.Text = _workspace.Groups.Count + " 个";
            BuildingCount.Text = _workspace.Buildings.Count + " 栋";
            FloorCount.Text = scopes.Count(item => item.FloorId != null) + " 层";
        }

        private void RefreshTree(object selection)
        {
            Structure.Items.Clear();
            TreeViewItem chosen = null;
            foreach (var group in _workspace.Groups)
            {
                var node = TreeItem(group.Name, group);
                node.IsExpanded = true;
                if (selection == group) chosen = node;
                foreach (var building in _workspace.Buildings.Where(item => item.GroupId == group.Id))
                {
                    var child = TreeItem(building.DisplayName, building);
                    node.Items.Add(child);
                    if (selection == building) chosen = child;
                }
                Structure.Items.Add(node);
            }
            if (chosen == null && Structure.Items.Count > 0) chosen = (TreeViewItem)Structure.Items[0];
            if (chosen == null) RenderStructure(null);
            else chosen.IsSelected = true;
        }

        private static TreeViewItem TreeItem(string caption, object data) =>
            new TreeViewItem { Header = caption, Tag = data, Padding = new Thickness(4, 5, 4, 5) };

        private void Structure_Changed(object sender, RoutedPropertyChangedEventArgs<object> args) =>
            RenderStructure(args.NewValue as TreeViewItem);

        private void RenderStructure(TreeViewItem node)
        {
            StructureFields.Children.Clear();
            StructureTitle.Text = node?.Header as string ?? "项目结构";
            if (node?.Tag is ProjectDrawingGroup group)
            {
                StructureFields.Children.Add(Labeled("子项目名称", EditText(group.Name, value =>
                {
                    group.Name = value;
                    node.Header = StructureTitle.Text = value;
                })));
                StructureFields.Children.Add(ActionButton("＋ 添加楼栋", () => AddBuilding(group)));
                if (!_workspace.Buildings.Any(building => building.GroupId == group.Id))
                    StructureFields.Children.Add(ActionButton("移除空子项目", () =>
                    {
                        _workspace.Groups.Remove(group);
                        SetDirty(true);
                        RefreshTree(null);
                    }));
            }
            else if (node?.Tag is BuildingSubproject building)
                RenderBuilding(building, node);
            else StructureFields.Children.Add(new TextBlock { Text = "先添加子项目，再在其下登记楼栋与楼层。" });
        }

        private void RenderBuilding(BuildingSubproject building, TreeViewItem node)
        {
            var columns = new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            AddColumn(columns, Labeled("栋号", EditText(building.Number, value =>
            {
                building.Number = value;
                node.Header = StructureTitle.Text = building.DisplayName;
            })), 0);
            AddColumn(columns, Labeled("楼栋名称", EditText(building.Name, value =>
            {
                building.Name = value;
                node.Header = StructureTitle.Text = building.DisplayName;
            })), 1);
            StructureFields.Children.Add(columns);
            var parent = new ComboBox
            {
                ItemsSource = _workspace.Groups, DisplayMemberPath = "Name", SelectedValuePath = "Id", SelectedValue = building.GroupId
            };
            parent.SelectionChanged += (sender, args) =>
            {
                if (!(parent.SelectedValue is string groupId) || groupId == building.GroupId) return;
                building.GroupId = groupId;
                SetDirty(true);
                Dispatcher.BeginInvoke(new Action(() => RefreshTree(building)));
            };
            StructureFields.Children.Add(Labeled("所属子项目", parent));
            var model = _models?.FirstOrDefault(item => item.Id == building.ModelId);
            var modelRow = new DockPanel();
            var change = ActionButton("选择模型…", () => SelectModel(building, node));
            DockPanel.SetDock(change, Dock.Right);
            modelRow.Children.Add(change);
            modelRow.Children.Add(new TextBox { Text = model?.Name ?? (building.ModelId == null ? "未绑定" : "原绑定模型不可用"), IsReadOnly = true });
            StructureFields.Children.Add(Labeled("正式模型", modelRow));
            StructureFields.Children.Add(new TextBlock
            {
                Text = building.ModelId == null ? "登记楼层名称" : "模型楼层、结构标高与层高（m）",
                Margin = new Thickness(0, 3, 0, 9), FontWeight = FontWeights.SemiBold
            });
            if (building.ModelId == null) RenderManualFloors(building, node);
            else
            {
                var grid = new DataGrid { IsReadOnly = true, MaxHeight = 400 };
                foreach (var column in new[] { "Name", "Elevation", "Height" })
                    grid.Columns.Add(new DataGridTextColumn
                    {
                        Header = column == "Name" ? "楼层" : column == "Elevation" ? "结构标高" : "层高",
                        Binding = new System.Windows.Data.Binding(column), Width = new DataGridLength(1, DataGridLengthUnitType.Star)
                    });
                grid.ItemsSource = LoadFloors(building).Select(floor => new
                { floor.Name, Elevation = (floor.Elevation / 1000d).ToString("0.000"), Height = (floor.Height / 1000d).ToString("0.000") }).ToList();
                StructureFields.Children.Add(grid);
            }
        }

        private void RenderManualFloors(BuildingSubproject building, TreeViewItem node)
        {
            foreach (var floor in building.DrawingFloors ?? new List<ProjectDrawingFloor>())
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var remove = ActionButton("移除", () => { building.DrawingFloors.Remove(floor); SetDirty(true); RenderStructure(node); });
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(EditText(floor.Name, value => floor.Name = value));
                StructureFields.Children.Add(row);
            }
            StructureFields.Children.Add(ActionButton("＋ 添加楼层", () =>
            {
                var name = AskName("添加楼层", "楼层名称");
                if (name == null) return;
                if (building.DrawingFloors == null) building.DrawingFloors = new List<ProjectDrawingFloor>();
                building.DrawingFloors.Add(new ProjectDrawingFloor { Name = name });
                SetDirty(true);
                RenderStructure(node);
            }));
        }

        private TextBox EditText(string value, Action<string> apply)
        {
            var input = new TextBox { Text = value ?? "" };
            input.TextChanged += (s, e) => { apply(input.Text); SetDirty(true); };
            return input;
        }

        private void AddGroup_Click(object sender, RoutedEventArgs args)
        {
            var name = AskName("新建子项目", "子项目名称");
            if (name == null) return;
            var group = new ProjectDrawingGroup { Name = name };
            _workspace.Groups.Add(group);
            SetDirty(true);
            RefreshTree(group);
        }

        private void AddBuilding(ProjectDrawingGroup group)
        {
            var number = AskName("添加楼栋", "栋号");
            if (number == null) return;
            var building = new BuildingSubproject { Name = number, Number = number, GroupId = group.Id };
            _workspace.Buildings.Add(building);
            SetDirty(true);
            RefreshTree(building);
        }

        private void SelectModel(BuildingSubproject building, TreeViewItem node)
        {
            try
            {
                _models = BuildingModelCatalog.List(_folder);
                var choices = new List<BuildingModelCatalogEntry> { new BuildingModelCatalogEntry { Id = "", Name = "未绑定" } };
                choices.AddRange(_models.Where(model => model.Available &&
                    !_workspace.Buildings.Any(other => other != building && other.ModelId == model.Id)));
                if (building.ModelId != null && !choices.Any(item => item.Id == building.ModelId))
                    choices.Add(new BuildingModelCatalogEntry { Id = building.ModelId, Name = "原绑定模型不可用" });
                var list = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Name", SelectedValuePath = "Id", SelectedValue = building.ModelId ?? "" };
                if (!EditDialog("选择正式模型", Labeled("本项目模型", list), "确认绑定", () => list.SelectedValue is string, "请选择模型。")) return;
                var modelId = list.SelectedValue as string;
                building.ModelId = modelId.Length == 0 ? null : modelId;
                _storeys.Clear();
                RenderStructure(node);
                SetDirty(true);
            }
            catch (Exception error) { Status.Text = error.Message; }
        }
    }
}
