using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using static BatchPdfPublisher.Views.DoorWindowWpfUi;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowDivisionWindow
    {
        private static readonly string[] OpeningModes = { "固定", "左平开", "右平开", "左推拉", "右推拉", "双向推拉", "上悬", "下悬", "百叶", "无" };
        private static readonly string[] Faces = { "主面", "左转折面", "右转折面" };
        private readonly DoorWindowScheduleItem _source;
        private DoorWindowScheduleItem _draft;
        private readonly Window _window;
        private readonly DoorWindowDivisionCanvas _canvas = new DoorWindowDivisionCanvas();
        private readonly DoorWindowSolidPreview _solid = new DoorWindowSolidPreview();
        private readonly OpeningLayoutEditing[] _states = new OpeningLayoutEditing[3];
        private readonly Stack<Snapshot> _undo = new Stack<Snapshot>(), _redo = new Stack<Snapshot>();
        private readonly Dictionary<Key, Action> _shortcuts = new Dictionary<Key, Action>();
        private readonly List<Action> _refreshFields = new List<Action>();
        private readonly ComboBox _face = Combo(Faces.Take(1));
        private readonly ComboBox _opening = Combo(OpeningModes);
        private readonly ComboBox _material = Combo(new[] { "玻璃", "实板", "百叶", "无" });
        private readonly CheckBox _door = new CheckBox { Content = "此格为门扇" };
        private readonly CheckBox _deleted = new CheckBox { Content = "删除此格" };
        private readonly TextBox _count = new TextBox { Text = "2", Width = 40 };
        private readonly TextBox _snap = new TextBox { MinHeight = 30 };
        private readonly TextBox _width = new TextBox { MinHeight = 30 }, _height = new TextBox { MinHeight = 30 };
        private readonly TextBlock _status = Text("", 12, true), _selection = Text("未选择面板", 14);
        private Snapshot _accepted;
        private int _faceIndex;
        private bool _updating;
        private readonly DispatcherTimer _previewTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(85) };
        private bool IsBay => _draft.ElevationType == "凸窗";
        private OpeningLayoutEditing State => _canvas.State;

        internal static bool Edit(DoorWindowScheduleItem item, Window owner = null)
        {
            var editor = new DoorWindowDivisionWindow(item);
            return BppDialog.Show(editor._window, owner) == true;
        }

        internal DoorWindowDivisionWindow(DoorWindowScheduleItem item)
        {
            _source = item ?? throw new ArgumentNullException(nameof(item));
            _draft = item.CopyDivisionDraft();
            _window = BppDialog.Create("门窗分格 · " + item.Code, 1310, 790);
            _window.MinWidth = Math.Min(875, SystemParameters.WorkArea.Width);
            _window.MinHeight = Math.Min(530, SystemParameters.WorkArea.Height);
            _window.Content = Build();
            _canvas.Geometry = BuildFaceDrawing;
            _canvas.LayoutChanged += Complete;
            _canvas.SelectionChanged += () =>
            {
                UpdateSelection();
                if (_accepted != null && !_canvas.IsDragging) _accepted.Selected = _canvas.Selected.ToArray();
            };
            _canvas.DragPreviewChanged += QueueSolidPreview;
            _canvas.Error += ShowError;
            _canvas.Snap = ReadStep();
            _snap.Text = Number(_canvas.Snap);
            RebuildStates();
            _accepted = Capture();
            Refresh();
            _window.PreviewKeyDown += OnKeyDown;
            _previewTimer.Tick += (s, e) => { _previewTimer.Stop(); ShowSolidPreview(); };
            _window.ContentRendered += (s, e) => { _canvas.Focus(); ShowSolidPreview(); _solid.Fit(); };
            _window.Closed += (s, e) => _previewTimer.Stop();
        }

        private UIElement Build()
        {
            var root = new DockPanel();
            var header = new DockPanel { Margin = new Thickness(14, 9, 14, 9) };
            var previewToggle = new CheckBox { Content = "三维预览", IsChecked = true, Style = CheckStyle, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(previewToggle, Dock.Right);
            header.Children.Add(previewToggle);
            var title = Text("门窗分格", 23);
            title.FontWeight = FontWeights.SemiBold;
            title.Margin = new Thickness(0, 0, 18, 0);
            DockPanel.SetDock(title, Dock.Left);
            header.Children.Add(title);
            header.Children.Add(Text($"{_source.Code ?? "未编号"}  ·  {_source.ElevationType}  ·  洞口 {_source.SizeText} mm", 13, true));
            var headerBand = Band(header);
            DockPanel.SetDock(headerBand, Dock.Top);
            root.Children.Add(headerBand);
            var footer = new DockPanel { Margin = new Thickness(14, 8, 8, 3) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Button("取消", _window.Close));
            actions.Children.Add(Button("应用分格", Apply, "Save", true));
            DockPanel.SetDock(actions, Dock.Right);
            footer.Children.Add(actions);
            _status.Margin = new Thickness(0, 0, 8, 4);
            footer.Children.Add(_status);
            var footerBand = Band(footer, true);
            DockPanel.SetDock(footerBand, Dock.Bottom);
            root.Children.Add(footerBand);

            var work = new Grid { Margin = new Thickness(10, 8, 10, 8) };
            foreach (var column in new[] { new GridLength(154), new GridLength(1, GridUnitType.Star), new GridLength(250) })
                work.ColumnDefinitions.Add(new ColumnDefinition { Width = column });
            var tools = new StackPanel { Margin = new Thickness(8) };
            AddGroup("等分");
            var countRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var steps = new StackPanel();
            foreach (var direction in new[] { 1, -1 })
            {
                var spin = new RepeatButton { Content = direction > 0 ? "▴" : "▾", Width = 20, Height = 16,
                    Padding = new Thickness(0), Focusable = false, ToolTip = direction > 0 ? "增加等分数量" : "减少等分数量" };
                spin.Click += (s, e) => _count.Text = Math.Max(2, Math.Min(20, (int.TryParse(_count.Text, out var current) ? current : 2) + direction)).ToString(CultureInfo.InvariantCulture);
                steps.Children.Add(spin);
            }
            DockPanel.SetDock(steps, Dock.Right); countRow.Children.Add(steps);
            DockPanel.SetDock(_count, Dock.Right); countRow.Children.Add(_count);
            countRow.Children.Add(Text("等分数", 12)); tools.Children.Add(countRow);
            AddTool("竖向等分", Key.X, () => Split(true), "Frame");
            AddTool("横向等分", Key.S, () => Split(false), "Frame");
            AddGroup("整理分格");
            AddTool("合并选中", Key.H, () => Execute((out string error) => State.Merge(_canvas.Selected, out error), clear: true), "Copy");
            AddTool("删除 / 恢复", Key.D, ToggleDeleted, "Remove");
            AddTool("等宽", Key.F, () => Execute((out string error) => State.Equalize(_canvas.Selected, true, out error)), "Switch");
            AddTool("等高", Key.G, () => Execute((out string error) => State.Equalize(_canvas.Selected, false, out error)), "Switch");
            AddTool("居中", Key.Z, () => Execute((out string error) => State.Center(_canvas.Selected, out error)), "Select");
            Field(tools, "移动步长 mm", _snap);
            _snap.ToolTip = "拖动中梃按此毫米步长吸附，0 为自由移动。";
            WireNumber(_snap, 0, 1000, value => { _canvas.Snap = value; SaveStep(value); }, () => _canvas.Snap);
            AddGroup("历史");
            AddButton("撤销", () => History(false), "Up", "Ctrl+Z");
            AddButton("重做", () => History(true), "Down", "Ctrl+Y");
            AddButton("恢复单格", ResetFace, "Refresh");
            work.Children.Add(Card(Panel("分格工具", Scroll(tools))));
            void AddGroup(string label)
            {
                var heading = Text(label, 12, true);
                heading.Margin = new Thickness(2, 6, 0, 4);
                tools.Children.Add(heading);
            }
            void AddTool(string label, Key shortcut, Action action, string icon)
            {
                _shortcuts.Add(shortcut, action);
                AddButton(label, action, icon, shortcut.ToString());
            }
            void AddButton(string label, Action action, string icon, string shortcut = null)
            {
                var button = Button(label, action, icon);
                button.Margin = new Thickness(0, 0, 0, 4);
                button.Padding = new Thickness(6, 4, 6, 4);
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                if (shortcut != null)
                {
                    var content = new DockPanel { Width = 97 };
                    var key = Text(shortcut, 11, true);
                    DockPanel.SetDock(key, Dock.Right);
                    content.Children.Add(key);
                    content.Children.Add(Text(label, 12));
                    button.Content = content;
                    button.ToolTip = label + "（" + shortcut + "）";
                    System.Windows.Automation.AutomationProperties.SetName(button, label);
                }
                tools.Children.Add(button);
            }

            var views = new Grid { Margin = new Thickness(8, 0, 8, 0) };
            views.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.8, GridUnitType.Star), MinWidth = 245 });
            var dividerColumn = new ColumnDefinition { Width = new GridLength(6) };
            var solidColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 };
            views.ColumnDefinitions.Add(dividerColumn);
            views.ColumnDefinitions.Add(solidColumn);
            _face.MinWidth = 88; _face.Margin = new Thickness(0);
            _face.SelectionChanged += (s, e) =>
            {
                if (_updating) return;
                var index = Array.IndexOf(Faces, _face.SelectedItem as string);
                if (index >= 0)
                {
                    SelectFace(index);
                    if (_accepted != null) { _accepted.Face = index; _accepted.Selected = _canvas.Selected.ToArray(); }
                }
            };
            var drawingTools = new StackPanel { Orientation = Orientation.Horizontal };
            drawingTools.Children.Add(_face);
            var fit = Button("适合视图", _canvas.Fit, "Frame");
            fit.Margin = new Thickness(6, 0, 0, 0);
            fit.Padding = new Thickness(6, 4, 6, 4);
            drawingTools.Children.Add(fit);
            var drawing = Card(Panel("二维分格", _canvas, drawingTools));
            drawing.ToolTip = "两点框选 · Shift 加选/减选 · 拖中梃调整 · 滚轮缩放 · 右键平移";
            views.Children.Add(drawing);
            var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent,
                ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
            Grid.SetColumn(splitter, 1); views.Children.Add(splitter);
            var fitSolid = Button(null, _solid.Fit, "Frame");
            fitSolid.Margin = new Thickness(0);
            fitSolid.Padding = new Thickness(7, 4, 2, 4);
            fitSolid.ToolTip = "三维适合视图";
            System.Windows.Automation.AutomationProperties.SetName(fitSolid, "三维适合视图");
            var solid = Card(Panel("三维预览", _solid, fitSolid));
            solid.ToolTip = "左键旋转 · 右键平移 · 滚轮缩放";
            Grid.SetColumn(solid, 2); views.Children.Add(solid);
            var previewWidth = solidColumn.Width;
            previewToggle.Click += (s, e) =>
            {
                var show = previewToggle.IsChecked == true;
                if (!show) previewWidth = solidColumn.Width;
                solid.Visibility = splitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                dividerColumn.Width = new GridLength(show ? 6 : 0);
                solidColumn.MinWidth = show ? 150 : 0;
                solidColumn.Width = show ? previewWidth : new GridLength(0);
                if (show) QueueSolidPreview();
            };
            Grid.SetColumn(views, 1); work.Children.Add(views);

            var tabs = Tabs();
            var division = AddTab(tabs, "分格");
            division.Children.Add(_selection);
            Field(division, "面板材料", _material);
            Field(division, "开启方式  K", _opening);
            _door.Style = _deleted.Style = CheckStyle;
            division.Children.Add(_door); division.Children.Add(_deleted);
            var dimensions = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            dimensions.ColumnDefinitions.Add(new ColumnDefinition());
            dimensions.ColumnDefinitions.Add(new ColumnDefinition());
            var widthFields = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
            Field(widthFields, "格宽 mm", _width);
            dimensions.Children.Add(widthFields);
            var heightFields = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
            Field(heightFields, "格高 mm", _height);
            Grid.SetColumn(heightFields, 1);
            dimensions.Children.Add(heightFields);
            division.Children.Add(dimensions);
            WireNumber(_width, 1, 1000000, value => ResizeCell(value, null), () => SelectedCell == null ? 0 : SelectedCell.Right - SelectedCell.Left);
            WireNumber(_height, 1, 1000000, value => ResizeCell(null, value), () => SelectedCell == null ? 0 : SelectedCell.Top - SelectedCell.Bottom);
            _material.SelectionChanged += (s, e) => EditPanels(c => c.Material = (string)_material.SelectedItem, _material.SelectedItem != null);
            _opening.SelectionChanged += (s, e) => EditPanels(c => c.Opening = (string)_opening.SelectedItem, _opening.SelectedItem != null);
            _door.Click += (s, e) => EditPanels(c => { if (!c.IsDeleted) c.IsDoor = _door.IsChecked == true; });
            _deleted.Click += (s, e) => ToggleDeleted();
            var construction = AddTab(tabs, "构造");
            AddProfile(construction, "外框", "正面宽 mm", () => _draft.HasOuterFrame, value => _draft.HasOuterFrame = value,
                () => _draft.OuterFrameWidth, value => _draft.OuterFrameWidth = value);
            AddProfile(construction, "分隔框", "正面宽 mm", () => _draft.HasMullion, value => _draft.HasMullion = value,
                () => _draft.MullionWidth, value => _draft.MullionWidth = value);
            AddNumber(construction, "门边框宽 mm（0 为无）", 0, 500, () => _draft.DoorFrameWidth, value => _draft.DoorFrameWidth = value);
            AddChoice(construction, "门框形式  N", new[] { "N型", "口型" }, () => _draft.DoorFrameType, value => _draft.DoorFrameType = value);
            AddProfile(construction, "安装缝", "每边 mm", () => _draft.HasInstallationGap, value => ChangeGap(value, _draft.InstallationGap),
                () => _draft.InstallationGap, value => ChangeGap(_draft.HasInstallationGap, value));
            if (IsBay)
            {
                var bay = AddTab(tabs, "凸窗");
                AddChoice(bay, "左转折", new[] { "墙", "窗" }, () => _draft.BayLeftSide, value => _draft.BayLeftSide = value);
                AddNumber(bay, "左转折进深 mm", 1, 5000, () => BayDepth(1), value => ChangeDepth(1, value));
                AddChoice(bay, "右转折", new[] { "墙", "窗" }, () => _draft.BayRightSide, value => _draft.BayRightSide = value);
                AddNumber(bay, "右转折进深 mm", 1, 5000, () => BayDepth(2), value => ChangeDepth(2, value));
            }
            var inspector = Card(Panel("属性", tabs)); Grid.SetColumn(inspector, 2); work.Children.Add(inspector);
            root.Children.Add(work);
            var canvas = new Border { Child = root };
            canvas.SetResourceReference(Border.BackgroundProperty, "BppCanvas");
            return canvas;
        }

        private static StackPanel AddTab(TabControl tabs, string name)
        {
            var panel = new StackPanel { Margin = new Thickness(12) };
            tabs.Items.Add(new TabItem { Header = name, Content = Scroll(panel) });
            return panel;
        }

        private void AddChoice(Panel panel, string label, string[] choices, Func<string> read, Action<string> write)
        {
            var box = Combo(choices);
            Field(panel, label, box);
            _refreshFields.Add(() => box.SelectedItem = read());
            box.SelectionChanged += (s, e) =>
            {
                if (!_updating && box.SelectedItem is string value) { write(value); Complete(); }
            };
        }

        private TextBox AddNumber(Panel panel, string label, double min, double max, Func<double> read, Action<double> write)
        {
            var box = new TextBox { MinHeight = 30 };
            Field(panel, label, box);
            _refreshFields.Add(() => box.Text = Number(read()));
            WireNumber(box, min, max, value =>
            {
                if (Math.Abs(value - read()) < .001) return;
                try { write(value); Complete(); }
                catch (InvalidOperationException ex) { ShowError(ex.Message); }
            }, read);
            return box;
        }

        private void AddProfile(Panel panel, string label, string field, Func<bool> read, Action<bool> write,
            Func<double> number, Action<double> change)
        {
            var check = new CheckBox { Content = label, Style = CheckStyle, Margin = new Thickness(0, 10, 0, 0) };
            panel.Children.Add(check);
            var entry = AddNumber(panel, field, 0, 500, number, change);
            _refreshFields.Add(() => { check.IsChecked = read(); entry.IsEnabled = read(); });
            check.Click += (s, e) =>
            {
                try { write(check.IsChecked == true); Complete(); }
                catch (InvalidOperationException ex) { check.IsChecked = read(); ShowError(ex.Message); }
            };
        }

        private void WireNumber(TextBox box, double min, double max, Action<double> commit, Func<double> read)
        {
            void Save()
            {
                if (_updating || !box.IsEnabled || box.Text == Number(read())) return;
                if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max)
                    commit(value);
                else ShowError("请输入 " + Number(min) + "～" + Number(max) + " 范围内的数值。");
                box.Text = Number(read());
            }
            box.LostKeyboardFocus += (s, e) => Save();
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Save(); e.Handled = true; _canvas.Focus(); } };
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { if (!_canvas.CancelInteraction()) _window.Close(); e.Handled = true; return; }
            for (var element = e.OriginalSource as DependencyObject; element is Visual; element = VisualTreeHelper.GetParent(element))
                if (element is TextBoxBase || element is ComboBox) return;
            e.Handled = HandleShortcut(e.Key, Keyboard.Modifiers);
        }

        private bool HandleShortcut(Key key, ModifierKeys modifiers)
        {
            if ((modifiers & ModifierKeys.Control) != 0 && (key == Key.Z || key == Key.Y))
            {
                History(key == Key.Y || (modifiers & ModifierKeys.Shift) != 0);
                return true;
            }
            if ((modifiers & ~ModifierKeys.Shift) != ModifierKeys.None || _canvas.IsEditing) return false;
            if (_shortcuts.TryGetValue(key, out var action)) { action(); return true; }
            if (key == Key.K)
            {
                if (_canvas.Selected.Count == 0) ShowError("请先选择要切换开启方式的分格。");
                else EditPanels(c => { if (!c.IsDeleted) c.Opening = OpeningModes[(_opening.SelectedIndex + 1) % OpeningModes.Length]; });
                return true;
            }
            if (key == Key.N && (_draft.ElevationType ?? "").Contains("门"))
            {
                _draft.DoorFrameType = _draft.DoorFrameType == "口型" ? "N型" : "口型";
                Complete();
                return true;
            }
            return false;
        }

        private delegate bool EditLayout(out string error);
        private void Execute(EditLayout operation, bool clear = false)
        {
            if (_canvas.IsEditing) return;
            if (!operation(out var error)) { ShowError(error); return; }
            if (clear) _canvas.Selected.Clear();
            Complete();
        }

        private void Split(bool vertical)
        {
            if (!int.TryParse(_count.Text, out var count) || count < 2 || count > 20)
            {
                ShowError("等分数量须为 2～20 的整数。"); return;
            }
            Execute((out string error) => State.Split(_canvas.Selected.DefaultIfEmpty(0), vertical, count, out error,
                glazeNewWindowCells: _draft.ElevationType == "门联窗"), clear: true);
        }

        private DoorWindowLayoutCell SelectedCell => _canvas.Selected.Count == 1 ? State.Cells[_canvas.Selected.First()] : null;
        private void EditPanels(Action<DoorWindowLayoutCell> change, bool enabled = true)
        {
            if (_updating || !enabled || _canvas.Selected.Count == 0) return;
            Execute((out string error) => State.Edit(cells =>
            {
                foreach (var index in _canvas.Selected) change(cells[index]);
            }, out error));
        }

        private void ToggleDeleted()
        {
            if (_canvas.Selected.Count == 0) { ShowError("请先选择面板。"); return; }
            var remove = _canvas.Selected.Any(index => !State.Cells[index].IsDeleted);
            EditPanels(cell => { cell.IsDeleted = remove; if (remove) cell.IsDoor = false; });
        }

        private void ResizeCell(double? width, double? height)
        {
            var cell = SelectedCell;
            if (cell == null) return;
            Execute((out string error) => State.SetCellSize(_canvas.Selected.First(),
                width ?? cell.Right - cell.Left, height ?? cell.Top - cell.Bottom, out error));
        }

        private void ResetFace()
        {
            if (_canvas.IsEditing) return;
            _states[_faceIndex] = new OpeningLayoutEditing(State.Width, State.Height, new[] { DefaultCell(State.Width, State.Height, _faceIndex) });
            SelectFace(_faceIndex);
            Complete();
        }

        private void ChangeGap(bool enabled, double gap)
        {
            var amount = enabled ? gap * 2 : 0;
            if (Math.Min(_draft.Width, _draft.Height) - amount <= 1)
                throw new InvalidOperationException("安装缝须小于洞口尺寸的一半。");
            _draft.HasInstallationGap = enabled;
            _draft.InstallationGap = gap;
            ResizeStates();
        }

        private void ChangeDepth(int face, double value)
        {
            if (face == 1) _draft.BayLeftDepth = value;
            else _draft.BayRightDepth = value;
            ResizeStates();
        }

        private double BayDepth(int face)
        {
            var value = face == 1 ? _draft.BayLeftDepth : _draft.BayRightDepth;
            return value > 0 ? value : 600;
        }

        private double FrameWidth => Math.Max(1, _draft.Width - (_draft.HasInstallationGap ? 2 * _draft.InstallationGap : 0));
        private double FrameHeight => Math.Max(1, _draft.Height - (_draft.HasInstallationGap ? 2 * _draft.InstallationGap : 0));
        private double FaceWidth(int index) => index == 0 ? FrameWidth : BayDepth(index);

        private void ResizeStates()
        {
            SyncDraft();
            RebuildStates();
        }

        private void RebuildStates()
        {
            for (var i = 0; i < _states.Length; i++)
            {
                var width = FaceWidth(i);
                var height = FrameHeight;
                var layout = i == 0 ? _draft.CustomCellLayout : i == 1 ? _draft.BayLeftCellLayout : _draft.BayRightCellLayout;
                var cells = DoorWindowElevationGeometryBuilder.ParseCellLayout(layout);
                if (cells.Count == 0 && i == 0)
                {
                    try
                    {
                        var item = _draft.CopyDivisionDraft();
                        if (IsBay) item.ElevationType = "普通窗";
                        var geometry = DoorWindowElevationGeometryBuilder.Build(item);
                        cells = geometry.Cells.Select(cell => new DoorWindowLayoutCell
                        {
                            Left = cell.Left - geometry.FrameLeft, Right = cell.Right - geometry.FrameLeft,
                            Bottom = cell.Bottom - geometry.FrameBottom, Top = cell.Top - geometry.FrameBottom,
                            Material = cell.Material, Opening = cell.Opening, IsDoor = cell.IsDoor, IsDeleted = cell.IsDeleted
                        }).ToList();
                    }
                    catch (InvalidOperationException) { }
                }
                if (cells.Count == 0) cells.Add(DefaultCell(width, height, i));
                else
                {
                    var oldWidth = cells.Max(c => c.Right);
                    var oldHeight = cells.Max(c => c.Top);
                    if (oldWidth > 0 && oldHeight > 0)
                        foreach (var cell in cells)
                        {
                            cell.Left *= width / oldWidth; cell.Right *= width / oldWidth;
                            cell.Bottom *= height / oldHeight; cell.Top *= height / oldHeight;
                        }
                }
                _states[i] = new OpeningLayoutEditing(width, height, cells);
            }
            _canvas.State = _states[_faceIndex];
        }

        private DoorWindowLayoutCell DefaultCell(double width, double height, int face) => new DoorWindowLayoutCell
        {
            Right = width, Top = height, Opening = "固定",
            Material = face == 0 ? _draft.Material ?? "无" : "玻璃",
            IsDoor = face == 0 && (_draft.ElevationType ?? "").Contains("门") && _draft.ElevationType != "门联窗"
        };

        private void SelectFace(int face)
        {
            _canvas.CancelInteraction();
            _faceIndex = face; _canvas.State = _states[face];
            _canvas.Selected.Clear(); _canvas.Fit();
            _canvas.UpdateDrawing(); UpdateSelection();
        }

        private void UpdateSelection()
        {
            var previous = _updating;
            _updating = true;
            var selected = _canvas.Selected.Where(i => i < State.Cells.Count).Select(i => State.Cells[i]).ToArray();
            var first = selected.FirstOrDefault();
            _selection.Text = selected.Length == 0 ? "未选择面板" : $"已选择 {selected.Length} 个面板";
            _opening.IsEnabled = _material.IsEnabled = _door.IsEnabled = _deleted.IsEnabled = first != null;
            _opening.SelectedItem = first != null && selected.All(c => c.Opening == first.Opening) ? first.Opening : null;
            _material.SelectedItem = first != null && selected.All(c => c.Material == first.Material) ? first.Material : null;
            _door.IsChecked = first != null && selected.All(c => c.IsDoor);
            _deleted.IsChecked = first != null && selected.All(c => c.IsDeleted);
            _width.IsEnabled = _height.IsEnabled = selected.Length == 1;
            _width.Text = _width.IsEnabled ? Number(first.Right - first.Left) : "";
            _height.Text = _height.IsEnabled ? Number(first.Top - first.Bottom) : "";
            _updating = previous;
        }

        private DoorWindowElevationGeometry BuildFaceDrawing()
        {
            var face = _draft.CopyDivisionDraft();
            face.CustomCellLayout = Serialize(State);
            face.DivisionPreset = face.OpeningMode = "自定义";
            if (_faceIndex != 0)
            {
                face.Width = State.Width; face.Height = State.Height;
                face.HasInstallationGap = false;
            }
            if (IsBay) face.ElevationType = "普通窗";
            return DoorWindowElevationGeometryBuilder.Build(face);
        }

        private void Complete()
        {
            _states[_faceIndex] = State;
            var next = Capture();
            if (next.Signature != _accepted.Signature)
            {
                _undo.Push(_accepted); _redo.Clear(); _accepted = next;
            }
            Refresh();
        }

        private void Refresh()
        {
            _updating = true;
            foreach (var refresh in _refreshFields) refresh();
            var faces = new List<string> { Faces[0] };
            if (IsBay && _draft.BayLeftSide == "窗") faces.Add(Faces[1]);
            if (IsBay && _draft.BayRightSide == "窗") faces.Add(Faces[2]);
            if (!faces.Contains(Faces[_faceIndex])) SelectFace(0);
            _face.ItemsSource = faces;
            _face.SelectedItem = Faces[_faceIndex];
            _face.IsEnabled = faces.Count > 1;
            _updating = false;
            UpdateSelection(); _canvas.UpdateDrawing();
            _status.Text = "Shift 加选 / 减选 · 两点框选 · 拖动中梃 · 滚轮缩放";
            QueueSolidPreview();
        }

        private void QueueSolidPreview() => _previewTimer.Start();

        private void ShowSolidPreview()
        {
            if (!_window.IsVisible || !_solid.IsVisible) return;
            try
            {
                var item = _draft;
                if (_canvas.IsDragging)
                {
                    item = _draft.CopyDivisionDraft();
                    if (_faceIndex == 0) item.CustomCellLayout = Serialize(State);
                    else if (_faceIndex == 1) item.BayLeftCellLayout = Serialize(State);
                    else item.BayRightCellLayout = Serialize(State);
                }
                _solid.ShowItem(item);
            }
            catch (InvalidOperationException ex) { ShowError(ex.Message); }
        }

        private void History(bool redo)
        {
            if (_canvas.IsEditing) return;
            var from = redo ? _redo : _undo;
            var to = redo ? _undo : _redo;
            if (from.Count == 0) return;
            to.Push(Capture());
            _accepted = from.Pop();
            _draft = _accepted.Draft.CopyDivisionDraft();
            _faceIndex = _accepted.Face;
            RebuildStates(); SelectFace(_faceIndex);
            foreach (var index in _accepted.Selected.Where(i => i < State.Cells.Count)) _canvas.Selected.Add(index);
            Refresh();
        }

        private Snapshot Capture()
        {
            SyncDraft();
            return new Snapshot { Draft = _draft.CopyDivisionDraft(), Face = _faceIndex, Selected = _canvas.Selected.ToArray() };
        }

        private void SyncDraft(bool drawingOrder = false)
        {
            IEnumerable<DoorWindowLayoutCell> Cells(int index) => drawingOrder ? Ordered(_states[index]) : _states[index].Cells;
            _draft.DivisionPreset = _draft.OpeningMode = "自定义";
            _draft.CustomCellLayout = DoorWindowElevationGeometryBuilder.SerializeCellLayout(Cells(0));
            _draft.BayLeftCellLayout = DoorWindowElevationGeometryBuilder.SerializeCellLayout(Cells(1));
            _draft.BayRightCellLayout = DoorWindowElevationGeometryBuilder.SerializeCellLayout(Cells(2));
            _draft.CellOpeningModes = string.Join("|", Cells(0).Select(c => c.Opening ?? "固定"));
        }

        private void Apply()
        {
            try
            {
                SyncDraft(drawingOrder: true);
                DoorWindowElevationGeometryBuilder.Build(_draft);
                var door = Ordered(_states[0]).FirstOrDefault(cell => cell.IsDoor && !cell.IsDeleted);
                if (door != null)
                {
                    _draft.DoorPlacement = Math.Abs((door.Left + door.Right) / 2 - FrameWidth / 2) < 1 ? "居中" :
                        door.Left < FrameWidth / 2 ? "靠左" : "靠右";
                    _draft.DoorEdgeDistance = _draft.DoorPlacement == "靠右" ? Math.Max(0, FrameWidth - door.Right) : door.Left;
                }
                _source.ApplyDivisionDraft(_draft);
                _window.DialogResult = true;
            }
            catch (InvalidOperationException ex) { ShowError(ex.Message); }
        }

        private sealed class Snapshot
        {
            internal DoorWindowScheduleItem Draft;
            internal int Face;
            internal int[] Selected;
            internal string Signature => string.Join(";", Draft.CustomCellLayout, Draft.BayLeftCellLayout, Draft.BayRightCellLayout,
                Draft.BayLeftSide, Draft.BayRightSide, Draft.BayLeftDepth, Draft.BayRightDepth, Draft.HasInstallationGap, Draft.InstallationGap,
                Draft.HasOuterFrame, Draft.OuterFrameWidth, Draft.HasMullion, Draft.MullionWidth, Draft.DoorFrameType, Draft.DoorFrameWidth);
        }

        private void ShowError(string message) => _status.Text = message;
        private static IEnumerable<DoorWindowLayoutCell> Ordered(OpeningLayoutEditing state) => state.Cells.OrderByDescending(c => c.Top).ThenBy(c => c.Left);
        private static string Serialize(OpeningLayoutEditing state) => DoorWindowElevationGeometryBuilder.SerializeCellLayout(Ordered(state));
        private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        private static string StepPath => UserDataPaths.SettingsFile("门窗分格编辑.ini", "door-window-editor.ini");
        private static double ReadStep()
        {
            try
            {
                if (File.Exists(StepPath) && double.TryParse(File.ReadAllText(StepPath).Split('=').Last().Trim(),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0 && value <= 1000) return value;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return 5;
        }
        private static void SaveStep(double value)
        {
            try { File.WriteAllText(StepPath, "鼠标拖动步长毫米=" + Number(value)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
