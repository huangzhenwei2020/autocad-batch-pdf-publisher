using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using FolderGlyph = System.Windows.Shapes.Path;
using Visibility = System.Windows.Visibility;

namespace BatchPdfPublisher.Views
{
    internal sealed partial class ExternalCadLibraryWindow
    {
        private const int PageSize = 18;
        private const int CachedPreviewParts = 180000;
        private const int CachedCardImages = 36;
        private static readonly TimeSpan ThumbnailInterval = TimeSpan.FromMilliseconds(25);
        private static readonly TimeSpan ScrollThumbnailDelay = TimeSpan.FromMilliseconds(125);
        private const double MinimumCardZoom = .65, MaximumCardZoom = 2.6;
        private readonly Document _document;
        private readonly Window _window;
        private readonly string _thumbnailHost;
        private readonly TextBox _search = new TextBox { Margin = new Thickness(0), ToolTip = "搜索当前文件夹中的 DWG" };
        private readonly TreeView _folders = new TreeView();
        private readonly WrapPanel _cards = new WrapPanel();
        private readonly ScrollViewer _cardScroll;
        private readonly ExternalCadView _large = new ExternalCadView { Height = 178, ShowOrigin = true };
        private readonly ExternalCadView _mark = new ExternalCadView { Height = 55 };
        private readonly TextBlock _assetName = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _assetKind = MutedText("");
        private readonly TextBlock _galleryTitle = SectionHeading("当前文件夹");
        private readonly TextBlock _galleryCount = MutedText("");
        private readonly ExternalCadInsertControls _insertion;
        private readonly CheckBox _title = new CheckBox { Content = "图名与比例", ToolTip = "沿用可用的原生天正图名。新增图名使用 AutoCAD 可编辑文字，无需天正。" };
        private readonly CheckBox _number = new CheckBox { Content = "图名编号" };
        private readonly TextBox _titleValue = new TextBox();
        private readonly TextBox _numberValue = new TextBox { Text = "1" };
        private readonly TextBox _scale = new TextBox { Text = "1:25" };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _count = new TextBlock();
        private readonly TextBlock _pageLabel = new TextBlock();
        private readonly Button _zoomReset = new Button { Content = "100%", MinWidth = 58,
            ToolTip = "Ctrl + 滚轮缩放图卡，点击恢复默认大小" };
        private double _cardZoom = 1;
        private readonly List<ExternalCadAsset> _marked = new List<ExternalCadAsset>();
        private readonly LinkedList<ExternalCadAsset> _previewCache = new LinkedList<ExternalCadAsset>();
        private readonly Dictionary<ExternalCadAsset, BitmapSource> _cardImages = new Dictionary<ExternalCadAsset, BitmapSource>();
        private readonly Queue<ExternalCadAsset> _cardImageOrder = new Queue<ExternalCadAsset>();
        private readonly DispatcherTimer _thumbnailTimer;
        private bool _renderingThumbnail;
        private List<ExternalCadAsset> _assets = new List<ExternalCadAsset>();
        private readonly Dictionary<ExternalCadAsset, Border> _borders = new Dictionary<ExternalCadAsset, Border>();
        private readonly Dictionary<ExternalCadAsset, FrameworkElement> _cardActivity = new Dictionary<ExternalCadAsset, FrameworkElement>();
        private readonly List<PendingThumbnail> _pendingThumbnails = new List<PendingThumbnail>();
        private ExternalCadAsset _selected;
        private Button _insert, _batch, _clear, _previous, _next, _deleteAsset;
        private int _page, _rootVersion, _folderVersion;
        private bool _closed, _capturing;
        private Func<bool> _pendingCadAction;

        internal static void Open(Document document)
        {
            var view = new ExternalCadLibraryWindow(document);
            BppDialog.Show(view._window, null);
            while (view._pendingCadAction != null && !view._closed)
            {
                var action = view._pendingCadAction;
                view._pendingCadAction = null;
                var close = false;
                view.Run(() => close = action());
                if (view._closed) break;
                if (close) view._window.Close();
                else BppDialog.Show(view._window, null);
            }
        }

        private ExternalCadLibraryWindow(Document document)
        {
            _document = document;
            _preferences = ExternalCadLibraryPreferences.Open();
            _thumbnailHost = typeof(Database).Assembly.GetName().Version + ":" + ExternalCadTianzhengVersion.ReadLoadedVersion();
            _insertion = new ExternalCadInsertControls(document.Database, _preferences.Gallery);
            _window = BppDialog.Create("外部 CAD 图库", 1330, 800);
            _window.MinWidth = 850;
            _window.MinHeight = 560;
            _thumbnailTimer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
            {
                Interval = ThumbnailInterval
            };
            _thumbnailTimer.Tick += (sender, args) => LoadNextVisibleThumbnail();
            _window.Activated += (sender, args) => QueueVisibleThumbnails();
            _window.Deactivated += (sender, args) => _thumbnailTimer.Stop();
            _window.Closed += (sender, args) => { _closed = true; _thumbnailTimer.Stop(); };
            var form = new ExternalCadLibraryForm("外部 CAD 图库");
            form.RightColumn.Width = new GridLength(286);
            form.Panes.SizeChanged += (sender, args) =>
            {
                var space = args.NewSize.Width - form.RightColumn.Width.Value - form.GalleryColumn.MinWidth - 20;
                form.LeftColumn.MaxWidth = Math.Max(form.LeftColumn.MinWidth, Math.Min(570, space));
            };
            _window.Content = form;
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
            toolbar.Children.Add(Button("刷新", Refresh, icon: "Refresh"));
            toolbar.Children.Add(Button("收录图块", () => Capture(true), icon: "Cube"));
            toolbar.Children.Add(Button("框选收录", () => Capture(false), icon: "Select"));
            toolbar.Children.Add(Button("批量收录图块", CaptureBlocks, primary: true, icon: "List"));
            form.HeaderActions.Content = toolbar;

            var footer = new DockPanel();
            _batch = Button("批量插入", Batch, Dock.Right, true, "List");
            _clear = Button("清空勾选", () => { _marked.Clear(); DisplayPage(); });
            footer.Children.Add(_batch);
            _count.FontWeight = FontWeights.SemiBold;
            _count.Margin = new Thickness(2, 0, 10, 0);
            footer.Children.Add(Docked(_count, Dock.Left));
            footer.Children.Add(Docked(_clear, Dock.Left));
            _status.Margin = new Thickness(9, 0, 12, 0);
            _status.Foreground = Brush("#A9BCCC");
            _status.MaxHeight = 40;
            _status.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = _status });
            footer.Children.Add(_status);
            form.Footer.Content = footer;

            var left = new DockPanel();
            var folderHeader = new StackPanel { Margin = new Thickness(12, 12, 12, 9) };
            folderHeader.Children.Add(SectionHeading("图库文件夹"));
            var foldersToolbar = new WrapPanel { Margin = new Thickness(-3, 6, -3, 0) };
            var addLibrary = Button("添加", ChooseLibrary, icon: "Folder");
            addLibrary.ToolTip = "添加图库文件夹";
            foldersToolbar.Children.Add(addLibrary);
            _newFolder = Button("新建", () => PromptForFolderName(SelectedFolder, false), icon: "Plus");
            _newFolder.ToolTip = "在选中的图库文件夹中新建子文件夹";
            _newFolder.IsEnabled = false;
            foldersToolbar.Children.Add(_newFolder);
            folderHeader.Children.Add(foldersToolbar);
            left.Children.Add(Docked(folderHeader, Dock.Top));
            _folders.Background = Brushes.Transparent;
            _folders.BorderThickness = new Thickness(0);
            _folders.Padding = new Thickness(7, 0, 3, 8);
            _folders.Resources[SystemColors.HighlightBrushKey] = Brush("#195A92");
            _folders.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = Brush("#19405D");
            _folders.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = Brush("#E8F0F7");
            ScrollViewer.SetHorizontalScrollBarVisibility(_folders, ScrollBarVisibility.Disabled);
            left.Children.Add(_folders);
            form.LeftPane.Content = left;

            var gallery = new DockPanel();
            var galleryHeader = new Grid { Margin = new Thickness(12, 10, 12, 8) };
            galleryHeader.ColumnDefinitions.Add(new ColumnDefinition());
            galleryHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.8, GridUnitType.Star), MaxWidth = 290 });
            var galleryHeading = new DockPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            _galleryCount.Margin = new Thickness(5, 0, 0, 0);
            galleryHeading.Children.Add(Docked(_galleryCount, Dock.Right));
            galleryHeading.Children.Add(_galleryTitle);
            galleryHeader.Children.Add(galleryHeading);
            var search = SearchField(_search, "搜索当前文件夹");
            Grid.SetColumn(search, 1);
            galleryHeader.Children.Add(search);
            gallery.Children.Add(Docked(galleryHeader, Dock.Top));
            var pages = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 5) };
            pages.Children.Add(_previous = Button("上一页", () => { _page--; DisplayPage(); }));
            _pageLabel.Margin = new Thickness(9, 0, 9, 0);
            pages.Children.Add(_pageLabel);
            pages.Children.Add(_next = Button("下一页", () => { _page++; DisplayPage(); }));
            var galleryFooter = new DockPanel { Margin = new Thickness(8, 0, 8, 0) };
            _zoomReset.Click += (sender, args) => ChangeCardZoom(1);
            galleryFooter.Children.Add(Docked(_zoomReset, Dock.Right));
            galleryFooter.Children.Add(pages);
            gallery.Children.Add(Docked(galleryFooter, Dock.Bottom));
            _cards.Margin = new Thickness(6, 0, 6, 0);
            _cardScroll = new ScrollViewer { Content = _cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            _cardScroll.SizeChanged += (sender, args) => FitCards(_cardScroll.ActualWidth);
            _cardScroll.ScrollChanged += (sender, args) => QueueVisibleThumbnails(afterScroll: args.VerticalChange != 0);
            _cardScroll.PreviewMouseWheel += ZoomCardsWithWheel;
            gallery.Children.Add(_cardScroll);
            form.CenterPane.Content = gallery;

            var inspector = new DockPanel();
            var settingsHeader = SectionHeading("插入设置");
            settingsHeader.Margin = new Thickness(13, 12, 13, 10);
            inspector.Children.Add(Docked(settingsHeader, Dock.Top));
            var itemActions = new DockPanel();
            _deleteAsset = Button("删除…", () => DeleteAsset(_selected), Dock.Left, icon: "Trash");
            _deleteAsset.ToolTip = "将所选条目的 DWG 移到回收站";
            itemActions.Children.Add(_deleteAsset);
            _insert = Button("插入所选", InsertSingle, Dock.Right, true, "Publish");
            itemActions.Children.Add(_insert);
            itemActions.Children.Add(new Border());
            inspector.Children.Add(Docked(PaneFooter(itemActions), Dock.Bottom));

            var settings = new StackPanel { Margin = new Thickness(12, 0, 12, 12) };
            settings.Children.Add(_assetName);
            _assetKind.Margin = new Thickness(0, 4, 0, 8);
            settings.Children.Add(_assetKind);
            settings.Children.Add(_large);
            settings.Children.Add(SectionDivider("图块与图层"));
            settings.Children.Add(_insertion);
            settings.Children.Add(SectionDivider("随图标注"));
            var annotation = new WrapPanel();
            annotation.Children.Add(_title);
            annotation.Children.Add(_number);
            settings.Children.Add(annotation);
            settings.Children.Add(Field("图名", _titleValue));
            var annotationValues = new Grid();
            annotationValues.ColumnDefinitions.Add(new ColumnDefinition());
            annotationValues.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            annotationValues.ColumnDefinitions.Add(new ColumnDefinition());
            annotationValues.Children.Add(Field("编号", _numberValue, 45));
            var scaleField = Field("比例", _scale, 45);
            Grid.SetColumn(scaleField, 2);
            annotationValues.Children.Add(scaleField);
            settings.Children.Add(annotationValues);
            settings.Children.Add(_mark);
            inspector.Children.Add(new ScrollViewer { Content = settings, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            form.RightPane.Content = inspector;

            _search.TextChanged += (sender, args) => { _page = 0; DisplayPage(); };
            _folders.SelectedItemChanged += (sender, args) =>
            {
                var folder = (args.NewValue as TreeViewItem)?.Tag as Folder;
                _newFolder.IsEnabled = folder != null;
                _galleryTitle.Text = folder?.Name ?? "当前文件夹";
                _galleryTitle.ToolTip = folder?.FullPath;
                if (folder == null) return;
                try { ExternalCadFolders.RememberFolder(folder.FullPath); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
                _ = LoadFolderAsync(folder);
            };
            HookFolderInteraction();
            HookCardOrder();
            HookGalleryPreferences(form);
            foreach (var box in new[] { _title, _number }) { box.Checked += (s, e) => UpdateLabel(); box.Unchecked += (s, e) => UpdateLabel(); }
            foreach (var field in new[] { _titleValue, _numberValue, _scale }) field.TextChanged += (s, e) => UpdateLabel();
            try { _libraryRoots.AddRange(ExternalCadFolders.Load()); }
            catch (Exception ex) { _folderSettingsError = ex.Message; }
            _window.Loaded += (sender, args) => { if (_rootVersion == 0) ResetFolders(); };
            UpdateCommands();
            UpdateAssetKind();
            UpdateLabel();
        }

        private void Refresh()
        {
            if (_folders.SelectedItem is TreeViewItem item && item.Tag is Folder folder)
            {
                _ = LoadFolderAsync(folder);
                _ = LoadChildrenAsync(item, true);
            }
            else ResetFolders();
        }

        private void ResetFolders(string selectedRoot = null)
        {
            _rootVersion++;
            _folderVersion++;
            _assets.Clear();
            _folders.Items.Clear();
            _page = 0;
            Select(null);
            DisplayPage();
            if (_libraryRoots.Count == 0)
            {
                _status.Text = _folderSettingsError ?? "点击「添加图库」选择已有文件夹。";
                return;
            }
            foreach (var path in _libraryRoots) _folders.Items.Add(CreateFolder(path, ""));
            var lastFolder = selectedRoot == null ? ExternalCadFolders.LoadLastFolder() : null;
            var lastRoot = lastFolder == null ? null : _libraryRoots.FirstOrDefault(path => ExternalCadFolders.Contains(path, lastFolder));
            if (lastRoot != null)
            {
                _ = RestoreFolderAsync(lastRoot, lastFolder);
                return;
            }
            var root = FindRoot(selectedRoot) ?? (TreeViewItem)_folders.Items[0];
            SelectFolderNode(root);
        }

        private async Task RestoreFolderAsync(string root, string lastFolder)
        {
            var version = _folderVersion;
            var roots = _libraryRoots.ToArray();
            var available = await Task.Run(() => Directory.Exists(root) ? root : roots.FirstOrDefault(Directory.Exists));
            if (_closed || version != _folderVersion) return;
            if (available == root) await RevealFolderAsync(root, ExternalCadFolders.Relative(root, lastFolder), useNearestFolder: true);
            else SelectFolderNode(FindRoot(available) ?? (TreeViewItem)_folders.Items[0]);
        }

        private TreeViewItem CreateFolder(string root, string category)
        {
            var folder = new Folder(root, category);
            var item = new TreeViewItem { Tag = folder, Foreground = Brush("#E8F0F7"), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var header = FolderHeader(folder.Name, folder.FullPath, folder.IsRoot);
            item.Header = header;
            AttachFolderMenu(item, header);
            item.Items.Add(new TreeViewItem { Header = "正在读取…", IsEnabled = false });
            item.Expanded += (sender, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, item)) _ = LoadChildrenAsync(item);
            };
            return item;
        }

        internal static Border FolderHeader(string name, string path, bool isRoot)
        {
            var icon = new FolderGlyph { Stroke = Brush(isRoot ? "#85CBF6" : "#B7CBDC"), Margin = new Thickness(0, 0, 7, 0),
                IsHitTestVisible = false };
            icon.SetResourceReference(FrameworkElement.StyleProperty, "LibraryFolderGlyph");
            var row = new DockPanel();
            row.Children.Add(Docked(icon, Dock.Left));
            row.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = isRoot ? FontWeights.SemiBold : FontWeights.Normal });
            var header = new Border { Child = row, ToolTip = path };
            header.SetResourceReference(FrameworkElement.StyleProperty, "LibraryFolderRow");
            return header;
        }

        private async Task LoadChildrenAsync(TreeViewItem parent, bool force = false)
        {
            var folder = (Folder)parent.Tag;
            if (folder.Loaded && !force) return;
            var version = _rootVersion;
            var request = ++folder.Request;
            try
            {
                var children = await Task.Run(() => ExternalCadLibrary.ReadSubfolders(folder.Root, folder.Path));
                if (_closed || version != _rootVersion || request != folder.Request) return;
                var existing = parent.Items.OfType<TreeViewItem>().Where(value => value.Tag is Folder)
                    .ToDictionary(value => ((Folder)value.Tag).Path, StringComparer.OrdinalIgnoreCase);
                var ordered = children.Select(path => existing.TryGetValue(path, out var item) ? item : CreateFolder(folder.Root, path)).ToList();
                if (!parent.Items.Cast<object>().SequenceEqual(ordered))
                {
                    var retained = new HashSet<TreeViewItem>(ordered);
                    foreach (var obsolete in parent.Items.OfType<TreeViewItem>().Where(item => !retained.Contains(item)).ToList())
                        parent.Items.Remove(obsolete);
                    for (var index = 0; index < ordered.Count; index++)
                    {
                        var item = ordered[index];
                        if (index < parent.Items.Count && ReferenceEquals(parent.Items[index], item)) continue;
                        parent.Items.Remove(item);
                        parent.Items.Insert(index, item);
                    }
                }
                folder.Loaded = true;
            }
            catch (Exception ex)
            {
                if (_closed || version != _rootVersion || request != folder.Request) return;
                if (!folder.Loaded) parent.Items.Clear();
                _status.Text = "无法读取文件夹：" + ex.Message;
            }
        }

        private async Task LoadFolderAsync(Folder folder)
        {
            var version = ++_folderVersion;
            _page = 0;
            _assets = new List<ExternalCadAsset>();
            Select(null);
            DisplayPage("正在读取当前文件夹…");
            try
            {
                var assets = await Task.Run(() => ExternalCadLibrary.ReadFolder(folder.Root, folder.Path));
                if (_closed || version != _folderVersion) return;
                var previews = _previewCache.Concat(_cardImages.Keys).ToLookup(cached => cached.Path, StringComparer.OrdinalIgnoreCase);
                _assets = assets.Select(asset => previews[asset.Path].FirstOrDefault(cached =>
                    cached.Size == asset.Size && cached.LastWriteUtc == asset.LastWriteUtc) ?? asset).ToList();
                if (_preferences.FolderOrders.TryGetValue(folder.FullPath, out var order))
                    _assets = ExternalCadLibraryPreferences.ApplyOrder(_assets, order, asset => asset.Path);
                var paths = _assets.ToDictionary(asset => asset.Path, StringComparer.OrdinalIgnoreCase);
                for (var index = _marked.Count - 1; index >= 0; index--)
                {
                    if (!Same(Path.GetDirectoryName(_marked[index].Path), folder.FullPath)) continue;
                    if (paths.TryGetValue(_marked[index].Path, out var replacement)) _marked[index] = replacement;
                    else _marked.RemoveAt(index);
                }
                RestoreGalleryPage(folder);
                _status.Text = _assets.Count == 0 ? "可在左侧展开并选择子文件夹。" : "拖动卡片排序，双击插入单项，或勾选后批量插入。";
            }
            catch (Exception ex)
            {
                if (_closed || version != _folderVersion) return;
                DisplayPage("无法读取当前文件夹");
                _status.Text = ex.Message;
            }
        }

        private void DisplayPage(string emptyMessage = null)
        {
            var term = _search.Text.Trim();
            var visible = _assets.Where(asset => asset.Name.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            var pages = Math.Max(1, (visible.Count + PageSize - 1) / PageSize);
            _page = Math.Max(0, Math.Min(_page, pages - 1));
            _cards.Children.Clear();
            _borders.Clear();
            _cardActivity.Clear();
            _pendingThumbnails.Clear();
            foreach (var asset in visible.Skip(_page * PageSize).Take(PageSize)) _cards.Children.Add(Card(asset));
            if (visible.Count == 0)
            {
                var empty = MutedText(emptyMessage ?? (term.Length == 0 ? "当前文件夹暂无 DWG" : "当前文件夹没有匹配的 DWG"));
                empty.Margin = new Thickness(9, 20, 9, 0);
                _cards.Children.Add(empty);
            }
            _galleryCount.Text = visible.Count + " 项";
            FitCards(_cardScroll.ActualWidth);
            _pageLabel.Text = (_page + 1) + " / " + pages;
            if (_previous != null) _previous.IsEnabled = _page > 0;
            if (_next != null) _next.IsEnabled = _page + 1 < pages;
            _cardScroll.ScrollToTop();
            UpdateCommands();
            QueueVisibleThumbnails();
        }

        private void FitCards(double width)
        {
            if (width <= 0 || double.IsNaN(width)) return;
            var available = Math.Max(30, width - SystemParameters.VerticalScrollBarWidth - _cards.Margin.Left - _cards.Margin.Right);
            const double gutter = 8;
            var preferred = 168 * _cardZoom;
            var columns = Math.Max(1, (int)(available / (preferred + gutter)));
            var columnWidth = available / columns - gutter;
            // Use most of each column while keeping zoom steps visible between column changes.
            var cardWidth = Math.Floor(columnWidth - Math.Max(0, columnWidth - preferred) * .18);
            foreach (var card in _borders.Values)
                card.Width = cardWidth;
        }

        private void ZoomCardsWithWheel(object sender, MouseWheelEventArgs args)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            args.Handled = true;
            var anchor = _borders.Values.FirstOrDefault(card => card.IsMouseOver);
            ChangeCardZoom(_cardZoom * Math.Pow(1.17, args.Delta / 120d), anchor, args.GetPosition(_cardScroll).Y);
        }

        private void ChangeCardZoom(double value, Border anchor = null, double cursorY = 0)
        {
            var zoom = Math.Max(MinimumCardZoom, Math.Min(MaximumCardZoom, value));
            if (Math.Abs(zoom - _cardZoom) < 1e-6) return;
            var fraction = anchor?.ActualHeight > 0
                ? (cursorY - anchor.TranslatePoint(new Point(), _cardScroll).Y) / anchor.ActualHeight : 0;
            _cardZoom = zoom;
            _zoomReset.Content = (zoom * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
            FitCards(_cardScroll.ActualWidth);
            QueueVisibleThumbnails(afterScroll: true);
            if (anchor == null) return;
            _cardScroll.UpdateLayout();
            var move = anchor.TranslatePoint(new Point(), _cardScroll).Y + fraction * anchor.ActualHeight - cursorY;
            _cardScroll.ScrollToVerticalOffset(_cardScroll.VerticalOffset + move);
        }

        private Border Card(ExternalCadAsset asset)
        {
            var box = new CheckBox { IsChecked = _marked.Contains(asset), Margin = new Thickness(3), ToolTip = "勾选以批量插入" };
            box.SetResourceReference(FrameworkElement.StyleProperty, "ThumbnailCheck");
            System.Windows.Automation.AutomationProperties.SetName(box, "勾选 " + asset.Name);
            box.Checked += (sender, args) => { if (!_marked.Contains(asset)) _marked.Add(asset); UpdateCommands(); };
            box.Unchecked += (sender, args) => { _marked.Remove(asset); UpdateCommands(); };
            var stack = new StackPanel();
            stack.SizeChanged += (sender, args) =>
            {
                // A rounded Border does not clip its child to the inner outline.
                var clip = new RectangleGeometry(new Rect(args.NewSize), 6, 6);
                clip.Freeze();
                stack.Clip = clip;
            };
            var preview = new ExternalCadView { Height = 122, IsHitTestVisible = false };
            var image = new Grid { ClipToBounds = true };
            image.Children.Add(preview);
            image.Children.Add(new Border { Background = Brush("#192C3B"), CornerRadius = new CornerRadius(4), Margin = new Thickness(7),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = box });
            var activity = CreatePreviewSpinner();
            _cardActivity[asset] = activity;
            image.Children.Add(activity);
            var type = new TextBlock { FontSize = 11, Margin = new Thickness(10, 4, 10, 9), TextTrimming = TextTrimming.CharacterEllipsis };
            UpdateCardType(asset, type);
            if (_cardImages.TryGetValue(asset, out var thumbnail))
                preview.Thumbnail = thumbnail;
            else if (asset.Error != null || asset.BrowsePreview?.Count == 0)
                SetCardPlaceholder(asset, preview);
            else _pendingThumbnails.Add(new PendingThumbnail(asset, preview, box, type));
            box.IsEnabled = asset.Error == null;
            stack.Children.Add(image);
            stack.Children.Add(new TextBlock { Text = asset.Name, Margin = new Thickness(10, 8, 10, 0),
                FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(type);
            var card = new Border { Width = 168, Margin = new Thickness(4), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                Background = Brush("#14232F"), BorderBrush = Brush(_selected == asset ? "#1397FF" : "#2D4558"),
                Child = stack, Tag = asset, ToolTip = asset.Path + "\n拖到其他卡片旁排序，拖到左侧文件夹移动 DWG" };
            card.SizeChanged += (sender, args) =>
            {
                if (args.WidthChanged) preview.Height = Math.Max(72, args.NewSize.Width * .62);
            };
            card.MouseEnter += (sender, args) => { if (_selected != asset) card.BorderBrush = Brush("#51708A"); };
            card.MouseLeave += (sender, args) => { if (_selected != asset) card.BorderBrush = Brush("#2D4558"); };
            var menu = new ContextMenu();
            var openFolder = new MenuItem { Header = "打开所在文件夹" };
            BppIcons.SetKind(openFolder, "Folder");
            openFolder.Click += (sender, args) => Run(() => OpenFolder(Path.GetDirectoryName(asset.Path)));
            menu.Items.Add(openFolder);
            var rename = new MenuItem { Header = "重命名…" };
            BppIcons.SetKind(rename, "Text");
            rename.Click += (sender, args) => Run(() => PromptForAssetName(asset));
            menu.Items.Add(rename);
            var delete = new MenuItem { Header = "删除 DWG…" };
            BppIcons.SetKind(delete, "Trash");
            delete.Click += (sender, args) => Run(() => DeleteAsset(asset));
            menu.Items.Add(delete);
            card.ContextMenu = menu;
            _borders[asset] = card;
            card.MouseLeftButtonDown += (sender, args) =>
            {
                Select(asset);
                if (args.ClickCount == 1)
                {
                    _dragAsset = asset;
                    _assetDragOrigin = args.GetPosition(_window);
                }
                if (args.ClickCount == 2) Run(InsertSingle);
            };
            return card;
        }

        private static FrameworkElement CreatePreviewSpinner()
        {
            var angle = new RotateTransform();
            var ring = new Grid { Width = 16, Height = 16, RenderTransform = angle, RenderTransformOrigin = new Point(.5, .5) };
            ring.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = Brush("#3B5569"), StrokeThickness = 2 });
            ring.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 8,1 A 7,7 0 0 1 15,8"),
                Stroke = Brush("#4CB5FF"), StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            });
            var badge = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Brush("#192C3B"),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(7), Child = ring, IsHitTestVisible = false, Visibility = Visibility.Collapsed
            };
            System.Windows.Automation.AutomationProperties.SetName(badge, "正在读取预览");
            badge.IsVisibleChanged += (sender, args) => angle.BeginAnimation(RotateTransform.AngleProperty,
                badge.IsVisible ? new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever } : null);
            return badge;
        }

        private void Select(ExternalCadAsset asset)
        {
            RememberCurrentTitle();
            _selected = asset;
            _assetName.Text = asset?.Name ?? "选择图库对象";
            _assetName.ToolTip = asset?.Path;
            _titleValue.Text = _displayedTitle = AssetTitle(asset);
            PaintPreview(asset, _large);
            if (asset?.BrowsePreview != null)
            {
                var pending = _pendingThumbnails.FirstOrDefault(entry => entry.Asset == asset);
                if (pending != null) pending.Provisional = false;
            }
            UpdateAssetKind();
            UpdateLabel();
            foreach (var pair in _borders) pair.Value.BorderBrush = Brush(pair.Key == asset ? "#1397FF" : "#2D4558");
            QueueVisibleThumbnails();
            UpdateCommands();
        }

        private void QueueVisibleThumbnails(bool afterScroll = false)
        {
            if (_closed || _movingAsset || _capturing || !_window.IsActive
                || (_pendingThumbnails.Count == 0 && !NeedsPreview(_selected))) return;
            if (afterScroll)
            {
                _thumbnailTimer.Stop();
                _thumbnailTimer.Interval = ScrollThumbnailDelay;
            }
            _thumbnailTimer.Start();
        }

        private static bool NeedsPreview(ExternalCadAsset asset) => asset != null && asset.BrowsePreview == null && asset.Error == null;

        private async void LoadNextVisibleThumbnail()
        {
            if (_renderingThumbnail) return;
            _thumbnailTimer.Interval = ThumbnailInterval;
            if (_closed || _movingAsset || _capturing || !_window.IsActive
                || _cardScroll.ViewportHeight <= 0 || _cardScroll.ViewportWidth <= 0)
            {
                _thumbnailTimer.Stop();
                return;
            }
            var viewport = new Rect(0, 0, _cardScroll.ViewportWidth, _cardScroll.ViewportHeight);
            var selected = NeedsPreview(_selected) ? _selected : null;
            var next = selected != null ? _pendingThumbnails.FirstOrDefault(thumbnail => thumbnail.Asset == selected)
                : _pendingThumbnails.FirstOrDefault(thumbnail => !thumbnail.Provisional && thumbnail.View.IsLoaded
                && thumbnail.View.ActualHeight > 0
                && viewport.IntersectsWith(thumbnail.View.TransformToAncestor(_cardScroll).TransformBounds(new Rect(thumbnail.View.RenderSize))));
            var asset = selected ?? next?.Asset;
            if (asset == null) { _thumbnailTimer.Stop(); return; }
            _cardActivity.TryGetValue(asset, out var activity);
            _renderingThumbnail = true;
            if (activity != null) activity.Visibility = Visibility.Visible;
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (_closed || _movingAsset || _capturing || !_window.IsActive ||
                    (selected != null && selected != _selected) ||
                    (activity != null && (!_cardActivity.TryGetValue(asset, out var current) || current != activity))) return;
                if (selected != null)
                {
                    LoadBrowsePreview(asset);
                    PaintPreview(asset, _large);
                    UpdateAssetKind();
                    UpdateLabel();
                    UpdateCommands();
                }
                if (next != null && await PaintCardPreviewAsync(next))
                {
                    _pendingThumbnails.Remove(next);
                    UpdateCardType(asset, next.Type);
                    next.Box.IsEnabled = asset.Error == null;
                    if (asset.Error != null) next.Box.IsChecked = false;
                }
            }
            finally
            {
                if (activity != null) activity.Visibility = Visibility.Collapsed;
                _renderingThumbnail = false;
            }
            if (!_pendingThumbnails.Any(thumbnail => !thumbnail.Provisional) && !NeedsPreview(_selected)) _thumbnailTimer.Stop();
        }

        private void LoadBrowsePreview(ExternalCadAsset asset)
        {
            if (!NeedsPreview(asset)) return;
            try
            {
                ExternalCadLibrary.LoadBrowsePreview(asset);
                var stale = _previewCache.FirstOrDefault(value => Same(value.Path, asset.Path));
                if (stale != null) _previewCache.Remove(stale);
                _previewCache.AddFirst(asset);
                var cachedParts = _previewCache.Sum(entry => (long)entry.BrowsePreview.Count);
                while (_previewCache.Count > 96 || (_previewCache.Count > 1 && cachedParts > CachedPreviewParts))
                {
                    cachedParts -= _previewCache.Last.Value.BrowsePreview.Count;
                    _previewCache.RemoveLast();
                }
            }
            catch (Exception ex) { asset.Error = ex.Message; }
        }

        private static void SetCardPlaceholder(ExternalCadAsset asset, ExternalCadView view)
        {
            view.Error = asset.Error != null ? "预览失败" : asset.BrowsePreview?.Count == 0 ? "CAD 中可查看此对象" : null;
            view.InvalidateVisual();
        }

        private async Task<bool> PaintCardPreviewAsync(PendingThumbnail pending)
        {
            var asset = pending.Asset;
            var view = pending.View;
            SetCardPlaceholder(asset, view);
            if (asset.Error != null) return true;
            if (_cardImages.TryGetValue(asset, out view.Thumbnail)) { view.InvalidateVisual(); return true; }
            var key = ExternalCadThumbnailCache.GetPath(asset, _thumbnailHost);
            var path = asset.Path;
            var useEmbedded = asset.BrowsePreview == null;
            var fast = await Task.Run(() =>
            {
                var entry = ExternalCadThumbnailCache.Read(key);
                return (Entry: entry, Preview: entry == null && useEmbedded ? ExternalCadEmbeddedThumbnail.Read(path) : null);
            });
            if (_closed || !view.IsLoaded || !Same(asset.Path, path)) return false;
            if (asset == _selected && NeedsPreview(asset)) return false;
            if (fast.Preview != null && asset != _selected)
            {
                pending.Provisional = true;
                view.Thumbnail = fast.Preview;
                pending.Type.Text += " · DWG 快照";
                pending.Type.ToolTip = "显示图纸内保存的缩略图，选中可查看图形预览及天正版本信息。";
                view.InvalidateVisual();
                return false;
            }
            var cached = fast.Entry;
            if (cached == null)
            {
                if (!_window.IsActive || _movingAsset || _capturing) return false;
                LoadBrowsePreview(asset);
                if (asset.Error != null) { SetCardPlaceholder(asset, view); return true; }
                var parts = asset.BrowsePreview;
                if (parts.Count == 0)
                {
                    view.Error = "CAD 中可查看此对象";
                    view.InvalidateVisual();
                    return true;
                }
                try
                {
                    // Database reads stay on the CAD thread. Rasterization only consumes detached geometry.
                    cached = new ExternalCadThumbnailCache
                    {
                        Image = await ExternalCadView.CreateThumbnailAsync(parts), Badge = asset.TianzhengBadge, Hint = asset.TianzhengHint
                    };
                }
                catch (ArgumentException) { view.Parts = parts; view.InvalidateVisual(); return true; }
                catch (InvalidOperationException) { view.Parts = parts; view.InvalidateVisual(); return true; }
                var entry = cached;
                _ = Task.Run(() => entry.Save(key));
            }
            if (_closed) return false;
            asset.CachedTianzhengBadge = cached.Badge;
            asset.CachedTianzhengHint = cached.Hint;
            view.Thumbnail = cached.Image;
            _cardImages.Add(asset, cached.Image);
            _cardImageOrder.Enqueue(asset);
            if (_cardImageOrder.Count > CachedCardImages) _cardImages.Remove(_cardImageOrder.Dequeue());
            view.InvalidateVisual();
            return true;
        }

        private static void PaintPreview(ExternalCadAsset asset, ExternalCadView view)
        {
            view.Parts = asset?.BrowsePreview;
            view.SelectedOrigin = asset == null ? (Point?)null : new Point(asset.Base.X, asset.Base.Y);
            view.Error = asset == null ? "未选择图形" : asset.Error != null ? "预览失败"
                : NeedsPreview(asset) ? "正在读取预览…" : view.Parts?.Count == 0 ? "CAD 中可查看此对象" : null;
            view.InvalidateVisual();
        }

        private static void UpdateCardType(ExternalCadAsset asset, TextBlock type)
        {
            type.Text = asset.TianzhengBadge ?? (asset.IsCollected ? "图库收录" : "外部 DWG");
            type.Foreground = Brush(asset.TianzhengBadge == null ? "#91A5B6" : "#FFCE82");
            type.ToolTip = asset.TianzhengHint;
        }

        private void UpdateCommands()
        {
            _count.Text = "已勾选 " + _marked.Count + " 项";
            _batch.IsEnabled = _clear.IsEnabled = _marked.Count > 0;
            _insert.IsEnabled = _selected != null && _selected.Error == null;
            _deleteAsset.IsEnabled = _selected != null;
        }

        private void UpdateAssetKind()
        {
            var asset = _selected;
            var inspected = asset?.BrowsePreview != null;
            _insertion.SetCanGroup(inspected && asset.LooseCount > 0);
            _assetKind.Text = !inspected ? (NeedsPreview(asset) ? "正在识别图块…" : "")
                : asset.BlockCount == 0 ? "散图元 " + asset.LooseCount + " 个"
                : asset.LooseCount == 0 ? "已有图块 " + asset.BlockCount + " 个"
                : "已有图块 " + asset.BlockCount + " 个 · 散图元 " + asset.LooseCount + " 个";
            if (asset?.TianzhengBadge != null)
                _assetKind.Text = _assetKind.Text.Length == 0 ? asset.TianzhengBadge : _assetKind.Text + " · " + asset.TianzhengBadge;
        }

        private void UpdateLabel()
        {
            _titleValue.IsEnabled = _title.IsChecked == true && _selected?.HasNativeTitle != true;
            _titleValue.ToolTip = _selected?.HasNativeTitle == true ? "沿用 DWG 本身的天正图名与比例" : null;
            _numberValue.IsEnabled = _number.IsChecked == true;
            _scale.IsEnabled = _titleValue.IsEnabled || _numberValue.IsEnabled;
            int scale;
            _mark.Parts = TryScale(_scale.Text, out scale) ? ExternalCadSheet.Label(
                _titleValue.IsEnabled ? _titleValue.Text : null, _numberValue.IsEnabled ? _numberValue.Text : null, scale, 0, 0).ToList() : null;
            _mark.Visibility = _mark.Parts?.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _mark.InvalidateVisual();
        }

        private static void OpenFolder(string path)
        {
            if (!Directory.Exists(path)) throw new InvalidOperationException("请先选择可用的图库文件夹。");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }

        private void CaptureBlocks()
        {
            if (SelectedFolder == null) ChooseLibrary();
            if (!(SelectedFolder?.Tag is Folder destination)) return;
            ExternalCadFolders.RequireDirectory(destination.Root, destination.FullPath);
            RunInCad(() => { ReviewBlocks(destination); return false; });
        }

        private void ReviewBlocks(Folder destination)
        {
            var review = new ExternalCadBlockCaptureWindow(_document.Database, destination.Root, destination.FullPath);
            _capturing = true;
            _thumbnailTimer.Stop();
            try
            {
                review.Show(_window, () =>
                {
                    var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") });
                    var result = _document.Editor.GetSelection(new PromptSelectionOptions
                    {
                        MessageForAdding = "\n框选或点选要收录的图块，回车确认："
                    }, filter);
                    return result.Status == PromptStatus.OK ? result.Value.GetObjectIds() : null;
                });
                if (review.Saved == 0) return;
                Refresh();
                _status.Text = $"已收录 {review.Saved} 个图块。";
                _document.Editor.WriteMessage("\n" + _status.Text);
            }
            finally
            {
                _capturing = false;
                QueueVisibleThumbnails();
            }
        }

        private void Capture(bool block)
        {
            if (SelectedFolder == null) ChooseLibrary();
            var destination = SelectedFolder?.Tag as Folder;
            if (destination == null) return;
            ExternalCadFolders.RequireDirectory(destination.Root, destination.FullPath);
            ObjectIdCollection ids;
            using (_document.Editor.StartUserInteraction(_window))
            {
                if (block)
                {
                    var options = new PromptEntityOptions("\n请选择要收录的图块：");
                    options.SetRejectMessage("\n请选择图块参照。");
                    options.AddAllowedClass(typeof(BlockReference), false);
                    var result = _document.Editor.GetEntity(options);
                    if (result.Status != PromptStatus.OK) return;
                    ids = new ObjectIdCollection(new[] { result.ObjectId });
                }
                else
                {
                    var result = _document.Editor.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n框选或点选要收录的对象，回车确认：" });
                    if (result.Status != PromptStatus.OK) return;
                    ids = new ObjectIdCollection(result.Value.GetObjectIds());
                }
            }
            var asset = new ExternalCadAsset { Preview = new List<DetailPreviewPrimitive>() };
            var name = "";
            using (var tr = _document.Database.TransactionManager.StartOpenCloseTransaction())
            {
                asset.Bounds = ExternalCadLibrary.Measure(ids, tr);
                asset.Base = asset.Bounds.MinPoint;
                asset.Preview = ExternalCadThumbnail.Capture(ids.Cast<ObjectId>(), tr);
                if (block)
                {
                    var reference = (BlockReference)tr.GetObject(ids[0], OpenMode.ForRead);
                    asset.Base = reference.Position;
                    var definition = (BlockTableRecord)tr.GetObject(reference.IsDynamicBlock ? reference.DynamicBlockTableRecord : reference.BlockTableRecord, OpenMode.ForRead);
                    name = definition.Name.StartsWith("*", StringComparison.Ordinal) ? "" : definition.Name;
                }
            }
            string savedPath = null;
            var categories = KnownFolders(SelectedFolder.Items)
                .Select(value => ExternalCadFolders.Relative(destination.FullPath, value.FullPath)).ToList();
            var dialog = new ExternalCadCaptureWindow(destination.FullPath, asset, name,
                categories, ids.Count,
                () =>
                {
                    using (_document.Editor.StartUserInteraction(_window))
                    {
                        var result = _document.Editor.GetPoint("\n拾取插入基点：");
                        return result.Status == PromptStatus.OK ? (Point3d?)result.Value.TransformBy(_document.Editor.CurrentUserCoordinateSystem) : null;
                    }
                }, () =>
                {
                    PromptNestedEntityResult result;
                    using (_document.Editor.StartUserInteraction(_window))
                        result = _document.Editor.GetNestedEntity(new PromptNestedEntityOptions("\n点选图名文字或天正图名标注，Esc 取消："));
                    return result.Status == PromptStatus.OK ? ExternalCadLibrary.ReadPickedName(result.ObjectId) : null;
                }, (title, folder) => savedPath = ExternalCadLibrary.Save(_document.Database, ids, asset.Base, folder, title));
            _capturing = true;
            _thumbnailTimer.Stop();
            bool saved;
            try { saved = dialog.Show(_window); }
            finally
            {
                _capturing = false;
                QueueVisibleThumbnails();
            }
            if (saved)
            {
                var folder = ExternalCadFolders.Normalize(Path.GetDirectoryName(savedPath));
                var root = _libraryRoots.FirstOrDefault(path => ExternalCadFolders.Contains(path, folder));
                var message = "已保存 DWG：" + savedPath;
                try
                {
                    if (root != null) _ = RevealFolderAsync(root, ExternalCadFolders.Relative(root, folder));
                    else if (!_libraryRoots.Any(path => ExternalCadFolders.Contains(folder, path))) AddLibrary(folder);
                    else message += "。此目录包含已有图库，可从资源管理器打开文件。";
                }
                catch (Exception ex) { message += "。图库列表未更新：" + ex.Message; }
                _document.Editor.WriteMessage("\n" + message);
                _status.Text = message;
            }
        }

        private async Task RevealFolderAsync(string root, string category, bool useNearestFolder = false)
        {
            var version = _folderVersion;
            var item = FindRoot(root);
            var path = "";
            foreach (var segment in category.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (item == null) return;
                item.IsExpanded = true;
                path = Path.Combine(path, segment);
                var child = FindChild(item, path);
                if (child == null)
                {
                    await LoadChildrenAsync(item, true);
                    if (_closed || version != _folderVersion) return;
                    child = FindChild(item, path);
                }
                if (child == null && useNearestFolder) break;
                item = child;
            }
            if (item == null) return;
            if (item.IsSelected) Refresh();
            else SelectFolderNode(item);
        }

        private static TreeViewItem FindChild(TreeViewItem parent, string path) =>
            parent.Items.OfType<TreeViewItem>().FirstOrDefault(item => item.Tag is Folder value && Same(value.Path, path));

        private static IEnumerable<Folder> KnownFolders(ItemCollection items)
        {
            foreach (var item in items.OfType<TreeViewItem>())
            {
                if (!(item.Tag is Folder folder)) continue;
                yield return folder;
                foreach (var child in KnownFolders(item.Items)) yield return child;
            }
        }

        private void InsertSingle()
        {
            if (_selected == null) return;
            if (_selected.Error != null) throw new InvalidOperationException(_selected.Error);
            var withTitle = _title.IsChecked == true && _selected.HasNativeTitle == false;
            var withNumber = _number.IsChecked == true;
            var scale = 25;
            if ((withTitle || withNumber) && !TryScale(_scale.Text, out scale))
                throw new InvalidOperationException("请输入有效比例，例如 1:25。");
            var sheet = new ExternalCadSheet { Scale = scale, Title = withTitle,
                Number = _number.IsChecked == true, SingleTitle = _titleValue.Text.Trim(), SingleNumber = _numberValue.Text.Trim() };
            _insertion.ApplyTo(sheet);
            if ((sheet.Title && sheet.SingleTitle.Length == 0) || (sheet.Number && sheet.SingleNumber.Length == 0))
                throw new InvalidOperationException("请填写已勾选的图名或编号。");
            if ((sheet.Title && sheet.SingleTitle.Length > 80) || (sheet.Number && sheet.SingleNumber.Length > 12))
                throw new InvalidOperationException("图名最多 80 字，编号最多 12 字。");
            var asset = _selected;
            RequestPlacement(sheet, asset, placement => ExternalCadPreview.SinglePlacement(sheet, asset, placement));
        }

        private void Batch()
        {
            if (_marked.Count == 0) return;
            var checkedAssets = _marked.GroupBy(asset => Path.GetDirectoryName(asset.Path), StringComparer.OrdinalIgnoreCase)
                .SelectMany(group => _preferences.FolderOrders.TryGetValue(group.Key, out var order)
                    ? ExternalCadLibraryPreferences.ApplyOrder(group, order, asset => asset.Path)
                    : group.OrderBy(asset => asset.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
            var dialog = new ExternalCadBatchWindow(_document, checkedAssets, _title.IsChecked == true, _number.IsChecked == true,
                _scale.Text, _insertion, _preferences);
            if (!dialog.Show(_window)) return;
            var sheet = dialog.Plan;
            RequestPlacement(sheet, null, ignored => ExternalCadPreview.BatchPlacement(sheet, dialog.FramePreview));
        }

        private void RequestPlacement(ExternalCadSheet sheet, ExternalCadAsset single,
            Func<ExternalCadPlacementTransform, IEnumerable<DetailPreviewPrimitive>> geometry)
            => RunInCad(() => Place(sheet, single, geometry));

        private void RunInCad(Func<bool> action)
        {
            _pendingCadAction = action;
            _window.Hide();
        }

        private bool Place(ExternalCadSheet sheet, ExternalCadAsset single,
            Func<ExternalCadPlacementTransform, IEnumerable<DetailPreviewPrimitive>> geometry)
        {
            using (var prepared = single != null && single.Preview == null ? PreparePlacement(single) : null)
            {
                var jig = new ExternalCadInsertionJig(_document, single != null, sheet.Frame != null, geometry);
                if (jig.Pick(out var point, out var placement))
                {
                    int converted;
                    using (var progress = new ExternalCadInsertionProgress(AcApp.MainWindow.Handle, "正在插入图库对象", single?.Name))
                        converted = ExternalCadSheet.InsertTransformed(_document, sheet, single, point, placement, prepared, progress.Report);
                    _document.Editor.WriteMessage(single == null ? "\n已整批插入 " + sheet.Slots.Count + " 个对象。" : "\n已插入 " + single.Name + "。");
                    if (converted > 0) _document.Editor.WriteMessage("\n" + converted + " 个受限代理对象已按其 DWG 图形转为散图元。");
                    return true;
                }
            }
            _status.Text = "已取消插入。";
            if (single != null)
            {
                PaintPreview(single, _large);
                UpdateAssetKind();
                UpdateLabel();
            }
            return false;
        }

        private static Database PreparePlacement(ExternalCadAsset asset)
        {
            using (var progress = new ExternalCadInsertionProgress(AcApp.MainWindow.Handle, "正在读取 DWG", asset.Name))
            {
                var source = ExternalCadLibrary.OpenDrawing(asset.Path);
                try
                {
                    progress.Report("正在准备定位预览", asset.Name, 0, 0);
                    ExternalCadLibrary.LoadPreview(asset, source);
                    return source;
                }
                catch { source.Dispose(); throw; }
            }
        }

        private void Run(Action action)
        {
            if (_movingAsset) return;
            try { action(); }
            catch (Exception ex)
            {
                _status.Text = ex.Message;
                _document.Editor.WriteMessage("\n外部 CAD 图库：" + ex.Message);
            }
        }
        private Button Button(string text, Action action, Dock dock = Dock.Left, bool primary = false, string icon = null) =>
            MakeButton(text, () => Run(action), dock, primary, icon);
        internal static Button MakeButton(string text, Action action, Dock dock = Dock.Left, bool primary = false, string icon = null)
        {
            var button = new Button { Content = text };
            if (primary)
            {
                button.Background = Brush("#0876BA");
                button.FontWeight = FontWeights.SemiBold;
            }
            if (icon != null) BppIcons.SetKind(button, icon);
            DockPanel.SetDock(button, dock);
            button.Click += (sender, args) => action();
            return button;
        }
        internal static T Docked<T>(T element, Dock dock) where T : UIElement { DockPanel.SetDock(element, dock); return element; }
        internal static TextBlock SectionHeading(string text) => new TextBlock
        {
            Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
        };
        internal static TextBlock MutedText(string text) =>
            new TextBlock { Text = text, FontSize = 12, Foreground = Brush("#A9BCCC") };
        internal static StackPanel SectionDivider(string heading)
        {
            var section = new StackPanel { Margin = new Thickness(0, 13, 0, 5) };
            section.Children.Add(new Border { Height = 1, Background = Brush("#2D4558"), Margin = new Thickness(0, 0, 0, 10) });
            section.Children.Add(SectionHeading(heading));
            return section;
        }
        internal static Border PaneFooter(UIElement content) => new Border
        {
            BorderBrush = Brush("#2D4558"), BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 6, 8, 6), Child = content
        };
        private static Grid SearchField(TextBox input, string hint)
        {
            System.Windows.Automation.AutomationProperties.SetName(input, hint);
            var field = new Grid();
            var placeholder = MutedText(hint);
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = new Thickness(9, 0, 0, 0);
            placeholder.VerticalAlignment = VerticalAlignment.Center;
            void Update() { placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; }
            input.TextChanged += (sender, args) => Update();
            Update();
            field.Children.Add(input);
            field.Children.Add(placeholder);
            return field;
        }
        internal static TextBlock Label(string text) => new TextBlock { Text = text, Margin = new Thickness(5, 3, 8, 3) };
        internal static DockPanel Field(string name, Control field, double labelWidth = 95)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var label = MutedText(name);
            label.Width = labelWidth;
            field.Margin = new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetName(field, name);
            row.Children.Add(Docked(label, Dock.Left));
            row.Children.Add(field);
            return row;
        }
        internal static SolidColorBrush Brush(string value) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        internal static bool TryScale(string text, out int scale)
        {
            var value = (text ?? "").Trim().Replace('：', ':');
            if (value.StartsWith("1:", StringComparison.Ordinal)) value = value.Substring(2).Trim();
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out scale) && scale >= 1 && scale <= 5000;
        }
        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private sealed class Folder
        {
            internal Folder(string root, string path) { Root = root; Path = path; }
            internal readonly string Root, Path;
            internal bool IsRoot => Path.Length == 0;
            internal string FullPath => IsRoot ? Root : System.IO.Path.Combine(Root, Path);
            internal string Name
            {
                get
                {
                    var name = System.IO.Path.GetFileName(FullPath.TrimEnd('\\', '/'));
                    return name.Length == 0 ? Root : name;
                }
            }
            internal bool Loaded;
            internal int Request;
        }

        private sealed class PendingThumbnail
        {
            internal PendingThumbnail(ExternalCadAsset asset, ExternalCadView view, CheckBox box, TextBlock type)
            { Asset = asset; View = view; Box = box; Type = type; }
            internal readonly ExternalCadAsset Asset;
            internal readonly ExternalCadView View;
            internal readonly CheckBox Box;
            internal readonly TextBlock Type;
            internal bool Provisional;
        }
    }

    internal sealed partial class ExternalCadLibraryForm : UserControl
    {
        internal ExternalCadLibraryForm(string title)
        {
            InitializeComponent();
            WindowHeading.Text = title;
        }
    }
}
