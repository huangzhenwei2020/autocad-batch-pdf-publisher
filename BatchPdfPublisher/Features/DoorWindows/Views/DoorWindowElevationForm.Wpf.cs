using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using static BatchPdfPublisher.Views.DoorWindowWpfUi;

namespace BatchPdfPublisher.Views
{
    internal sealed partial class DoorWindowElevationForm
    {
        private bool _closed;
        private ListCollectionView _visibleRows;
        private readonly TextBox _search = new TextBox { Width = 180, MinHeight = 32 };
        private readonly TextBlock _headerSummary = Text("", 12, true);
        private readonly TextBlock _checkedSummary = Text("已勾选 0 项", 13);
        private readonly TextBlock _emptyTable = Text("暂无门窗，可拾取门窗表或新建门窗。", 14, true);
        private readonly StackPanel _itemProperties = new StackPanel { Margin = new Thickness(12, 6, 12, 8) };
        private readonly StackPanel _itemFloors = new StackPanel { Margin = new Thickness(12, 6, 12, 8) };
        private readonly TextBlock _previewCaption = Text("", 16);
        private readonly TextBlock _previewDescription = Text("", 13, true);
        private Button _editButton, _editOpeningButton, _insertButton, _clearTableButton;
        private const double ToolbarHeight = 34;
        private const double WorkspaceGap = 8;
        private DoorWindowScheduleItem CurrentItem => _grid.CurrentItem is DoorWindowScheduleItem current && _grid.SelectedItems.Contains(current)
            ? current : _grid.SelectedItem as DoorWindowScheduleItem;

        internal void BindToDocument()
        {
            var manager = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager;
            void UpdateTitle(Document active)
            {
                var name = System.IO.Path.GetFileName(_document.Name);
                Title = ReferenceEquals(active, _document) ? "批量门窗立面 · " + name : "批量门窗立面 · 已暂停 · " + name;
            }
            void ActivatedDocument(object sender, DocumentCollectionEventArgs e) => UpdateTitle(e.Document);
            void DestroyedDocument(object sender, DocumentCollectionEventArgs e)
            {
                if (ReferenceEquals(e.Document, _document)) Dispatcher.BeginInvoke(new Action(Close));
            }
            manager.DocumentActivated += ActivatedDocument;
            manager.DocumentToBeDestroyed += DestroyedDocument;
            Activated += (sender, args) =>
            {
                if (!ReferenceEquals(manager.MdiActiveDocument, _document) && manager.Cast<Document>().Contains(_document))
                    manager.MdiActiveDocument = _document;
            };
            Closed += (sender, args) =>
            {
                manager.DocumentActivated -= ActivatedDocument;
                manager.DocumentToBeDestroyed -= DestroyedDocument;
            };
            UpdateTitle(manager.MdiActiveDocument);
        }

        private UIElement Build()
        {
            ConfigureGrid();
            WireFloorPopup();
            var root = new DockPanel { UseLayoutRounding = true, SnapsToDevicePixels = true };
            var header = new StackPanel { Margin = new Thickness(WorkspaceGap) };
            var commands = new DockPanel();
            var sourceMenu = CommandMenu("门窗表来源", "List",
                ("导入表格", (Action)ImportFromFile),
                ("加载楼层登记", () => { if (!LoadRegisteredFloors()) _status.Text = "当前项目没有可用的楼层登记。"; }),
                ("定位来源表", LocateSource), ("打开诊断日志", OpenLog));
            var previewToggle = new Button { Content = "隐藏立面预览", MinWidth = 112 };
            BppIcons.SetKind(previewToggle, "Frame");
            var headerActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            headerActions.Children.Add(ToolbarControl(previewToggle));
            headerActions.Children.Add(ToolbarControl(sourceMenu, false));
            DockPanel.SetDock(headerActions, Dock.Right);
            commands.Children.Add(headerActions);
            var drawingActions = new WrapPanel();
            drawingActions.Children.Add(ToolbarControl(Button("拾取门窗表", Repick, "Select")));
            drawingActions.Children.Add(ToolbarControl(Button("新建门窗", () => EditManualOpening(), "Plus", true)));
            _clearTableButton = Button("清空门窗表", ClearDoorWindowTable);
            drawingActions.Children.Add(ToolbarControl(_clearTableButton));
            commands.Children.Add(drawingActions);
            header.Children.Add(commands);
            var modes = new WrapPanel { Margin = new Thickness(0, WorkspaceGap, 0, 0) };
            _summaryMode = Button("汇总统计", () => ChangeFloorStatisticsMode(false), "List");
            _floorMode = Button("分层统计", () => ChangeFloorStatisticsMode(true));
            _floorSourcesButton = Button("楼层来源", OpenFloorSources, "List");
            var pickFloor = Button("拾取楼层表", () => PickFloorSource(), "Plus");
            modes.Children.Add(ToolbarControl(_summaryMode));
            modes.Children.Add(ToolbarControl(_floorMode));
            modes.Children.Add(ToolbarControl(_floorSourcesButton));
            modes.Children.Add(ToolbarControl(pickFloor));
            _headerSummary.Margin = new Thickness(4, 0, 0, 0);
            modes.Children.Add(_headerSummary);
            header.Children.Add(modes);
            var headerBand = Band(header);
            DockPanel.SetDock(headerBand, Dock.Top);
            root.Children.Add(headerBand);

            var footer = new DockPanel { Margin = new Thickness(WorkspaceGap) };
            var outputs = new StackPanel { Orientation = Orientation.Horizontal };
            outputs.Children.Add(ToolbarControl(CommandMenu("门窗表与更新", "List",
                ("插入门窗表", (Action)InsertDoorWindowSchedule), ("更新已生成立面", UpdateGeneratedElevation))));
            outputs.Children.Add(ToolbarControl(FlyoutButton("排版设置", "Gear", BuildOutputTools(), "排版设置", PlacementMode.Top)));
            _insertButton = Button("插入所选立面", InsertElevations, "Publish", true);
            _insertButton.ToolTip = "插入全部已勾选且参数完整的立面，包括筛选后暂未显示的门窗。";
            outputs.Children.Add(ToolbarControl(_insertButton, false));
            DockPanel.SetDock(outputs, Dock.Right);
            footer.Children.Add(outputs);
            _checkedSummary.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(_checkedSummary, Dock.Left);
            footer.Children.Add(_checkedSummary);
            _status.Margin = new Thickness(0, 0, WorkspaceGap, 0);
            _status.TextWrapping = TextWrapping.NoWrap;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.SetBinding(ToolTipProperty, new Binding("Text") { Source = _status });
            footer.Children.Add(_status);
            var footerBand = Band(footer, true);
            DockPanel.SetDock(footerBand, Dock.Bottom);
            root.Children.Add(footerBand);

            var workspace = new Grid { Margin = new Thickness(WorkspaceGap), ClipToBounds = true };
            const double minTableWidth = 365;
            const double minPreviewWidth = 220;
            const double dividerWidth = WorkspaceGap;
            var tableColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = minTableWidth };
            workspace.ColumnDefinitions.Add(tableColumn);
            var dividerColumn = new ColumnDefinition { Width = new GridLength(dividerWidth) };
            workspace.ColumnDefinitions.Add(dividerColumn);
            var previewColumn = new ColumnDefinition { Width = new GridLength(0) };
            workspace.ColumnDefinitions.Add(previewColumn);
            _emptyTable.HorizontalAlignment = HorizontalAlignment.Center;
            _emptyTable.IsHitTestVisible = false;
            _emptyTable.SetBinding(VisibilityProperty, new Binding("HasItems") { Source = _grid, Converter = new EmptyGridVisibility() });
            var table = new Grid { Margin = new Thickness(2, 0, 2, 2) };
            table.Children.Add(_grid);
            table.Children.Add(_emptyTable);
            var tableTools = BuildMatrixToolbar();
            var tablePanel = Panel("门窗统计表", table);
            var toolbarBand = new Border { Child = tableTools, Padding = new Thickness(10, 6, 10, 1),
                BorderBrush = Outline, BorderThickness = new Thickness(0, 0, 0, 1) };
            DockPanel.SetDock(toolbarBand, Dock.Top);
            tablePanel.Children.Insert(1, toolbarBand);
            workspace.Children.Add(Card(tablePanel));

            var inspector = Card(Panel("立面预览", BuildInspector()));
            Grid.SetColumn(inspector, 2);
            workspace.Children.Add(inspector);
            var splitter = new Thumb
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeWE,
                ToolTip = "拖动调整预览宽度"
            };
            var grip = new FrameworkElementFactory(typeof(Border));
            grip.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var gripTemplate = new ControlTemplate(typeof(Thumb)) { VisualTree = grip };
            splitter.Template = gripTemplate;
            AutomationProperties.SetName(splitter, "调整立面预览宽度");
            double preferredPreview = 0.29;
            void ResizePreview()
            {
                if (inspector.Visibility != Visibility.Visible || workspace.ActualWidth <= dividerWidth) return;
                var available = workspace.ActualWidth - dividerWidth;
                var leftMinimum = Math.Min(minTableWidth, available * .55);
                var rightMinimum = Math.Min(minPreviewWidth, available - leftMinimum);
                tableColumn.MinWidth = leftMinimum;
                previewColumn.Width = new GridLength(Math.Max(rightMinimum,
                    Math.Min(available - leftMinimum, available * preferredPreview)));
            }
            workspace.SizeChanged += (s, e) => ResizePreview();
            void MoveDivider(double change)
            {
                var available = workspace.ActualWidth - dividerWidth;
                if (available <= 0) return;
                var minimum = Math.Min(minPreviewWidth, available - tableColumn.MinWidth);
                preferredPreview = Math.Max(minimum,
                    Math.Min(available - tableColumn.MinWidth, previewColumn.ActualWidth - change)) / available;
                ResizePreview();
            }
            splitter.DragDelta += (s, e) => MoveDivider(e.HorizontalChange);
            splitter.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Left && e.Key != Key.Right) return;
                MoveDivider(e.Key == Key.Left ? -16 : 16);
                e.Handled = true;
            };
            splitter.MouseDoubleClick += (s, e) => { preferredPreview = .29; ResizePreview(); };
            previewToggle.Click += (s, e) =>
            {
                var open = inspector.Visibility == Visibility.Visible;
                inspector.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
                splitter.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
                dividerColumn.Width = new GridLength(open ? 0 : dividerWidth);
                if (open) previewColumn.Width = new GridLength(0);
                else ResizePreview();
                previewToggle.Content = open ? "显示立面预览" : "隐藏立面预览";
            };
            Grid.SetColumn(splitter, 1);
            workspace.Children.Add(splitter);

            root.Children.Add(workspace);
            var background = new Border { Child = root };
            background.SetResourceReference(Border.BackgroundProperty, "BppCanvas");
            return new Grid { Children = { background, _floorPopup } };
        }

        private WrapPanel BuildMatrixToolbar()
        {
            var toolbar = new WrapPanel();
            _search.Width = 137;
            var searchHint = Text("搜索编号", 12, true);
            searchHint.Margin = new Thickness(9, 0, 2, 0);
            searchHint.IsHitTestVisible = false;
            var searchBox = new Grid { Margin = new Thickness(0, 0, WorkspaceGap, 5), Height = ToolbarHeight };
            _search.Margin = new Thickness(0);
            _search.VerticalContentAlignment = VerticalAlignment.Center;
            searchBox.Children.Add(_search);
            searchBox.Children.Add(searchHint);
            AutomationProperties.SetName(_search, "按编号搜索门窗");
            _search.TextChanged += (s, e) =>
            {
                searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                RefreshFilter();
            };
            _search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape || _search.Text.Length == 0) return;
                _search.Clear(); e.Handled = true;
            };
            toolbar.Children.Add(searchBox);
            _filterType.Width = 116;
            _filterType.VerticalContentAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(_filterType, "筛选门窗类型");
            _filterType.SelectionChanged += (s, e) => RefreshFilter();
            toolbar.Children.Add(ToolbarControl(_filterType, wrap: true));
            toolbar.Children.Add(ToolbarControl(FlyoutButton("批量修改", "Switch", BuildBatchTools(), "批量修改", PlacementMode.Bottom), wrap: true));
            var options = new ContextMenu();
            var details = new MenuItem { Header = "显示详细列", IsCheckable = true };
            details.Click += (s, e) => { _showDetails = details.IsChecked; RefreshFloorView(); };
            options.Items.Add(details);
            AddCommand(options, "勾选当前表", () => SelectVisible(true));
            AddCommand(options, "清空勾选", () => SelectAll(false));
            toolbar.Children.Add(ToolbarControl(MenuButton("表格设置", "Gear", options), false, true));
            return toolbar;
        }

        private static T ToolbarControl<T>(T control, bool gapAfter = true, bool wrap = false) where T : FrameworkElement
        {
            control.Height = ToolbarHeight;
            control.Margin = new Thickness(0, 0, gapAfter ? WorkspaceGap : 0, wrap ? 5 : 0);
            return control;
        }

        private static Button CommandMenu(string label, string icon, params (string, Action)[] commands)
        {
            var menu = new ContextMenu();
            foreach (var command in commands) AddCommand(menu, command.Item1, command.Item2);
            return MenuButton(label, icon, menu);
        }

        private static void AddCommand(ContextMenu menu, string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (s, e) => action();
            menu.Items.Add(item);
        }

        private static Button MenuButton(string label, string icon, ContextMenu menu)
        {
            var button = Button(label, () => menu.IsOpen = true, icon);
            button.ContextMenu = menu;
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            return button;
        }

        private Grid BuildInspector()
        {
            var content = new Grid { Margin = new Thickness(8, 5, 8, 3) };
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2.8, GridUnitType.Star), MinHeight = 128 });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 94 });
            content.Children.Add(_preview);
            _editButton = Button("编辑分格", () => EditCurrentDivision(), "Frame");
            _editButton.ToolTip = "也可双击门窗编号打开分格编辑。";
            _editButton.Margin = new Thickness(0, 7, 0, 7);
            _editOpeningButton = Button("修改洞口尺寸", () => EditManualOpening(CurrentItem), "Edit");
            _editOpeningButton.Margin = new Thickness(0, 0, 0, 6);
            _editOpeningButton.Visibility = Visibility.Collapsed;
            var selection = new StackPanel { Margin = new Thickness(6, 7, 6, 2) };
            _previewCaption.FontWeight = FontWeights.SemiBold;
            _previewCaption.TextAlignment = _previewDescription.TextAlignment = TextAlignment.Center;
            selection.Children.Add(_previewCaption);
            selection.Children.Add(_previewDescription);
            selection.Children.Add(_editButton);
            selection.Children.Add(_editOpeningButton);
            Grid.SetRow(selection, 1);
            content.Children.Add(selection);
            var tabs = Tabs();
            tabs.Items.Add(new TabItem { Header = "属性", Content = Scroll(_itemProperties) });
            tabs.Items.Add(new TabItem { Header = "楼层数量", Content = Scroll(_itemFloors) });
            Grid.SetRow(tabs, 2);
            content.Children.Add(tabs);
            return content;
        }

        private TabControl BuildBatchTools()
        {
            var tabs = Tabs();
            var batch = AddTab(tabs, "批量修改");
            Field(batch, "修改类型", _batchType);
            Field(batch, "分格模板", _batchDivision);
            Field(batch, "开启方式", _batchOpening);
            batch.Children.Add(Button("应用到多选 / 勾选", ApplyBatch, "Switch", true));
            batch.Children.Add(Button("批量构造设置", ApplyBatchConstruction, "Gear"));
            batch.Children.Add(Button("按尺寸自动判断", ApplyAutomaticSuggestions, "Refresh"));
            batch.Children.Add(Button("恢复默认样式", RestoreDefaultStyles));
            var designs = AddTab(tabs, "方案");
            Field(designs, "跨项目方案库", _templateChoice);
            LoadTemplateChoices();
            designs.Children.Add(Button("应用到多选 / 勾选", ApplySelectedTemplate, "Switch"));
            designs.Children.Add(Button("当前项保存为方案", SaveCurrentAsTemplate, "Save"));
            designs.Children.Add(Button("删除方案", DeleteSelectedTemplate, "Trash"));
            return tabs;
        }

        private StackPanel BuildOutputTools()
        {
            var output = new StackPanel { Margin = new Thickness(12) };
            Field(output, "出图比例", _drawingScale);
            _insertFrame.Style = _useTianzhengTitle.Style = CheckStyle;
            output.Children.Add(_insertFrame);
            output.Children.Add(_useTianzhengTitle);
            try { _useTianzhengTitle.IsChecked = DoorWindowLayoutPreviewForm.LoadSavedMargins().UseTianzhengTitle; }
            catch (IOException) { }
            output.Children.Add(Button("保存设置", () => SavePreferences(true), "Save"));
            return output;
        }

        private static Grid FlyoutButton(string label, string icon, UIElement body, string title, PlacementMode placement)
        {
            var popup = new Popup { StaysOpen = false, AllowsTransparency = true, Placement = placement,
                Child = new Border { Width = 330, Child = Card(Panel(title, body)) } };
            var button = Button(label, () => popup.IsOpen = !popup.IsOpen, icon);
            button.Margin = new Thickness(0);
            popup.PlacementTarget = button;
            var host = new Grid();
            host.Children.Add(button);
            host.Children.Add(popup);
            popup.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                popup.IsOpen = false;
                button.Focus();
                e.Handled = true;
            };
            return host;
        }

        private void RefreshFilter()
        {
            if (_visibleRows == null) return;
            CommitGridEdits();
            var current = CurrentItem;
            _visibleRows.Refresh();
            _grid.SelectedItem = current != null && _visibleRows.Contains(current) ? current : _visibleRows.Cast<DoorWindowScheduleItem>().FirstOrDefault();
            UpdatePreview();
        }

        private bool MatchesFilter(object value)
        {
            if (!(value is DoorWindowScheduleItem row)) return false;
            var type = _filterType.SelectedItem as string;
            var code = _search.Text.Trim();
            return (string.IsNullOrEmpty(type) || type == "全部类型" || row.ElevationType == type)
                && (code.Length == 0 || (row.Code ?? "").IndexOf(code, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void SelectVisible(bool selected)
        {
            CommitGridEdits();
            foreach (var row in _visibleRows.Cast<DoorWindowScheduleItem>()) row.Selected = selected && IsSelectable(row);
            RefreshSelectionBindings();
        }

        private void UpdateInspector(DoorWindowScheduleItem item)
        {
            _editButton.IsEnabled = item != null;
            _editOpeningButton.Visibility = item != null && _manualRows.Contains(item) ? Visibility.Visible : Visibility.Collapsed;
            _previewCaption.Text = item?.Code ?? "";
            _previewDescription.Text = item == null ? "" : item.SizeText + " mm · " + item.ElevationType;
            _itemProperties.Children.Clear();
            _itemFloors.Children.Clear();
            if (item == null)
            {
                _itemProperties.Children.Add(Text("选择一行查看属性", 13, true));
                _itemFloors.Children.Add(Text("选择一行查看数量", 13, true));
                return;
            }
            DetailRow(_itemProperties, "编号", item.Code);
            DetailRow(_itemProperties, "洞口尺寸", item.SizeText + " mm");
            DetailRow(_itemProperties, "类型", item.ElevationType);
            DetailRow(_itemProperties, "开启方式", item.OpeningMode);
            DetailRow(_itemProperties, "分格模板", item.DivisionPreset);
            DetailRow(_itemProperties, "状态", item.StatusDisplay);
            DetailRow(_itemFloors, "总数量", item.Quantity.ToString());
            if (item.FloorQuantities.Count == 0) _itemFloors.Children.Add(Text("暂无分层数量", 13, true));
            foreach (var floor in item.FloorQuantities) DetailRow(_itemFloors, floor.FloorName, floor.DisplayText);
        }

        private static void DetailRow(Panel panel, string label, string value)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(Text(label, 12, true));
            var text = Text(string.IsNullOrWhiteSpace(value) ? "—" : value, 13);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            panel.Children.Add(new Border { Child = row, BorderBrush = Outline, BorderThickness = new Thickness(0, 0, 0, 1) });
        }

        private sealed class EmptyGridVisibility : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
                => value is bool hasItems && hasItems ? Visibility.Collapsed : Visibility.Visible;

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
                => Binding.DoNothing;
        }
        private static StackPanel AddTab(TabControl parent, string header)
        {
            var content = new StackPanel { Margin = new Thickness(10, 8, 10, 10) };
            parent.Items.Add(new TabItem { Header = header, Content = Scroll(content) });
            return content;
        }

        private void ConfigureGrid()
        {
            _grid.AutoGenerateColumns = false;
            _grid.CanUserAddRows = _grid.CanUserDeleteRows = false;
            _grid.CanUserSortColumns = true;
            _grid.HeadersVisibility = DataGridHeadersVisibility.Column;
            _grid.SelectionUnit = DataGridSelectionUnit.FullRow;
            _grid.SelectionMode = DataGridSelectionMode.Extended;
            _grid.EnableRowVirtualization = _grid.EnableColumnVirtualization = true;
            _grid.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);
            _grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            _grid.RowHeight = 42;
            var columnHeaderStyle = new Style(typeof(DataGridColumnHeader), (Style)FindResource(typeof(DataGridColumnHeader)));
            columnHeaderStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            columnHeaderStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 4, 9, 4)));
            columnHeaderStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, ToolbarHeight));
            _grid.ColumnHeaderStyle = columnHeaderStyle;
            _grid.SizeChanged += (s, e) =>
            {
                _grid.RowHeight = e.NewSize.Height < 480 ? 34 : 42;
                _grid.FontSize = e.NewSize.Width < 740 ? 13 : 15;
            };
            _grid.FontSize = 15;
            _grid.BorderThickness = new Thickness(0);
            _visibleRows = new ListCollectionView((IList)_rows) { Filter = MatchesFilter };
            _rows.ListChanged += (s, e) => { if (!_visibleRows.IsEditingItem) _visibleRows.Refresh(); };
            _grid.ItemsSource = _visibleRows;
            AddCheck("勾选", "Selected", 54);
            AddText("编号", "Code", 111);
            AddText("洞口 (mm)", "SizeText", 138, true);
            AddText("合计", "Quantity", 72, true);
            AddChoices("类型", "ElevationType", 130, DoorWindowTypes);
            AddChoices("开启方式", "OpeningMode", 118, _batchOpening.Items.Cast<string>().Skip(1));
            AddText("状态", "StatusDisplay", 150, true);
            _grid.Columns[0].MinWidth = 45;
            ConfigureColumn(3, 62, .65);
            ConfigureColumn(4, 76, 1.2);
            ConfigureColumn(5, 81, 1.02);
            ConfigureColumn(6, 137, 1.65);
            _grid.Columns[1].MinWidth = 75;
            _grid.Columns[2].MinWidth = 104;
            var countHeader = new Style(typeof(DataGridColumnHeader), columnHeaderStyle);
            countHeader.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
            _grid.Columns[3].HeaderStyle = countHeader;
            AddChoices("分格模板", "DivisionPreset", 112, _batchDivision.Items.Cast<string>().Skip(1));
            AddCheck("消防救援", "GenerateFireRescueElevation", 80);
            AddText("分层数量", "FloorQuantitySummary", 150, true);
            AddCheck("安装缝", "HasInstallationGap", 65);
            AddText("安装缝 mm", "InstallationGap", 88);
            AddCheck("外框", "HasOuterFrame", 54);
            AddText("外框宽 mm", "OuterFrameWidth", 88);
            AddCheck("分隔框", "HasMullion", 64);
            AddText("分隔框宽 mm", "MullionWidth", 96);
            AddChoices("门套", "DoorFrameType", 72, new[] { "N型", "口型" });
            AddText("门边框宽 mm", "DoorFrameWidthDisplay", 92);
            AddChoices("材质", "Material", 78, new[] { "无", "玻璃", "实板", "百叶" });
            AddText("离地高 mm", "SillHeightDisplay", 88);
            AddChoices("图集名称", "AtlasName", 150, DoorWindowElevationSuggestionService.AtlasChoices());
            AddText("备注", "Remarks", 140);
            AddText("窗框外包", "FrameSizeText", 105, true);
            AddText("来源备注", "SourceNote", 140, true);
            foreach (var column in _grid.Columns.Skip(7))
            {
                column.MinWidth = column.Width.Value;
                column.Visibility = Visibility.Collapsed;
            }
            _baseColumns = _grid.Columns.ToArray();
            _grid.FrozenColumnCount = 3;
            _grid.SelectionChanged += (s, e) => UpdatePreview();
            var rowMenu = new ContextMenu();
            DoorWindowScheduleItem rowToDelete = null;
            AddCommand(rowMenu, "删除此门窗", () => DeleteTableRow(rowToDelete));
            _grid.ContextMenu = rowMenu;
            _grid.ContextMenuOpening += (s, e) =>
            {
                var row = e.CursorLeft < 0 ? CurrentItem : Ancestor<DataGridRow>(e.OriginalSource)?.Item as DoorWindowScheduleItem;
                if (row == null || !_rows.Contains(row)) { e.Handled = true; return; }
                rowToDelete = row;
                if (!_grid.SelectedItems.Contains(row)) _grid.SelectedItem = row;
            };
            _grid.PreviewMouseDoubleClick += (s, e) =>
            {
                var cell = Ancestor<DataGridCell>(e.OriginalSource);
                if (cell == null || cell.Column is DataGridTemplateColumn || Ancestor<CheckBox>(e.OriginalSource) != null) return;
                if (cell.Column.SortMemberPath == "Code" || cell.IsReadOnly)
                {
                    if (cell.DataContext is DoorWindowScheduleItem row) EditCurrentDivision(row);
                    e.Handled = true;
                }
            };
            _grid.BeginningEdit += (s, e) =>
            {
                if (e.Column.SortMemberPath == "SillHeightDisplay" && e.Row.Item is DoorWindowScheduleItem item
                    && !(item.ElevationType ?? "").Contains("窗")) e.Cancel = true;
            };
            _grid.AddHandler(Binding.SourceUpdatedEvent, new EventHandler<DataTransferEventArgs>((s, e) =>
            {
                var target = e.TargetObject;
                var binding = BindingOperations.GetBinding(target, e.Property);
                var row = (target as FrameworkElement)?.DataContext as DoorWindowScheduleItem;
                if (row == null || binding?.Path == null) return;
                var property = binding.Path.Path;
                if (property == "Selected") { UpdateSummary(); return; }
                _grid.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_rows.Contains(row)) OnGridCellValueChanged(row, property);
                }), DispatcherPriority.DataBind);
            }));

            void ConfigureColumn(int index, double minimum, double weight)
            {
                var column = _grid.Columns[index];
                column.MinWidth = minimum;
                column.Width = new DataGridLength(weight, DataGridLengthUnitType.Star);
            }
        }

        private static T Ancestor<T>(object original) where T : DependencyObject
        {
            for (var element = original as DependencyObject; element != null; element = element is Visual
                ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
                if (element is T match) return match;
            return null;
        }

        private static Binding GridBinding(string property, bool readOnly = false) => new Binding(property)
        {
            Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay,
            NotifyOnSourceUpdated = !readOnly,
            ValidatesOnExceptions = true
        };

        private void AddText(string caption, string property, double width, bool readOnly = false)
        {
            var elementStyle = new Style(typeof(TextBlock));
            elementStyle.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(3, 0, 2, 0)));
            elementStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            elementStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            elementStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(property)));
            if (property == "Quantity") elementStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
            _grid.Columns.Add(new DataGridTextColumn { Header = caption, SortMemberPath = property, Width = width,
                Binding = GridBinding(property, readOnly), IsReadOnly = readOnly, ElementStyle = elementStyle });
        }

        private void AddChoices(string caption, string property, double width, IEnumerable<string> choices)
        {
            _grid.Columns.Add(new DataGridComboBoxColumn { Header = caption, SortMemberPath = property, Width = width,
                ItemsSource = choices.ToArray(), SelectedItemBinding = GridBinding(property) });
        }

        private void AddCheck(string caption, string property, double width)
        {
            var factory = new FrameworkElementFactory(typeof(CheckBox));
            factory.SetValue(FrameworkElement.StyleProperty, CheckStyle);
            factory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            factory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            var binding = GridBinding(property);
            binding.UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged;
            factory.SetBinding(ToggleButton.IsCheckedProperty, binding);
            _grid.Columns.Add(new DataGridTemplateColumn { Header = caption, SortMemberPath = property,
                Width = width, IsReadOnly = true, CanUserSort = false, CellTemplate = new DataTemplate { VisualTree = factory } });
        }
    }
}
