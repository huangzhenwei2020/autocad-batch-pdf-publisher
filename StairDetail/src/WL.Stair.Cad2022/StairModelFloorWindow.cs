using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WL.Stair.Core.Domain;

namespace WL.Stair.Cad2022
{
    internal sealed class StairModelFloorWindow : Window
    {
        private readonly StairProjectDefinition _draft;
        private readonly StairProjectStorage _storage;
        private readonly List<StairFloorDefinition> _slabs;
        private readonly List<ComboBox> _floors = new List<ComboBox>();
        private readonly ComboBox _building = new ComboBox { DisplayMemberPath = nameof(StairBuildingFloorSource.DisplayName) };
        private readonly ComboBox _saved = new ComboBox { MinWidth = 132 };
        private readonly TextBox _number = new TextBox { MinWidth = 100 };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        internal StairModelFloorBinding Binding { get; private set; }
        internal StairProjectDefinition Opened { get; private set; }
        internal string StairNumber => _number.Text.Trim();
        internal HashSet<string> UnmatchedPlanFloorIds { get; private set; }

        internal StairModelFloorWindow(StairProjectDefinition draft, StairProjectStorage storage,
            List<StairBuildingFloorSource> buildings)
        {
            _draft = draft;
            _storage = storage;
            _slabs = StairModelFloorBinding.ConnectedFloors(draft);
            Title = "楼梯大样 · 模型楼层";
            Width = 660;
            Height = 560;
            MinWidth = 480;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI");

            var root = new DockPanel { Margin = new Thickness(18) };
            var fields = new StackPanel();
            DockPanel.SetDock(fields, Dock.Top);
            root.Children.Add(fields);
            AddField(fields, "子项目 · 正式模型", _building);
            var numberRow = new WrapPanel { Margin = new Thickness(0, 9, 0, 8) };
            numberRow.Children.Add(new TextBlock { Text = "楼梯编号", Margin = new Thickness(0, 5, 10, 0) });
            numberRow.Children.Add(_number);
            _number.Text = draft.StairNumber;
            numberRow.Children.Add(new TextBlock { Text = "已保存楼梯", Margin = new Thickness(16, 5, 10, 0) });
            numberRow.Children.Add(_saved);
            numberRow.Children.Add(Button("打开", Open));
            fields.Children.Add(numberRow);
            fields.Children.Add(new TextBlock { Text = "按楼梯的下端到上端选择实际连通的模型楼层。", Margin = new Thickness(0, 0, 0, 9) });

            var footer = new StackPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            if (draft.ModelBinding != null)
                actions.Children.Add(Button("解除关联", () => DialogResult = true));
            var cancel = Button("取消", () => DialogResult = false);
            cancel.IsCancel = true;
            actions.Children.Add(cancel);
            var accept = Button("应用到楼梯草稿", Apply);
            accept.IsDefault = true;
            actions.Children.Add(accept);
            footer.Children.Add(_status);
            footer.Children.Add(actions);
            root.Children.Add(footer);

            var mappings = new StackPanel();
            foreach (var slab in _slabs)
            {
                var choice = new ComboBox { DisplayMemberPath = nameof(StairModelFloor.DisplayName) };
                _floors.Add(choice);
                AddField(mappings, slab.Id + "  " + slab.Name, choice);
            }
            root.Children.Add(new ScrollViewer { Content = mappings, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;
            _building.ItemsSource = buildings;
            _building.SelectionChanged += (sender, args) => RefreshChoices();
            _building.SelectedItem = buildings.SingleOrDefault(building => building.SubprojectId == draft.ModelBinding?.SubprojectId)
                ?? (buildings.Count == 1 ? buildings[0] : null);
            if (_building.SelectedItem == null)
                _status.Text = buildings.Count == 0 ? "请先在项目管理中为子项目绑定正式模型。" : "请选择子项目。";
        }

        private static void AddField(Panel parent, string label, Control control)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(185) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(control, 1);
            row.Children.Add(control);
            parent.Children.Add(row);
        }

        private static Button Button(string caption, Action click)
        {
            var button = new Button { Content = caption, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0) };
            button.Click += (sender, args) => click();
            return button;
        }

        private void RefreshChoices()
        {
            var building = _building.SelectedItem as StairBuildingFloorSource;
            var available = building?.Floors ?? new List<StairModelFloor>();
            var previous = _draft.ModelBinding;
            bool sameModel = building != null && previous != null && previous.SubprojectId == building.SubprojectId &&
                previous.ModelId == building.ModelId;
            for (var index = 0; index < _floors.Count; index++)
            {
                var saved = sameModel ? previous.Floors?.FirstOrDefault(link => link.StairFloorId == _slabs[index].Id) : null;
                _floors[index].ItemsSource = available;
                _floors[index].SelectedItem = saved == null ? null : available.FirstOrDefault(floor => floor.Id == saved.ModelFloorId);
            }
            _status.Text = building == null ? "请选择子项目。"
                : available.Count == 0 ? "正式模型的楼层不可用。 " + building.Error
                : sameModel ? "已读取正式模型的当前标高。请核对各楼板对应后应用。" : "请选择各楼板对应的模型楼层。";
            try
            {
                _saved.ItemsSource = building == null ? null : _storage.BoundStairNumbers(building.SubprojectId);
            }
            catch (Exception error) { _status.Text = "保存的楼梯列表读取失败。" + error.Message; }
        }

        private void Open()
        {
            if (!(_building.SelectedItem is StairBuildingFloorSource building) || !(_saved.SelectedItem is string number))
            {
                _status.Text = "请选择该楼栋中已保存的楼梯。";
                return;
            }
            try
            {
                var project = _storage.LoadBoundStair(building.SubprojectId, number);
                if (project == null) throw new InvalidOperationException("找不到已保存的楼梯。");
                if (MessageBox.Show(this, "打开「" + number + "」会替换当前编辑器里的楼梯草稿。继续吗？",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                Opened = project;
                DialogResult = true;
            }
            catch (Exception error) { _status.Text = error.Message; }
        }

        private void Apply()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(StairNumber)) throw new InvalidOperationException("请填写楼梯编号。");
                if (!(_building.SelectedItem is StairBuildingFloorSource building))
                    throw new InvalidOperationException("请选择子项目和正式模型。");
                if ((_draft.ModelBinding?.SubprojectId != building.SubprojectId ||
                    !string.Equals(_draft.StairNumber, StairNumber, StringComparison.OrdinalIgnoreCase)) &&
                    _storage.LoadBoundStair(building.SubprojectId, StairNumber) != null)
                    throw new InvalidOperationException("该楼栋已有同编号的楼梯，请从「已保存楼梯」打开，或使用新编号。");
                var next = StairModelFloorBinding.Create(_draft, building, _floors.Select(choice => choice.SelectedItem as StairModelFloor).ToList());
                var previous = _draft.ModelBinding;
                if (previous != null)
                {
                    var unmapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var source in (_draft.PlanSources ?? new List<StairPlanSourceDefinition>()).Where(plan => plan != null))
                    {
                        var before = previous.Floors.FirstOrDefault(floor => floor.StairFloorId == source.FloorId);
                        var after = next.Floors.FirstOrDefault(floor => floor.StairFloorId == source.FloorId);
                        if (previous.SubprojectId != next.SubprojectId || previous.ModelId != next.ModelId ||
                            before?.ModelFloorId != after?.ModelFloorId)
                            unmapped.Add(source.FloorId);
                    }
                    if (unmapped.Count > 0 && MessageBox.Show(this,
                        "部分已拾取平面与新选的模型楼层不同。应用后，这些平面需要在本楼梯草稿中重新拾取。继续吗？",
                        Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return;
                    UnmatchedPlanFloorIds = unmapped;
                }
                Binding = next;
                DialogResult = true;
            }
            catch (Exception error) { _status.Text = error.Message; }
        }
    }
}
