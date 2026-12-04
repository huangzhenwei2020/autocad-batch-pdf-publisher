using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using static BatchPdfPublisher.Views.ExternalCadLibraryWindow;
using Visibility = System.Windows.Visibility;

namespace BatchPdfPublisher.Views
{
    internal sealed class ExternalCadInsertControls : StackPanel
    {
        private sealed class LayerChoice
        {
            internal ObjectId Id;
            internal bool Current;
            public string Name { get; set; }
            internal string Key => Current ? "current" : Id.IsNull ? "original" : "name:" + Name;
        }

        private readonly CheckBox _group = new CheckBox { Content = "散图元组块",
            ToolTip = "勾选时将散图元包成块，已有块按原结构插入。未勾选时，限制变换的代理对象可按 DWG 保存的图形转为散图元。" };
        private readonly ComboBox _layer = new ComboBox { DisplayMemberPath = nameof(LayerChoice.Name) };
        private string _layerKey;

        internal ExternalCadInsertControls(Database db, ExternalCadLibraryPreferences.InsertState defaults = null)
        {
            var layers = new List<LayerChoice> { new LayerChoice { Name = "保留原图层" }, new LayerChoice { Name = "当前图层", Current = true } };
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                layers.AddRange(table.Cast<ObjectId>().Select(id => (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead))
                    .Where(ExternalCadSheet.CanInsertOnLayer).OrderBy(layer => layer.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(layer => new LayerChoice { Id = layer.ObjectId, Name = layer.Name }));
            }
            _layer.ItemsSource = layers;
            _layerKey = defaults?.Layer ?? "original";
            _layer.SelectedItem = layers.FirstOrDefault(layer => StringComparer.OrdinalIgnoreCase.Equals(layer.Key, _layerKey)) ?? layers[0];
            _layer.SelectionChanged += (sender, args) => { if (_layer.SelectedItem is LayerChoice selected) _layerKey = selected.Key; };
            _group.IsChecked = defaults?.Group ?? false;
            Children.Add(Field("插入图层", _layer));
            Children.Add(_group);
        }

        internal void SetCanGroup(bool canGroup) => _group.IsEnabled = canGroup;

        internal void Snapshot(ExternalCadLibraryPreferences.InsertState state)
        {
            state.Layer = _layerKey;
            state.Group = _group.IsChecked == true;
        }

        internal void ApplyTo(ExternalCadSheet sheet)
        {
            var layer = (LayerChoice)_layer.SelectedItem;
            sheet.InsertionLayer = layer.Id;
            sheet.UseCurrentLayer = layer.Current;
            sheet.GroupLooseGeometry = _group.IsChecked == true;
        }
    }

    internal sealed class ExternalCadCaptureWindow
    {
        private readonly Window _window;
        private Action _pendingPick;

        internal ExternalCadCaptureWindow(string root, ExternalCadAsset asset, string name,
            List<string> categories, int count, Func<Point3d?> pick, Func<string> pickName,
            Action<string, string> save)
        {
            _window = BppDialog.Create("收录图形", 920, 560);
            _window.MinWidth = 680;
            _window.MinHeight = 430;
            var form = new ExternalCadCaptureForm();
            _window.Content = form;
            form.ObjectCount.Text = "已选 " + count + " 个对象";
            var preview = new ExternalCadView { ShowOrigin = true };
            form.PreviewArea.Content = preview;
            void Render()
            {
                preview.Parts = ExternalCadPreview.Asset(asset, asset.Base, 0, 0, 1).Where(p => p.Kind != DetailPreviewPrimitiveKind.Box).ToList();
                preview.InvalidateVisual();
            }
            var title = form.TitleField;
            var folder = form.CategoryField;
            var location = form.LocationText;
            title.Text = name;
            folder.ItemsSource = categories;
            var saveRoot = root;
            void ShowLocation()
            {
                var category = folder.Text.Trim();
                location.Text = category.Length == 0 ? saveRoot : saveRoot.TrimEnd('\\', '/') + "\\" + category;
                var filename = title.Text.Trim();
                form.TargetFile.Text = filename.Length == 0 ? "输入名称后即可保存 DWG" : "保存为 " + filename + ExternalCadLibrary.Suffix;
                form.TargetFile.ToolTip = filename.Length == 0 ? null
                    : location.Text.TrimEnd('\\', '/') + "\\" + filename + ExternalCadLibrary.Suffix;
            }
            ShowLocation();
            title.TextChanged += (s, e) => ShowLocation();
            folder.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((s, e) => ShowLocation()));
            folder.SelectionChanged += (s, e) => _window.Dispatcher.BeginInvoke(new Action(ShowLocation));

            void ReportStatus(string message)
            {
                form.StatusText.Text = message;
                form.StatusText.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            ReportStatus("");
            void RequestPick(Action action)
            {
                _pendingPick = () =>
                {
                    try { action(); }
                    catch (Exception ex) { ReportStatus(ex.Message); }
                };
                _window.Hide();
            }
            form.SaveButton.Click += (s, e) =>
            {
                try { save(title.Text, ExternalCadLibrary.CaptureFolder(saveRoot, folder.Text)); _window.DialogResult = true; }
                catch (Exception ex) { ReportStatus(ex.Message); }
            };
            form.PickNameButton.Click += (s, e) => RequestPick(() =>
            {
                var selectedName = pickName();
                if (selectedName == null) ReportStatus("已取消拾取图名。");
                else if (selectedName.Length == 0) ReportStatus("未读到可用文字。请点选其他文字，或直接填写名称。");
                else
                {
                    title.Text = selectedName;
                    ReportStatus(title.Text.Length > title.MaxLength ? "图名超过 80 个字符，请精简后保存。" : "");
                }
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (!_window.IsVisible) return;
                    title.Focus();
                    title.CaretIndex = title.Text.Length;
                }));
            });
            form.ChooseFolderButton.Click += (s, e) =>
            {
                var path = BppDialog.ChooseFolder(_window, Directory.Exists(location.Text) ? location.Text : saveRoot);
                if (path == null) return;
                saveRoot = path;
                folder.ItemsSource = ExternalCadFolders.Contains(root, path)
                    ? categories.Where(value => ExternalCadFolders.Contains(path, Path.Combine(root, value)))
                        .Select(value => ExternalCadFolders.Relative(path, Path.Combine(root, value))).ToList()
                    : null;
                folder.Text = "";
                ShowLocation();
            };
            form.PickBaseButton.Click += (s, e) => RequestPick(() =>
            {
                var point = pick();
                if (!point.HasValue) return;
                asset.Base = point.Value;
                Render();
                ReportStatus("");
            });
            Render();
            _window.Loaded += (s, e) => { title.Focus(); title.SelectAll(); };
        }
        internal bool Show(Window owner)
        {
            var result = BppDialog.Show(_window, owner);
            while (_pendingPick != null)
            {
                var pick = _pendingPick;
                _pendingPick = null;
                // Hide ends the child's WPF modal loop before the CAD-owned window yields focus.
                pick();
                result = _window.ShowDialog();
            }
            return result == true;
        }
    }

    internal sealed partial class ExternalCadCaptureForm : UserControl
    {
        internal ExternalCadCaptureForm() => InitializeComponent();
    }

    internal sealed partial class ExternalCadBatchWindow
    {
        private readonly Document _document;
        private readonly Window _window;
        private readonly FrameProjectTitlePanel _projectInfo;
        private readonly List<ExternalCadAsset> _assets;
        private readonly List<FrameDefinition> _frames;
        private readonly ListBox _items = new ListBox { AllowDrop = true };
        private readonly ExternalCadView _preview = new ExternalCadView();
        private readonly CheckBox _include = new CheckBox { Content = "插入图框" };
        private readonly ComboBox _source = new ComboBox { ItemsSource = new[] { "全部图框", "公司图框", "项目图框" }, SelectedIndex = 0 };
        private readonly ComboBox _frame = new ComboBox { DisplayMemberPath = "SelectionName" };
        private readonly TextBox _scale = new TextBox { Text = "1:25" };
        private readonly TextBox _gap = new TextBox { Text = "10" };
        private readonly TextBox _frameInset = new TextBox
        {
            Text = ExternalCadSheet.DefaultFrameInset.ToString(CultureInfo.CurrentCulture),
            ToolTip = "在已登记的排版范围内向四边额外留白，按纸面毫米计算；填 0 不额外留白。"
        };
        private readonly CheckBox _paginate = new CheckBox { Content = "超出时自动分页", IsChecked = true };
        private readonly CheckBox _title = new CheckBox { Content = "图名与比例", ToolTip = "沿用可用的原生天正图名。新增图名使用 AutoCAD 可编辑文字，无需天正。" };
        private readonly CheckBox _number = new CheckBox { Content = "图名编号" };
        private readonly ExternalCadInsertControls _insertion;
        private readonly TextBox _start = new TextBox { Text = "1" };
        private readonly TextBlock _label = Label("");
        private readonly TextBlock _pageText = Label("");
        private readonly TextBlock _previewIssue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#FFE0A3") };
        private Border _previewNotice;
        private Button _fitScale;
        private string _previewError;
        private ExternalCadSheet _previewPlan;
        private Button _place, _previous, _next;
        private int _page;
        private Point _dragOrigin;
        private int _dragIndex = -1;
        private FrameDefinition _lastFrame;
        private List<DetailPreviewPrimitive> _unscaledFrame = new List<DetailPreviewPrimitive>();
        private readonly DispatcherTimer _layoutTimer;
        private ExternalCadAsset _showAsset;
        internal ExternalCadSheet Plan { get; private set; }
        internal List<DetailPreviewPrimitive> FramePreview { get; private set; } = new List<DetailPreviewPrimitive>();

        internal ExternalCadBatchWindow(Document document, IEnumerable<ExternalCadAsset> assets, bool title, bool number, string scale,
            ExternalCadInsertControls defaults, ExternalCadLibraryPreferences preferences)
        {
            _document = document;
            _preferences = preferences;
            _projectInfo = new FrameProjectTitlePanel(document);
            var insert = new ExternalCadLibraryPreferences.InsertState();
            defaults.Snapshot(insert);
            _insertion = new ExternalCadInsertControls(document.Database, preferences.Batch ?? insert);
            _assets = assets.ToList();
            var order = preferences.Batch?.Order;
            if (order != null && new HashSet<string>(order, StringComparer.OrdinalIgnoreCase).SetEquals(_assets.Select(asset => asset.Path)))
                _assets = ExternalCadLibraryPreferences.ApplyOrder(_assets, order, asset => asset.Path);
            _frames = new PublishPlanStore().LoadInsertionFrames().Where(frame => frame != null).ToList();
            _title.IsChecked = title; _number.IsChecked = number; _include.IsChecked = _frames.Count > 0;
            _window = BppDialog.Create("批量插入与排版", 1250, 770);
            _window.MinWidth = 820;
            _window.MinHeight = 520;
            var form = new ExternalCadLibraryForm("批量插入与排版");
            form.LeftColumn.Width = new GridLength(215);
            form.RightColumn.Width = new GridLength(310);
            _window.Content = form;
            var footer = new DockPanel();
            _place = MakeButton("在 CAD 中放置", () =>
            {
                if (Plan == null) return;
                try
                {
                    Plan.ProjectTitle = _projectInfo.Capture();
                    _insertion.ApplyTo(Plan);
                    _projectInfo.RememberScope();
                    _window.DialogResult = true;
                }
                catch (Exception error) { _label.Text = error.Message; }
            }, Dock.Right, true, "Publish");
            footer.Children.Add(_place);
            footer.Children.Add(Docked(new Button { Content = "返回图库", IsCancel = true }, Dock.Right));
            _label.TextWrapping = TextWrapping.Wrap;
            _label.Foreground = Brush("#A9BCCC");
            footer.Children.Add(_label);
            form.Footer.Content = footer;

            var left = new DockPanel();
            var orderHeader = new StackPanel { Margin = new Thickness(12, 12, 12, 8) };
            orderHeader.Children.Add(SectionHeading("插入顺序"));
            var orderHint = MutedText(_assets.Count + " 个对象 · 拖动排序");
            orderHint.Margin = new Thickness(0, 4, 0, 0);
            orderHeader.Children.Add(orderHint);
            left.Children.Add(Docked(orderHeader, Dock.Top));
            var sort = new StackPanel { Orientation = Orientation.Horizontal };
            sort.Children.Add(MakeButton("上移", () => Move(_items.SelectedIndex, _items.SelectedIndex - 1), icon: "Up"));
            sort.Children.Add(MakeButton("下移", () => Move(_items.SelectedIndex, _items.SelectedIndex + 1), icon: "Down"));
            left.Children.Add(Docked(PaneFooter(sort), Dock.Bottom));
            _items.Margin = new Thickness(8, 0, 8, 8);
            _items.BorderThickness = new Thickness(0);
            ScrollViewer.SetHorizontalScrollBarVisibility(_items, ScrollBarVisibility.Disabled);
            left.Children.Add(_items);
            form.LeftPane.Content = left;
            HookDrag();

            var center = new DockPanel();
            var previewHeader = new DockPanel { Margin = new Thickness(12, 12, 12, 10) };
            previewHeader.Children.Add(MakeButton("适合图框", () => _preview.ResetView(), Dock.Right));
            var previewTitle = new StackPanel();
            previewTitle.Children.Add(SectionHeading("排版预览"));
            previewTitle.Children.Add(MutedText("滚轮缩放 · 中键平移 · 拖动排序，悬停翻页可跨页"));
            previewHeader.Children.Add(previewTitle);
            center.Children.Add(Docked(previewHeader, Dock.Top));
            var notice = new DockPanel();
            _fitScale = MakeButton("", () =>
            {
                if (_previewPlan?.RequiredScale is int suggested) _scale.Text = "1:" + suggested;
            }, Dock.Right);
            _fitScale.ToolTip = "使用当前图框、留白和标注下可容纳每个图形的最小比例分母";
            notice.Children.Add(_fitScale);
            notice.Children.Add(_previewIssue);
            _previewNotice = new Border { Child = notice, Margin = new Thickness(10, 0, 10, 8),
                Padding = new Thickness(9, 6, 9, 6), Background = Brush("#392C1D"), CornerRadius = new CornerRadius(4),
                Visibility = Visibility.Collapsed };
            center.Children.Add(Docked(_previewNotice, Dock.Top));
            var nav = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            nav.Children.Add(_previous = MakeButton("上一张", () => { _page--; PreviewPage(); }));
            _pageText.Margin = new Thickness(8, 0, 8, 0);
            nav.Children.Add(_pageText);
            nav.Children.Add(_next = MakeButton("下一张", () => { _page++; PreviewPage(); }));
            center.Children.Add(Docked(PaneFooter(nav), Dock.Bottom));
            _projectInfo.Margin = new Thickness(10, 0, 10, 6);
            center.Children.Add(Docked(_projectInfo, Dock.Bottom));
            center.Children.Add(new Border { Margin = new Thickness(10, 0, 10, 10), BorderBrush = Brush("#2D4558"),
                BorderThickness = new Thickness(1), Child = PreviewSurface() });
            form.CenterPane.Content = center;

            var right = new StackPanel { Margin = new Thickness(13, 12, 13, 13) };
            right.Children.Add(SectionHeading("图框与排版"));
            right.Children.Add(_include);
            right.Children.Add(Field("图框来源", _source));
            right.Children.Add(Field("登记图框", _frame));
            right.Children.Add(Field("打印比例", _scale));
            right.Children.Add(Field("对象间距 mm", _gap));
            right.Children.Add(Field("边框留白 mm", _frameInset));
            right.Children.Add(_paginate);
            right.Children.Add(SectionDivider("图块与图层"));
            right.Children.Add(_insertion);
            right.Children.Add(SectionDivider("随图标注"));
            var annotation = new WrapPanel();
            annotation.Children.Add(_title);
            annotation.Children.Add(_number);
            right.Children.Add(annotation);
            right.Children.Add(Field("起始编号", _start));
            form.RightPane.Content = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

            _layoutTimer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher);
            _layoutTimer.Tick += (s, e) => Recompute();
            _window.Closed += (s, e) => _layoutTimer.Stop();
            RestoreBatchPreferences(scale);
            _source.SelectionChanged += (s, e) => FramesChanged();
            _frame.SelectionChanged += (s, e) => QueueLayout();
            foreach (var box in new[] { _include, _paginate, _title, _number })
            { box.Checked += (s, e) => QueueLayout(); box.Unchecked += (s, e) => QueueLayout(); }
            foreach (var field in new[] { _scale, _gap, _frameInset, _start }) field.TextChanged += (s, e) => QueueLayout();
            _items.ItemsSource = _assets.Select(asset => "⋮⋮  " + asset.Name).ToList();
            FramesChanged(preferences.Batch?.Frame);
        }

        internal bool Show(Window owner) => BppDialog.Show(_window, owner) == true;

        private void FramesChanged(string restore = null)
        {
            var frames = _frames.Where(frame => _source.SelectedIndex == 0
                || frame.IsCompanyFrame == (_source.SelectedIndex == 1)).ToList();
            _frame.ItemsSource = frames;
            _frame.SelectedIndex = string.IsNullOrEmpty(restore) ? (frames.Count == 0 ? -1 : 0)
                : frames.FindIndex(frame => StringComparer.OrdinalIgnoreCase.Equals(FrameKey(frame), restore));
            QueueLayout();
        }

        private void QueueLayout()
        {
            _source.IsEnabled = _frame.IsEnabled = _paginate.IsEnabled = _frameInset.IsEnabled = _include.IsChecked == true;
            _start.IsEnabled = _number.IsChecked == true;
            _place.IsEnabled = false;
            _label.Text = "正在更新排版预览…";
            _layoutTimer.Stop();
            _layoutTimer.Interval = TimeSpan.FromMilliseconds(140);
            _layoutTimer.Start();
        }

        private void Recompute()
        {
            _layoutTimer.Stop();
            Plan = null;
            _previewError = null;
            try
            {
                if (!TryScale(_scale.Text, out var scale)) throw new InvalidOperationException("请输入有效打印比例。");
                if (!TryDistance(_gap.Text, out var gap) || gap > 1000)
                    throw new InvalidOperationException("对象间距应为 0～1000 mm。");
                var start = 1;
                if (_start.IsEnabled && (!int.TryParse(_start.Text, out start) || start < 1 || start > 9999999))
                    throw new InvalidOperationException("请输入 1～9999999 的起始编号。");
                var frame = _include.IsChecked == true ? _frame.SelectedItem as FrameDefinition
                    ?? throw new InvalidOperationException("请选择登记图框。") : null;
                _projectInfo.SetFrame(frame);
                var frameInset = 0d;
                if (frame != null && !TryDistance(_frameInset.Text, out frameInset))
                    throw new InvalidOperationException("排版边框留白须为大于或等于 0 的数值。");
                var missing = _assets.FirstOrDefault(asset => asset.Preview == null);
                if (missing != null)
                {
                    _label.Text = "正在读取预览 · " + missing.Name;
                    ExternalCadLibrary.LoadPreview(missing);
                    _layoutTimer.Interval = TimeSpan.FromMilliseconds(35);
                    _layoutTimer.Start();
                    return;
                }
                var plan = ExternalCadSheet.ArrangePreview(_assets, frame, scale, gap, _paginate.IsChecked == true, _title.IsChecked == true,
                    _number.IsChecked == true, start, frameInset);
                if (frame != _lastFrame)
                {
                    _unscaledFrame = ExternalCadPreview.Frame(_document, frame, 1);
                    _lastFrame = frame;
                }
                FramePreview = _unscaledFrame.Select(part => ExternalCadPreview.Transform(part,
                    point => new Point2d(point.X * scale, point.Y * scale))).ToList();
                var firstOverflow = plan.Slots.FirstOrDefault(slot => slot.OverflowsFrame);
                var alreadyShowingOverflow = _previewPlan?.Slots.Any(slot => slot.OverflowsFrame) == true;
                _previewPlan = plan;
                if (firstOverflow == null && !plan.RequiresPagination) Plan = plan;
                _insertion.SetCanGroup(_assets.Any(asset => asset.LooseCount > 0));
                if (_showAsset != null)
                {
                    _page = plan.Slots[_assets.IndexOf(_showAsset)].Page;
                    _showAsset = null;
                }
                else if (firstOverflow != null && !alreadyShowingOverflow) _page = firstOverflow.Page;
                _label.Text = plan.Slots.Count + " 个对象" + (frame == null ? " · 不插入图框" : " · " + plan.PageCount + " 张图框")
                    + (Plan == null ? " · 请先处理预览提示" : "");
            }
            catch (Exception ex) { _previewPlan = null; _previewError = ex.Message; _label.Text = ex.Message; }
            var selected = _items.SelectedIndex;
            UpdateItemRows(_assets.Select((asset, index) =>
            {
                var slot = _previewPlan?.Slots[index];
                return "⋮⋮  " + (slot == null ? "" : "第" + (slot.Page + 1) + "张  ") + (slot?.Number == null ? "" : slot.Number + "  ")
                    + asset.Name + (slot?.OverflowsFrame == true ? "（超出）" : "");
            }).ToList(), selected);
            _place.IsEnabled = Plan != null;
            PreviewPage();
        }

        private static bool TryDistance(string text, out double value) =>
            (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            && value >= 0 && !double.IsInfinity(value);

        private void PreviewPage()
        {
            var plan = _previewPlan;
            var count = plan?.PageCount ?? 0;
            _page = Math.Max(0, Math.Min(_page, count - 1));
            if (_previewPage != _page)
            {
                _previewPage = _page;
                _preview.ResetView();
            }
            _previous.IsEnabled = _page > 0;
            _next.IsEnabled = _page + 1 < count;
            _pageText.Text = count == 0 ? "无可用预览" : "第 " + (_page + 1) + " 张 / 共 " + count + " 张";
            _preview.Parts = plan == null ? null : ExternalCadPreview.Page(plan, _page, FramePreview).ToList();
            _preview.Extent = plan == null ? Rect.Empty : new Rect(0, 0, plan.PageWidth, plan.PageHeight);
            _preview.Range = plan?.Frame == null ? Rect.Empty : new Rect(plan.Left, plan.Bottom, plan.Right - plan.Left, plan.Top - plan.Bottom);
            _preview.InvalidateVisual();
            _slotOverlay.InvalidateVisual();

            var firstOverflow = plan?.Slots.FirstOrDefault(slot => slot.OverflowsFrame);
            var currentOverflow = plan?.Slots.FirstOrDefault(slot => slot.OverflowsFrame && slot.Page == _page);
            var message = _previewError;
            if (currentOverflow != null)
                message = "「" + currentOverflow.Asset.Name + "」超出图框的排版范围，红框显示它的占位。";
            else if (firstOverflow != null)
                message = "第 " + (firstOverflow.Page + 1) + " 张起有对象超出排版范围。";
            if (firstOverflow != null && !plan.RequiredScale.HasValue)
                message += " 请减小留白或换用更大的图框。";
            if (plan?.RequiresPagination == true)
                message = (message + " 请开启「超出时自动分页」后放置。").TrimStart();
            _previewIssue.Text = message ?? "";
            _previewNotice.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            _fitScale.Visibility = plan?.RequiredScale.HasValue == true ? Visibility.Visible : Visibility.Collapsed;
            _fitScale.Content = plan?.RequiredScale is int suggested ? "设为 1:" + suggested : "";
        }

        private void Move(int from, int to)
        {
            if (from < 0 || to < 0 || from >= _assets.Count || to >= _assets.Count || from == to) return;
            var asset = _assets[from];
            if (ExternalCadLibraryPreferences.MoveRelative(_assets, asset, _assets[to], from < to) < 0) return;
            _orderChanged = true;
            var display = _items.ItemsSource.Cast<string>().ToList();
            var entry = display[from];
            display.RemoveAt(from);
            display.Insert(to, entry);
            UpdateItemRows(display, to);
            _items.ScrollIntoView(_items.SelectedItem);
            _showAsset = asset;
            QueueLayout();
        }

        private void HookDrag()
        {
            int Hit(object origin)
            {
                var container = ItemsControl.ContainerFromElement(_items, origin as DependencyObject);
                return container == null ? -1 : _items.ItemContainerGenerator.IndexFromContainer(container);
            }
            _items.PreviewMouseLeftButtonDown += (s, e) => { _dragIndex = Hit(e.OriginalSource); _dragOrigin = e.GetPosition(_items); };
            _items.MouseMove += (s, e) =>
            {
                if (_dragIndex < 0 || e.LeftButton != MouseButtonState.Pressed
                    || (e.GetPosition(_items) - _dragOrigin).Length < SystemParameters.MinimumVerticalDragDistance) return;
                var index = _dragIndex;
                _dragIndex = -1;
                DragDrop.DoDragDrop(_items, new DataObject(PreviewDragFormat, _assets[index]), DragDropEffects.Move);
            };
            _items.DragOver += (s, e) =>
            {
                e.Effects = DraggedAsset(e.Data) != null && Hit(e.OriginalSource) >= 0 ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            };
            _items.Drop += (s, e) =>
            {
                var asset = DraggedAsset(e.Data);
                if (asset != null) Move(_assets.IndexOf(asset), Hit(e.OriginalSource));
                e.Handled = true;
            };
        }
    }

    internal sealed class ExternalCadView : FrameworkElement
    {
        private const int ThumbnailWidth = 560, ThumbnailHeight = 348;
        // A card usually displays the cached bitmap at about half its raster size.
        private const double MinimumThumbnailTextHeight = 8;
        private const double MinimumPreviewTextHeight = 2.5;
        private static readonly Brush Canvas = Brush("#0D1922");
        private static readonly Brush Ink = Brush("#D0E2ED");
        private static readonly Pen Stroke = FrozenPen(Ink, 1);
        private static readonly Pen ThumbnailStroke = FrozenPen(Ink, 2.5);
        private static readonly Pen TinyTextStroke = FrozenPen(Brush("#435B6C"), 1);
        private static readonly Pen Guide = FrozenPen(Brush("#34B9E8"), 1, DashStyles.Dash);
        private static readonly Typeface Face = new Typeface("Microsoft YaHei UI");
        internal List<DetailPreviewPrimitive> Parts;
        internal BitmapSource Thumbnail;
        internal Rect Extent = Rect.Empty, Range = Rect.Empty;
        internal bool ShowOrigin;
        internal Point? SelectedOrigin, ReferenceOrigin;
        internal string Error;
        private Matrix? _previewTransform;
        private double _zoom = 1;
        private Vector _pan;
        internal event Action ProjectionChanged;

        static ExternalCadView() { Canvas.Freeze(); }

        protected override void OnRender(DrawingContext context)
        {
            var size = new Rect(RenderSize);
            _previewTransform = null;
            context.DrawRectangle(Canvas, null, size);
            if (Thumbnail != null)
            {
                var scale = Math.Min(size.Width / Thumbnail.PixelWidth, size.Height / Thumbnail.PixelHeight);
                var width = Thumbnail.PixelWidth * scale;
                var height = Thumbnail.PixelHeight * scale;
                context.DrawImage(Thumbnail, new Rect((size.Width - width) / 2, (size.Height - height) / 2, width, height));
                return;
            }
            _previewTransform = DrawPreview(context, size, Parts, Extent, Range, ShowOrigin, Error,
                VisualTreeHelper.GetDpi(this).PixelsPerDip, origin: SelectedOrigin, reference: ReferenceOrigin, zoom: _zoom, pan: _pan);
            ProjectionChanged?.Invoke();
        }

        internal bool TryPickPoint(Point screen, out Point point)
        {
            point = default;
            if (!(_previewTransform is Matrix inverse) || !inverse.HasInverse || !new Rect(RenderSize).Contains(screen)) return false;
            inverse.Invert();
            point = inverse.Transform(screen);
            return IsFinite(point);
        }

        internal bool TryProject(Rect drawingBounds, out Rect bounds)
        {
            if (!TryProjectUnclipped(drawingBounds, out bounds)) return false;
            bounds.Intersect(new Rect(RenderSize));
            return !bounds.IsEmpty;
        }

        internal bool TryProjectUnclipped(Rect drawingBounds, out Rect bounds)
        {
            bounds = Rect.Empty;
            if (!(_previewTransform is Matrix transform) || drawingBounds.IsEmpty) return false;
            bounds = new Rect(transform.Transform(drawingBounds.TopLeft), transform.Transform(drawingBounds.BottomRight));
            return HasFiniteBounds(bounds);
        }

        internal bool ZoomAt(Point position, int delta)
        {
            if (!_previewTransform.HasValue || delta == 0) return false;
            var next = Math.Max(.25, Math.Min(24, _zoom * Math.Pow(1.2, delta / 120.0)));
            if (next == _zoom) return true;
            var fromCenter = position - new Point(RenderSize.Width / 2, RenderSize.Height / 2);
            // Keep the drawing point under the wheel stationary in screen coordinates.
            _pan = fromCenter + (_pan - fromCenter) * (next / _zoom);
            _zoom = next;
            InvalidateVisual();
            return true;
        }

        internal void PanBy(Vector difference)
        {
            if (!_previewTransform.HasValue) return;
            _pan += difference;
            InvalidateVisual();
        }

        internal void ResetView()
        {
            if (_zoom == 1 && _pan == default(Vector)) return;
            _zoom = 1;
            _pan = default;
            InvalidateVisual();
        }

        internal static BitmapSource CreateThumbnail(List<DetailPreviewPrimitive> parts)
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                DrawPreview(context, new Rect(0, 0, ThumbnailWidth, ThumbnailHeight), parts, Rect.Empty, Rect.Empty, false, null, 1,
                    ThumbnailStroke, MinimumThumbnailTextHeight);
            var bitmap = new RenderTargetBitmap(ThumbnailWidth, ThumbnailHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        internal static Task<BitmapSource> CreateThumbnailAsync(List<DetailPreviewPrimitive> parts)
        {
            var result = new TaskCompletionSource<BitmapSource>();
            var thread = new Thread(() =>
            {
                try { result.SetResult(CreateThumbnail(parts)); }
                catch (Exception error) { result.SetException(error); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return result.Task;
        }

        private static Matrix? DrawPreview(DrawingContext context, Rect size, List<DetailPreviewPrimitive> parts, Rect extent,
            Rect range, bool showOrigin, string error, double pixelsPerDip, Pen defaultStroke = null,
            double minimumTextHeight = MinimumPreviewTextHeight, Point? origin = null, Point? reference = null,
            double zoom = 1, Vector pan = default)
        {
            defaultStroke = defaultStroke ?? Stroke;
            var strokeWidth = defaultStroke.Thickness;
            if (!string.IsNullOrWhiteSpace(error)) DrawText(context, error, new Point(10, 10), 12, pixelsPerDip);
            if (parts == null || (parts.Count == 0 && extent.IsEmpty) || size.Width < 30 || size.Height < 30) return null;
            var bounds = HasFiniteBounds(extent) ? extent : Rect.Empty;
            var drawable = new List<DetailPreviewPrimitive>(parts.Count);
            foreach (var part in parts)
                if (TryInclude(part, ref bounds)) drawable.Add(part);
            if (bounds.IsEmpty)
            {
                if (string.IsNullOrWhiteSpace(error)) DrawText(context, "无可预览图元", new Point(10, 10), 12, pixelsPerDip);
                return null;
            }
            var marker = origin ?? new Point();
            if (showOrigin) bounds.Union(reference ?? marker);
            if (!HasFiniteBounds(bounds)) return null;
            var scale = zoom * Math.Min((size.Width - 24) / Math.Max(1e-6, bounds.Width), (size.Height - 24) / Math.Max(1e-6, bounds.Height));
            if (!IsFinite(scale) || scale <= 0) return null;
            var transform = new Matrix(scale, 0, 0, -scale, size.Width / 2 + pan.X - (bounds.Left + bounds.Width / 2) * scale,
                size.Height / 2 + pan.Y + (bounds.Top + bounds.Height / 2) * scale);
            Point ToScreen(double x, double y) => transform.Transform(new Point(x, y));
            context.PushClip(new RectangleGeometry(size));
            var pens = new Dictionary<int, Pen>();
            var isThumbnail = ReferenceEquals(defaultStroke, ThumbnailStroke);
            TinyTextPixels tinyText = null;
            var rasterLines = isThumbnail ? new Dictionary<(int, int, int, int), Pen>() : null;
            StreamGeometry strokes = null;
            StreamGeometryContext strokeWriter = null;
            Pen strokePen = null;
            void FlushLines()
            {
                if (strokeWriter == null) return;
                ((IDisposable)strokeWriter).Dispose();
                strokeWriter = null;
                strokes.Freeze();
                context.DrawGeometry(null, strokePen, strokes);
            }
            foreach (var part in drawable)
            {
                var a = ToScreen(part.X1, part.Y1);
                var b = ToScreen(part.X2, part.Y2);
                if (!IsFinite(a) || !IsFinite(b)) continue;
                if (part.Kind == DetailPreviewPrimitiveKind.Text && Math.Abs(b.Y - a.Y) < minimumTextHeight)
                {
                    if (isThumbnail)
                    {
                        if (tinyText == null) tinyText = new TinyTextPixels(size);
                        tinyText.Add(new Rect(a, b));
                    }
                    continue;
                }
                var pen = defaultStroke;
                if (part.Rgb.HasValue && !pens.TryGetValue(part.Rgb.Value, out pen))
                {
                    var rgb = part.Rgb.Value;
                    var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                    pen = new Pen(brush, strokeWidth);
                    pen.Freeze();
                    pens.Add(rgb, pen);
                }
                if (part.Kind == DetailPreviewPrimitiveKind.Line)
                {
                    if (rasterLines != null)
                    {
                        // Keep the original coordinates for drawing. The half-pixel key is only for duplicate detection.
                        var ax = (int)Math.Round(a.X * 2);
                        var ay = (int)Math.Round(a.Y * 2);
                        var bx = (int)Math.Round(b.X * 2);
                        var by = (int)Math.Round(b.Y * 2);
                        var key = ax < bx || (ax == bx && ay <= by) ? (ax, ay, bx, by) : (bx, by, ax, ay);
                        if (rasterLines.TryGetValue(key, out var previous) && previous == pen) continue;
                        rasterLines[key] = pen;
                    }
                    if (strokeWriter == null || strokePen != pen)
                    {
                        FlushLines();
                        strokes = new StreamGeometry();
                        strokeWriter = strokes.Open();
                        strokePen = pen;
                    }
                    strokeWriter.BeginFigure(a, false, false);
                    strokeWriter.LineTo(b, true, false);
                    continue;
                }
                FlushLines();
                if (part.Kind == DetailPreviewPrimitiveKind.Fill)
                {
                    var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
                    using (var shape = geometry.Open())
                        foreach (var loop in part.FillLoops)
                        {
                            shape.BeginFigure(ToScreen(loop[0].X, loop[0].Y), true, true);
                            for (var index = 1; index < loop.Length; index++)
                                shape.LineTo(ToScreen(loop[index].X, loop[index].Y), true, false);
                        }
                    context.PushOpacity(part.FillOpacity);
                    context.DrawGeometry(pen.Brush, null, geometry);
                    context.Pop();
                }
                else if (part.Kind == DetailPreviewPrimitiveKind.Ellipse) context.DrawEllipse(null, pen, a + (b - a) / 2, Math.Abs(b.X - a.X) / 2, Math.Abs(b.Y - a.Y) / 2);
                else if (part.Kind == DetailPreviewPrimitiveKind.Text)
                    DrawDrawingText(context, part.Text, new Rect(a, b), minimumTextHeight, pixelsPerDip, pen.Brush);
            }
            FlushLines();
            tinyText?.Draw(context);
            if (HasFiniteBounds(range))
            {
                var a = ToScreen(range.Left, range.Top);
                var b = ToScreen(range.Right, range.Bottom);
                if (IsFinite(a) && IsFinite(b)) context.DrawRectangle(null, Guide, new Rect(a, b));
            }
            if (showOrigin)
            {
                var p = ToScreen(marker.X, marker.Y);
                if (IsFinite(p))
                {
                    context.DrawLine(Guide, p - new Vector(8, 0), p + new Vector(8, 0));
                    context.DrawLine(Guide, p - new Vector(0, 8), p + new Vector(0, 8));
                }
            }
            context.Pop();
            return transform;
        }

        private static bool TryInclude(DetailPreviewPrimitive part, ref Rect bounds)
        {
            if (part == null || !IsFinite(part.X1) || !IsFinite(part.Y1) || !IsFinite(part.X2) || !IsFinite(part.Y2))
                return false;
            var candidate = bounds;
            candidate.Union(new Point(part.X1, part.Y1));
            candidate.Union(new Point(part.X2, part.Y2));
            if (part.Kind == DetailPreviewPrimitiveKind.Fill)
            {
                if (part.FillLoops == null || part.FillLoops.Length == 0 || !IsFinite(part.FillOpacity)
                    || part.FillOpacity < 0 || part.FillOpacity > 1) return false;
                foreach (var loop in part.FillLoops)
                {
                    if (loop == null || loop.Length < 3) return false;
                    foreach (var point in loop)
                    {
                        if (!IsFinite(point.X) || !IsFinite(point.Y)) return false;
                        candidate.Union(new Point(point.X, point.Y));
                    }
                }
            }
            if (!HasFiniteBounds(candidate)) return false;
            bounds = candidate;
            return true;
        }

        private static bool IsFinite(double number) => !double.IsNaN(number) && !double.IsInfinity(number);
        private static bool IsFinite(Point point) => IsFinite(point.X) && IsFinite(point.Y);
        private static bool HasFiniteBounds(Rect bounds) => !bounds.IsEmpty
            && IsFinite(bounds.Left) && IsFinite(bounds.Top) && IsFinite(bounds.Width) && IsFinite(bounds.Height)
            && IsFinite(bounds.Right) && IsFinite(bounds.Bottom);

        private static void DrawText(DrawingContext context, string text, Point point, double size, double pixelsPerDip, Brush ink = null)
        {
            if (string.IsNullOrWhiteSpace(text) || !IsFinite(point) || !IsFinite(size) || size <= 0) return;
            context.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight, Face, size, ink ?? Ink,
                pixelsPerDip), point);
        }

        private static void DrawDrawingText(DrawingContext context, string text, Rect bounds, double minimumHeight,
            double pixelsPerDip, Brush ink)
        {
            if (string.IsNullOrWhiteSpace(text) || bounds.Width <= 0) return;
            const double fontSize = 12;
            var label = new FormattedText(text, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
                Face, fontSize, ink, pixelsPerDip);
            var scale = Math.Min(bounds.Width / Math.Max(1, label.WidthIncludingTrailingWhitespace), bounds.Height / Math.Max(1, label.Height));
            if (fontSize * scale < minimumHeight * .8) return;
            context.PushTransform(new MatrixTransform(scale, 0, 0, scale, bounds.X, bounds.Y));
            context.DrawText(label, new Point());
            context.Pop();
        }

        private static Pen FrozenPen(Brush ink, double thickness, DashStyle dashes = null)
        {
            var pen = new Pen(ink, thickness);
            if (dashes != null) pen.DashStyle = dashes;
            pen.Freeze();
            return pen;
        }

        private sealed class TinyTextPixels
        {
            private const int Step = 3;
            private readonly bool[,] _rows;

            internal TinyTextPixels(Rect size) { _rows = new bool[(int)Math.Ceiling(size.Height / Step), (int)Math.Ceiling(size.Width / Step)]; }

            internal void Add(Rect bounds)
            {
                if (bounds.Width < 1 || bounds.Height < .35) return;
                var row = (int)Math.Floor((bounds.Y + bounds.Height / 2) / Step);
                if (row < 0 || row >= _rows.GetLength(0)) return;
                var first = Math.Max(0, (int)Math.Floor(bounds.Left / Step));
                var last = Math.Min(_rows.GetLength(1) - 1, (int)Math.Floor(bounds.Right / Step));
                for (var column = first; column <= last; column++) _rows[row, column] = true;
            }

            internal void Draw(DrawingContext context)
            {
                var marks = new StreamGeometry();
                using (var writer = marks.Open())
                {
                    for (var row = 0; row < _rows.GetLength(0); row++)
                    {
                        var start = -1;
                        for (var column = 0; column <= _rows.GetLength(1); column++)
                        {
                            if (column < _rows.GetLength(1) && _rows[row, column])
                            {
                                if (start < 0) start = column;
                            }
                            else if (start >= 0)
                            {
                                var y = row * Step + 1.5;
                                writer.BeginFigure(new Point(start * Step, y), false, false);
                                writer.LineTo(new Point(column * Step, y), true, false);
                                start = -1;
                            }
                        }
                    }
                }
                context.DrawGeometry(null, TinyTextStroke, marks);
            }
        }
    }
}
