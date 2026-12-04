using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Autodesk.AutoCAD.DatabaseServices;
using BatchPdfPublisher.Features.BuildingModel.Services;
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
        private static bool IsRegisteredSource(FloorScheduleSource floor) =>
            floor.CadRegistrationStoreyId != null || floor.SourceLabel == "楼层登记";

        private static IEnumerable<string> FloorKeys(string name)
        {
            var cleaned = Regex.Replace((name ?? "").Normalize(System.Text.NormalizationForm.FormKC), @"\s+", "").ToUpperInvariant();
            foreach (var label in cleaned.Split(new[] { '、', ',', '，' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var range = Regex.Match(label, @"^(\d+)(?:层)?[~～至\-—](\d+)层$");
                if (range.Success && int.TryParse(range.Groups[1].Value, out var first) && int.TryParse(range.Groups[2].Value, out var last)
                    && Math.Abs((long)last - first) < 999)
                {
                    foreach (var level in Enumerable.Range(Math.Min(first, last), Math.Abs(last - first) + 1))
                        yield return level.ToString(CultureInfo.InvariantCulture) + "层";
                    continue;
                }
                if (label == "首层" || label == "底层") { yield return "1层"; continue; }
                if (label == "屋顶层" || label == "屋面层" || label == "顶层") { yield return "屋顶层"; continue; }
                var single = Regex.Match(label, @"^(\d+|[一二三四五六七八九十]{1,3})层$");
                if (single.Success && TryFloorNumber(single.Groups[1].Value, out var number))
                    yield return number.ToString(CultureInfo.InvariantCulture) + "层";
                else yield return label;
            }
        }

        private static bool TryFloorNumber(string value, out int number)
        {
            if (int.TryParse(value, out number)) return true;
            const string digits = "〇一二三四五六七八九";
            var parts = value.Split('十');
            if (parts.Length == 1)
            {
                number = value.Length == 1 ? digits.IndexOf(value[0]) : -1;
                return number > 0;
            }
            if (parts.Length != 2 || parts.Any(part => part.Length > 1)) return false;
            var tens = parts[0].Length == 0 ? 1 : digits.IndexOf(parts[0][0]);
            var units = parts[1].Length == 0 ? 0 : digits.IndexOf(parts[1][0]);
            number = tens * 10 + units;
            return tens > 0 && units >= 0;
        }

        private static IEnumerable<string> CoveredFloors(FloorScheduleSource floor) =>
            FloorKeys(floor.FloorName).Concat(FloorKeys(floor.SourceColumnName))
                .Concat((floor.CadRegistrationFloorNames ?? Array.Empty<string>()).SelectMany(FloorKeys));

        private static bool FloorsOverlap(FloorScheduleSource first, FloorScheduleSource second) =>
            CoveredFloors(first).Intersect(CoveredFloors(second), StringComparer.OrdinalIgnoreCase).Any();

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
            _baseColumns[3].Width = matrix ? new DataGridLength(66) : new DataGridLength(.65, DataGridLengthUnitType.Star);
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
                    IsReadOnly = true, CanUserSort = false, MinWidth = 99, Width = new DataGridLength(99),
                    ElementStyle = style
                };
                _grid.Columns.Insert(index + 3, column);
                column.DisplayIndex = index + 3;
                _matrixColumns.Add(column);
            }
        }

        private static string ShortSource(FloorScheduleSource floor) => IsRegisteredSource(floor) ? "登记" : "门窗表";

        private void OpenFloorSources()
        {
            var body = new StackPanel { Margin = new Thickness(12) };
            var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 7) };
            actions.Children.Add(Button("手动建立楼层", CreateManualFloor, "Plus", true));
            actions.Children.Add(Button("楼层登记管理…", OpenRegistrationWorkspace, "Gear"));
            actions.Children.Add(Button("拾取楼层表", () => PickFloorSource(), "Select"));
            actions.Children.Add(Button("加载楼层登记", () =>
            {
                _floorPopup.IsOpen = false;
                if (!LoadRegisteredFloors()) _status.Text = "当前项目没有可用的楼层登记。";
            }, "List"));
            body.Children.Add(actions);
            if (_floorSources.Count == 0)
            {
                body.Children.Add(Text("手动建立楼层后拾取对应的门窗表。也可在楼层登记管理中建立模型楼层并登记 CAD 平面。", 13, true));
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
            ShowFloorPopup(_floorSourcesButton, "楼层来源", body, 420);
        }

        private string NextManualFloorName() => Enumerable.Range(1, 999)
            .Select(index => index + "层")
            .FirstOrDefault(name => !_floorSources.Any(floor => CoveredFloors(floor).Contains(name))) ?? "";

        private void CreateManualFloor()
        {
            ShowFloorEditor(_floorSourcesButton, new FloorScheduleSource
                { FloorName = NextManualFloorName(), FloorCount = 1, SourceLabel = "CAD 门窗表" }, add: true, pickAfterNaming: true);
        }

        private void OpenRegistrationWorkspace()
        {
            _floorPopup.IsOpen = false;
            if (_closed || !ReferenceEquals(Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument, _document))
            { _status.Text = "请切回打开门窗立面的图纸后再登记楼层。"; return; }
            TianzhengBuildingProbeService.Execute(_document, registration: true);
            var workspace = CadModelWorkspaceService.FindWindow(_document);
            if (workspace == null) return;
            workspace.FocusRegistrationPage();
            workspace.Closed += (sender, args) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                Resume();
                if (!ReferenceEquals(Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument, _document)) return;
                if (!LoadRegisteredFloors(returningFromWorkspace: true))
                    _status.Text = "暂无可用楼层登记。可先在登记管理中保存楼层和 CAD 平面。";
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
            Hide();
            workspace.Activate();
        }

        private void MergeRegisteredSources(DoorWindowScheduleReadResult source, bool returningFromWorkspace)
        {
            var sameModel = _registeredSource != null
                && string.Equals(_registeredSource.Diagnostic, source.Diagnostic, StringComparison.OrdinalIgnoreCase);
            if (returningFromWorkspace && sameModel && _registeredSource.CadRegistrationVersion == source.CadRegistrationVersion
                && _registeredSource.FloorColumns.Select(ColumnIdentity).SequenceEqual(source.FloorColumns.Select(ColumnIdentity))) return;

            var preferences = _store.LoadForActiveProject();
            var oldRegistered = _floorSources.Where(IsRegisteredSource).ToList();
            var incoming = source.FloorColumns.Select(column => ReadFloorSource(source, column, preferences)).ToList();
            if (sameModel)
            {
                foreach (var floor in incoming)
                {
                    var old = oldRegistered.FirstOrDefault(item => SameFloor(item.CadRegistrationStoreyId, floor.CadRegistrationStoreyId));
                    if (old == null) continue;
                    if (!SameFloor(old.FloorName, old.SourceColumnName)) floor.FloorName = old.FloorName;
                    if (old.FloorCount != old.CadRegistrationFloorCount) floor.FloorCount = old.FloorCount;
                }
            }

            var manual = _floorSources.Where(floor => !IsRegisteredSource(floor)).ToList();
            var skipped = incoming.Where(floor => manual.Any(other => FloorsOverlap(other, floor))).ToList();
            var available = incoming.Except(skipped).ToList();
            var combined = new List<FloorScheduleSource>();
            foreach (var old in _floorSources)
            {
                if (!IsRegisteredSource(old)) { combined.Add(old); continue; }
                if (!sameModel) continue;
                var latest = available.FirstOrDefault(floor => SameFloor(old.CadRegistrationStoreyId, floor.CadRegistrationStoreyId));
                if (latest == null) continue;
                combined.Add(latest);
                available.Remove(latest);
            }
            combined.AddRange(available);
            _registeredSource = source;
            ApplyFloorChange(() =>
            {
                _floorSources.Clear();
                _floorSources.AddRange(combined);
            });
            if (skipped.Count > 0)
                _status.Text = "保留现有门窗表来源，已跳过楼层重叠的登记组 " + string.Join("、", skipped.Select(floor => floor.FloorName)) + "。";
            else if (!source.UsedCadRegistrationReference)
                _status.Text = "已加载 " + _floorSources.Count(IsRegisteredSource) + " 个楼层登记来源，标准层按共用登记合并。";

            string ColumnIdentity(DoorWindowFloorColumn column) =>
                column.CadRegistrationStoreyId + "|" + column.FloorName + "|" + column.FloorCount;
        }

        private void ShowFloorEditor(FrameworkElement target, FloorScheduleSource floor, bool add = false,
            FloorScheduleSource replacing = null, bool pickAfterNaming = false)
        {
            var body = new StackPanel { Margin = new Thickness(12) };
            var name = new TextBox { Text = floor.FloorName, MaxLength = 80 };
            var count = new TextBox { Text = floor.FloorCount.ToString(CultureInfo.CurrentCulture) };
            Field(body, "楼层名称", name);
            Field(body, "代表层数", count);
            body.Children.Add(Text(pickAfterNaming ? "先填写楼层名称和代表层数，再到 CAD 拾取这一层的门窗表。"
                : floor.CadRegistrationStoreyId == null ? "来源  " + floor.SourceLabel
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
            var apply = Button(pickAfterNaming ? "建立并拾取门窗表" : "应用", () =>
            {
                var label = name.Text.Trim();
                if (label.Length == 0 || !int.TryParse(count.Text, out var layers) || layers < 1 || layers > 999)
                { error.Text = "请填写楼层名称和 1～999 的层数。"; return; }
                var original = replacing ?? floor;
                var edited = new FloorScheduleSource { FloorName = label, SourceColumnName = floor.SourceColumnName,
                    CadRegistrationFloorNames = floor.CadRegistrationFloorNames };
                if (_floorSources.Any(item => item != original && FloorsOverlap(item, edited)))
                { error.Text = "已有同层或范围重叠的来源，请先修改或替换原来源。"; return; }
                if (pickAfterNaming)
                {
                    floor.FloorName = label;
                    floor.FloorCount = layers;
                    PickFloorSource(manual: floor);
                    return;
                }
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
            ShowFloorPopup(target, pickAfterNaming ? "手动建立楼层" : add ? "添加楼层来源" : "编辑楼层来源", body, 330);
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
                _floorSourcesCleared = true;
                if (_baseSourceWasLayered)
                {
                    _baseSourceWasLayered = false;
                    _baseSource = new DoorWindowScheduleReadResult { SourceDxfName = "门窗表", Adapter = "未添加楼层来源" };
                }
                LoadSource(_baseSource);
                _status.Text = "暂无楼层来源，可拾取楼层表或加载楼层登记。";
            }
            SaveSession();
        }

#if ACAD_R19
        private void PickFloorSource(FloorScheduleSource replacing = null, FloorScheduleSource manual = null)
#else
        private async void PickFloorSource(FloorScheduleSource replacing = null, FloorScheduleSource manual = null)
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
            if (_closed) return;
            if (result == null)
            {
                if (manual != null) ShowFloorEditor(_floorSourcesButton, manual, add: true, pickAfterNaming: true);
                return;
            }
            if (manual != null)
            {
                var selectedFloors = new HashSet<string>(FloorKeys(manual.FloorName), StringComparer.OrdinalIgnoreCase);
                var column = result.FloorColumns.FirstOrDefault(item => selectedFloors.SetEquals(FloorKeys(item.FloorName)));
                if (result.HasFloorStatistics && column == null)
                {
                    _status.Text = "这张表未找到对应楼层。可核对名称，或用「拾取楼层表」导入整张分层表。";
                    ShowFloorEditor(_floorSourcesButton, manual, add: true, pickAfterNaming: true);
                    return;
                }
                var floor = ReadFloorSource(result, column);
                floor.FloorName = manual.FloorName;
                floor.FloorCount = manual.FloorCount;
                ApplyFloorChange(() => _floorSources.Add(floor));
                return;
            }
            if (result.HasFloorStatistics)
            {
                if (replacing != null) { _status.Text = "此表含多个楼层，请用「拾取楼层表」添加。"; return; }
                var floors = result.FloorColumns.Select(column => ReadFloorSource(result, column)).ToList();
                if (floors.Any(floor => _floorSources.Any(item => FloorsOverlap(item, floor))) ||
                    floors.Where((floor, index) => floors.Take(index).Any(other => FloorsOverlap(floor, other))).Any())
                { _status.Text = "拾取的表包含同名楼层。请先在楼层来源中处理重名项。"; return; }
                ApplyFloorChange(() => _floorSources.AddRange(floors));
                return;
            }
            var added = ReadFloorSource(result);
            added.FloorName = replacing?.FloorName ?? NextManualFloorName();
            added.FloorCount = replacing?.FloorCount ?? 1;
            ShowFloorEditor(_floorSourcesButton, added, add: true, replacing: replacing);
        }
    }
}
