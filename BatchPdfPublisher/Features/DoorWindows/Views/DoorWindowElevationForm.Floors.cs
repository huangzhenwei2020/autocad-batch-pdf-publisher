using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Autodesk.AutoCAD.DatabaseServices;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using static BatchPdfPublisher.Views.DoorWindowWpfUi;
using TextAlignment = System.Windows.TextAlignment;
using Visibility = System.Windows.Visibility;

namespace BatchPdfPublisher.Views
{
    internal sealed partial class DoorWindowElevationForm
    {
        private readonly List<DataGridColumn> _matrixColumns = new List<DataGridColumn>();
        private DataGridColumn[] _baseColumns;
        private Button _summaryMode, _floorMode, _floorSourcesButton;
        private bool _showDetails;
        private readonly Popup _floorPopup = new Popup { StaysOpen = false, Placement = PlacementMode.Bottom };

        private void WireFloorPopup()
        {
            _floorPopup.Closed += (sender, args) =>
            {
                if (_floorPopup.PlacementTarget is Button header && _matrixColumns.Any(column => column.Header == header))
                    header.ClearValue(Control.BackgroundProperty);
            };
        }

        private static bool SameFloor(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

        private void RefreshFloorView()
        {
            _floorPopup.IsOpen = false;
            _summaryMode.Background = DoorWindowDivisionCanvas.Brush(_showFloorStatistics ? "#182937" : "#0D84D1");
            _floorMode.Background = DoorWindowDivisionCanvas.Brush(_showFloorStatistics ? "#0D84D1" : "#182937");
            AutomationProperties.SetHelpText(_summaryMode, !_showFloorStatistics ? "当前统计方式" : "显示门窗合计数量");
            AutomationProperties.SetHelpText(_floorMode, _showFloorStatistics ? "当前统计方式" : "显示每个楼层来源的数量");
            _floorSourcesButton.Content = _floorSources.Count == 0 ? "楼层来源" : $"楼层来源 · {_floorSources.Count}";
            var matrix = _showFloorStatistics && _floorSources.Count > 0;
            _baseColumns[3].Header = matrix ? "合计" : "数量";
            for (var index = 4; index < _baseColumns.Length; index++)
                _baseColumns[index].Visibility = _showDetails || (!matrix && index < 7) ? Visibility.Visible : Visibility.Collapsed;
            foreach (var column in _matrixColumns) _grid.Columns.Remove(column);
            _matrixColumns.Clear();
            if (!matrix) return;

            for (var index = 0; index < _floorSources.Count; index++)
            {
                var floor = _floorSources[index];
                Button header = null;
                header = Button(floor.FloorName, () => ShowFloorEditor(header, floor));
                header.Margin = new Thickness(0);
                header.Padding = new Thickness(6, 3, 6, 3);
                header.MinHeight = 44;
                header.HorizontalAlignment = HorizontalAlignment.Stretch;
                var label = Text(floor.FloorName + "  ▾", 13);
                label.TextAlignment = TextAlignment.Center;
                label.TextWrapping = TextWrapping.NoWrap;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                var hint = Text(floor.FloorCount + " 层 · " + ShortSource(floor), 11, true);
                hint.TextAlignment = TextAlignment.Center;
                header.Content = new StackPanel { Children = { label, hint } };
                AutomationProperties.SetName(header, "编辑楼层来源 " + floor.FloorName);
                header.ToolTip = $"{floor.FloorName} · {floor.FloorCount} 层 · {floor.SourceLabel}";
                var path = "FloorQuantities[" + index + "]";
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
                style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
                style.Setters.Add(new Setter(ToolTipProperty, new Binding(path + ".DisplayText")));
                var column = new DataGridTextColumn
                {
                    Header = header, Binding = new Binding(path + (floor.FloorCount > 1 ? ".DisplayText" : ".TotalQuantity"))
                        { Mode = BindingMode.OneWay, FallbackValue = 0 },
                    IsReadOnly = true, CanUserSort = false, MinWidth = 99, Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                    ElementStyle = style
                };
                _grid.Columns.Insert(index + 3, column);
                column.DisplayIndex = index + 3;
                _matrixColumns.Add(column);
            }
        }

        private static string ShortSource(FloorScheduleSource floor) => floor.SourceLabel == "楼层登记" ? "登记" : "CAD";

        private void OpenFloorSources()
        {
            var body = new StackPanel { Margin = new Thickness(12) };
            var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 7) };
            actions.Children.Add(Button("拾取楼层表", () => PickFloorSource(), "Plus"));
            actions.Children.Add(Button("加载楼层登记", () =>
            {
                _floorPopup.IsOpen = false;
                if (!LoadRegisteredFloors()) _status.Text = "当前项目没有可用的楼层登记。";
            }, "List"));
            body.Children.Add(actions);
            if (_floorSources.Count == 0)
            {
                body.Children.Add(Text("尚未添加楼层来源。可在 CAD 中拾取楼层门窗表，或加载项目楼层登记。", 13, true));
            }
            else
            {
                body.Children.Add(Text($"{_floorSources.Count} 个来源 · 共 {_floorSources.Sum(floor => (long)floor.FloorCount)} 层", 12, true));
                var input = new TextBox { Margin = new Thickness(0, 6, 0, 4), ToolTip = "按楼层名称筛选" };
                AutomationProperties.SetName(input, "搜索楼层来源");
                var list = new StackPanel();
                void UpdateList()
                {
                    list.Children.Clear();
                    foreach (var floor in _floorSources.Where(item => item.FloorName.IndexOf(input.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0))
                        list.Children.Add(Button($"{floor.FloorName}    {floor.FloorCount} 层    {floor.SourceLabel}",
                            () => ShowFloorEditor(_floorSourcesButton, floor), "Gear"));
                }
                input.TextChanged += (s, e) => UpdateList();
                body.Children.Add(input);
                var scroll = Scroll(list); scroll.MaxHeight = 280; body.Children.Add(scroll);
                UpdateList();
            }
            ShowFloorPopup(_floorSourcesButton, "楼层来源", body, 354);
        }

        private void ShowFloorEditor(FrameworkElement target, FloorScheduleSource floor, bool add = false, FloorScheduleSource replacing = null)
        {
            var body = new StackPanel { Margin = new Thickness(12) };
            var name = new TextBox { Text = floor.FloorName, MaxLength = 80 };
            var count = new TextBox { Text = floor.FloorCount.ToString(CultureInfo.CurrentCulture) };
            Field(body, "楼层名称", name);
            Field(body, "代表层数", count);
            body.Children.Add(Text(floor.CadRegistrationStoreyId == null ? "来源  " + floor.SourceLabel
                : $"登记楼层  {floor.SourceColumnName}（{floor.CadRegistrationFloorCount} 层）", 12, true));
            name.TextChanged += (s, e) =>
            {
                if (FloorStatisticsRules.TryParseFloorCount(name.Text, out var inferred)) count.Text = inferred.ToString(CultureInfo.CurrentCulture);
            };
            var error = Text("", 12);
            error.Foreground = DoorWindowDivisionCanvas.Brush("#FFCF84");
            body.Children.Add(error);
            var actions = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
            if (!add)
            {
                actions.Children.Add(Button("移除来源", () => ApplyFloorChange(() => _floorSources.Remove(floor)), "Trash"));
                actions.Children.Add(Button("重新拾取", () => PickFloorSource(floor), "Select"));
            }
            var apply = Button("应用", () =>
            {
                var label = name.Text.Trim();
                if (label.Length == 0 || !int.TryParse(count.Text, out var layers) || layers < 1 || layers > 999)
                { error.Text = "请填写楼层名称和 1～999 的层数。"; return; }
                var original = replacing ?? floor;
                if (_floorSources.Any(item => item != original && SameFloor(item.FloorName, label)))
                { error.Text = "已有同名楼层来源，请使用不同的楼层名称。"; return; }
                ApplyFloorChange(() =>
                {
                    floor.FloorName = label;
                    floor.FloorCount = layers;
                    if (replacing != null) _floorSources[_floorSources.IndexOf(replacing)] = floor;
                    else if (add) _floorSources.Add(floor);
                });
            }, primary: true);
            actions.Children.Add(apply);
            body.Children.Add(actions);
            body.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter || !(e.OriginalSource is TextBox)) return;
                apply.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); e.Handled = true;
            };
            ShowFloorPopup(target, add ? "添加楼层来源" : "编辑楼层来源", body, 311);
            name.Focus(); name.SelectAll();
        }

        private void ShowFloorPopup(FrameworkElement target, string title, UIElement body, double width)
        {
            _floorPopup.IsOpen = false;
            _floorPopup.PlacementTarget = target;
            var panel = Card(Panel(title, body));
            panel.Width = width;
            panel.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                _floorPopup.IsOpen = false; target.Focus(); e.Handled = true;
            };
            _floorPopup.Child = panel;
            if (target is Button header && _matrixColumns.Any(column => column.Header == header))
                header.Background = DoorWindowDivisionCanvas.Brush("#185786");
            _floorPopup.IsOpen = true;
        }

        private void ApplyFloorChange(Action change)
        {
            CommitGridEdits();
            change();
            _showFloorStatistics = true;
            if (_floorSources.Count > 0)
            {
                _floorSourcesCleared = false;
                RebuildFloorStatistics(preserveRows: true);
            }
            else
            {
                if (_baseSourceWasLayered)
                {
                    _floorSourcesCleared = true;
                    _baseSourceWasLayered = false;
                    _baseSource = new DoorWindowScheduleReadResult { SourceDxfName = "门窗表", Adapter = "未添加楼层来源" };
                }
                LoadSource(_baseSource);
                _status.Text = "暂无楼层来源，可拾取楼层表或加载楼层登记。";
            }
            SaveSession();
        }

#if ACAD_R19
        private void PickFloorSource(FloorScheduleSource replacing = null)
#else
        private async void PickFloorSource(FloorScheduleSource replacing = null)
#endif
        {
            _floorPopup.IsOpen = false;
            Hide();
            DoorWindowScheduleReadResult result = null;
            try
            {
                _document.Window.Focus();
                var id = ObjectId.Null;
#if ACAD_R19
                id = PromptForTable();
#else
                await CadCommandContext.ExecuteAsync(() => id = PromptForTable());
#endif
                if (id.IsNull || _closed) return;
                using (_document.LockDocument()) using (var read = _document.Database.TransactionManager.StartOpenCloseTransaction())
                    result = TianzhengDoorWindowService.Read(read.GetObject(id, OpenMode.ForRead));
            }
            catch (Exception error) { _status.Text = "拾取楼层表失败：" + error.Message; }
            finally { Resume(); }
            if (result == null || _closed) return;
            if (result.HasFloorStatistics)
            {
                if (replacing != null) { _status.Text = "此表含多个楼层，请用「拾取楼层表」添加。"; return; }
                var floors = result.FloorColumns.Select(column => ReadFloorSource(result, column)).ToList();
                if (floors.Any(floor => _floorSources.Any(item => SameFloor(item.FloorName, floor.FloorName))))
                { _status.Text = "拾取的表包含同名楼层。请先在楼层来源中处理重名项。"; return; }
                ApplyFloorChange(() => _floorSources.AddRange(floors));
                return;
            }
            var added = ReadFloorSource(result);
            added.FloorName = replacing?.FloorName ?? Enumerable.Range(1, _floorSources.Count + 1).Select(index => index + "层")
                .First(label => !_floorSources.Any(floor => SameFloor(floor.FloorName, label)));
            added.FloorCount = replacing?.FloorCount ?? 1;
            ShowFloorEditor(_floorSourcesButton, added, add: true, replacing: replacing);
        }
    }
}
