using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Services;
using static BatchPdfPublisher.Views.ExternalCadLibraryWindow;
using Visibility = System.Windows.Visibility;

namespace BatchPdfPublisher.Views
{
    internal sealed class ExternalCadBlockCaptureWindow
    {
        private readonly Window _window = BppDialog.Create("批量收录图块", 1080, 720);
        private readonly ExternalCadBlockCaptureForm _form = new ExternalCadBlockCaptureForm();
        private readonly Database _source;
        private readonly string _root, _folder;
        private readonly DataGrid _table;
        private readonly TextBlock _count, _status, _originalName, _propertyError;
        private readonly TextBox _search;
        private readonly ExternalCadView _preview = new ExternalCadView { ShowOrigin = true };
        private readonly TextBox _blockName = new TextBox { MaxLength = 255 }, _saveName = new TextBox { MaxLength = 94 };
        private readonly TextBox[] _offsets = { new TextBox(), new TextBox(), new TextBox() };
        private readonly Button _save, _close, _pickBase;
        private readonly Panel _properties;
        private List<Row> _rows = new List<Row>();
        private HashSet<string> _existing;
        private ICollectionView _visible;
        private DispatcherOperation _viewRefresh;
        private string _searchTerm = "";
        private double _inspectorShare = .40;
        private bool _pickRequested, _saving, _updatingChecks;
        private bool _loadingProperties, _pickingBase;
        private Point3d _originalBase;

        internal int Saved { get; private set; }

        internal ExternalCadBlockCaptureWindow(Database source, string root, string folder)
        {
            _source = source;
            _root = root;
            _folder = folder;
            _window.MinWidth = 780;
            _window.MinHeight = 600;
            _window.Content = _form;
            _form.Destination.Text = folder;
            _form.Destination.ToolTip = folder;
            _table = _form.Candidates;
            _search = _form.Search;
            _count = _form.SelectedCount;
            _status = _form.Status;
            _originalName = _form.OriginalName;
            _propertyError = _form.PropertyError;
            _properties = _form.Properties;
            _save = _form.SaveButton;
            _close = _form.CloseButton;
            _pickBase = _form.PickBaseButton;
            _form.Preview.Content = _preview;
            _form.Workspace.SizeChanged += (sender, args) =>
            {
                if (!args.WidthChanged) return;
                var panelWidth = _form.Workspace.ActualWidth - _form.Workspace.ColumnDefinitions[1].ActualWidth;
                var right = _form.InspectorColumn;
                right.MaxWidth = Math.Max(right.MinWidth, panelWidth - _form.ListColumn.MinWidth);
                right.Width = new GridLength(Math.Max(right.MinWidth, Math.Min(right.MaxWidth, panelWidth * _inspectorShare)));
            };
            _form.WorkspaceSplitter.DragCompleted += (sender, args) =>
            {
                var width = _form.ListColumn.ActualWidth + _form.InspectorColumn.ActualWidth;
                if (width > 0 && !args.Canceled) _inspectorShare = _form.InspectorColumn.ActualWidth / width;
            };

            BppIcons.SetKind(_form.ScanButton, "Refresh");
            BppIcons.SetKind(_form.PickButton, "Select");
            BppIcons.SetKind(_save, "Publish");
            BppIcons.SetKind(_pickBase, "Select");
            _form.ScanButton.Click += (sender, args) => Scan(null);
            _form.PickButton.Click += (sender, args) => { _pickRequested = true; _window.Hide(); };
            _form.CheckVisible.Click += (sender, args) => ToggleVisible(true);
            _form.ClearChecks.Click += (sender, args) => ToggleVisible(false);
            _save.Click += async (sender, args) => await SaveAsync();
            _pickBase.Click += (sender, args) => SetPicking(!_pickingBase);
            _form.ResetBaseButton.Click += (sender, args) => SetOffsetTexts("0", "0", "0");

            var names = new StackPanel();
            names.Children.Add(Field("CAD 块名", _blockName, 76));
            names.Children.Add(Field("保存名称", _saveName, 76));
            _form.Names.Content = names;

            var coordinates = new Grid();
            var axes = new[] { "X", "Y", "Z" };
            for (var index = 0; index < _offsets.Length; index++)
            {
                coordinates.ColumnDefinitions.Add(new ColumnDefinition());
                var coordinate = Field(axes[index], _offsets[index], 17);
                coordinate.Margin = new Thickness(0, 3, index == _offsets.Length - 1 ? 0 : 7, 3);
                Grid.SetColumn(coordinate, index);
                coordinates.Children.Add(coordinate);
            }
            _form.Coordinates.Content = coordinates;

            _table.SelectionChanged += (sender, args) => ShowPreview();
            foreach (var field in new[] { _blockName, _saveName }.Concat(_offsets))
                field.TextChanged += (sender, args) => EditProperties();
            _preview.MouseLeftButtonDown += (sender, args) =>
            {
                if (!_pickingBase || !_preview.TryPickPoint(args.GetPosition(_preview), out var point)) return;
                SetOffsetTexts(FormatOffset(point.X - _originalBase.X), FormatOffset(point.Y - _originalBase.Y), _offsets[2].Text);
                SetPicking(false);
                args.Handled = true;
            };
            _search.TextChanged += (sender, args) => { _searchTerm = _search.Text.Trim(); RefreshView(); };
            foreach (var filter in new[] { _form.ShowAll, _form.ShowChecked, _form.ShowIssues })
                filter.Checked += (sender, args) => RefreshView();
            _properties.IsKeyboardFocusWithinChanged += (sender, args) =>
            {
                if (!_properties.IsKeyboardFocusWithin && _form.ShowIssues.IsChecked == true) QueueViewRefresh();
            };
            _window.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control || _saving) return;
                _search.Focus();
                _search.SelectAll();
                args.Handled = true;
            };
            _window.Closing += (sender, args) => args.Cancel = _saving;
            _window.Loaded += (sender, args) => { if (_visible == null) Scan(null); };
            ShowPreview();
            UpdateResults();
            UpdateCount();
        }

        internal void Show(Window owner, Func<ObjectId[]> pick)
        {
            BppDialog.Show(_window, owner);
            while (_pickRequested)
            {
                _pickRequested = false;
                try
                {
                    var ids = pick();
                    if (ids != null) Scan(ids);
                    else _status.Text = "已取消框选。";
                }
                catch (Exception error) { _status.Text = error.Message; }
                BppDialog.Show(_window, owner);
            }
        }

        private void Scan(ObjectId[] selection)
        {
            try
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _existing = ExternalCadBlockCapture.ExistingNames(_folder);
                _rows = ExternalCadBlockCapture.Find(_source, selection).Select(block =>
                {
                    var name = ExternalCadBlockCapture.FileName(block.Name, used);
                    var row = new Row(block, name);
                    row.PropertyChanged += (sender, args) =>
                    {
                        if (args.PropertyName != nameof(Row.Include) || _updatingChecks || _saving) return;
                        if (_form.ShowChecked.IsChecked == true) QueueViewRefresh();
                        UpdateCount();
                    };
                    return row;
                }).ToList();
                _visible = CollectionViewSource.GetDefaultView(_rows);
                _form.ShowAll.IsChecked = true;
                _visible.Filter = value => value is Row row && MatchesFilters(row);
                ValidateRows();
                _table.ItemsSource = _visible;
                _status.Text = _rows.Count == 0 ? "没有找到可收录的图块。" : selection == null
                    ? "当前图纸 · 仅列外层图块和独立放置的图块" : "框选结果 · 同名图块只收录一次";
                ShowPreview();
                UpdateResults();
                UpdateCount();
            }
            catch (Exception error) { _status.Text = error.Message; }
        }

        private void ToggleVisible(bool include)
        {
            var rows = include && _visible != null ? _visible.OfType<Row>().ToList() : _rows;
            _updatingChecks = true;
            try { foreach (var row in rows) row.SetIncluded(include); }
            finally { _updatingChecks = false; }
            if (_form.ShowChecked.IsChecked == true) RefreshView();
            UpdateCount();
        }

        private bool MatchesFilters(Row row)
        {
            if (_form.ShowChecked.IsChecked == true && !row.Include) return false;
            if (_form.ShowIssues.IsChecked == true && row.Problem == null) return false;
            return _searchTerm.Length == 0 || row.Name.IndexOf(_searchTerm, StringComparison.CurrentCultureIgnoreCase) >= 0
                || row.BlockName.IndexOf(_searchTerm, StringComparison.CurrentCultureIgnoreCase) >= 0
                || row.SaveName.IndexOf(_searchTerm, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private void QueueViewRefresh()
        {
            if (_viewRefresh?.Status == DispatcherOperationStatus.Pending) return;
            _viewRefresh = _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RefreshView));
        }

        private void RefreshView()
        {
            _visible?.Refresh();
            UpdateResults();
        }

        private void UpdateResults()
        {
            var count = _table.Items.Count;
            _form.ResultCount.Text = $"{count:N0} 项";
            _form.EmptyList.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _form.EmptyList.Text = _rows.Count == 0 ? "没有可收录的图块" : _searchTerm.Length > 0 ? "没有匹配的图块"
                : _form.ShowChecked.IsChecked == true ? "还没有勾选图块" : "没有需要检查的图块";
            _form.CheckVisible.IsEnabled = count > 0;
        }

        private void ShowPreview()
        {
            _preview.Parts = null;
            _preview.ReferenceOrigin = _preview.SelectedOrigin = null;
            _preview.Error = "选择一行查看图块";
            var row = _table.SelectedItem as Row;
            _loadingProperties = true;
            try
            {
                _properties.IsEnabled = row != null && !row.Stored && !_saving;
                UpdateOriginalName(row);
                _originalName.ToolTip = row?.Name;
                _blockName.Text = row?.BlockName ?? "";
                _saveName.Text = row?.SaveName ?? "";
                for (var index = 0; index < _offsets.Length; index++) _offsets[index].Text = row?.OffsetText[index] ?? "";
                _propertyError.Text = row?.Problem ?? "";
            }
            finally { _loadingProperties = false; }
            if (row != null)
            {
                try
                {
                    _originalBase = row.Block.OriginalBase(_source);
                    _preview.ReferenceOrigin = new Point(_originalBase.X, _originalBase.Y);
                    _preview.Parts = row.Block.Preview(_source);
                    _preview.Error = _preview.Parts.Count == 0 ? "CAD 中可查看此图块" : null;
                }
                catch (Exception) { _preview.Error = "无法读取图块预览"; }
            }
            _pickBase.IsEnabled = _preview.Parts?.Count > 0;
            SetPicking(false);
            UpdateBaseMarker(row);
        }

        private void UpdateOriginalName(Row row)
        {
            _originalName.Text = row == null || row.Name == row.BlockName ? "" : "原块名  " + row.Name;
        }

        private void SetPicking(bool active)
        {
            _pickingBase = active;
            _preview.Cursor = active ? Cursors.Cross : Cursors.Arrow;
            _pickBase.Content = active ? "取消拾取" : "在预览中拾取";
            _form.PreviewHint.Text = active ? "在预览中点击新基点，Z 偏移可单独填写。"
                : _preview.Parts?.Count > 0 ? "十字标记为当前插入基点。" : "";
        }

        private static string FormatOffset(double value) => value.ToString("G12", CultureInfo.CurrentCulture);

        private void SetOffsetTexts(string x, string y, string z)
        {
            _loadingProperties = true;
            try { _offsets[0].Text = x; _offsets[1].Text = y; _offsets[2].Text = z; }
            finally { _loadingProperties = false; }
            EditProperties();
        }

        private void EditProperties()
        {
            if (_loadingProperties || !(_table.SelectedItem is Row row)) return;
            row.Edit(_blockName.Text, _saveName.Text, _offsets.Select(field => field.Text).ToArray());
            ValidateRows();
            UpdateOriginalName(row);
            _propertyError.Text = row.Problem ?? "";
            UpdateBaseMarker(row);
            UpdateCount();
        }

        private void UpdateBaseMarker(Row row)
        {
            var origin = _preview.ReferenceOrigin;
            _preview.SelectedOrigin = origin.HasValue && row != null && row.TryOffset(out var offset)
                ? origin.Value + new Vector(offset.X, offset.Y) : origin;
            _preview.InvalidateVisual();
        }

        private void ValidateRows()
        {
            var pending = _rows.Where(row => !row.Stored).ToList();
            var names = new HashSet<string>(pending.GroupBy(row => row.SaveNameKey, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Key != null && group.Count() > 1).Select(group => group.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var row in pending)
            {
                var problem = row.InputProblem;
                if (problem == null && _existing.Contains(row.SaveNameKey)) problem = "图库已有同名 DWG，请修改保存名称。";
                if (problem == null && names.Contains(row.SaveNameKey)) problem = "列表中有重复的保存名称，请修改。";
                row.SetProblem(problem);
            }
        }

        private void UpdateCount()
        {
            if (_updatingChecks || _saving) return;
            var count = _rows.Count(row => row.Include);
            _count.Text = $"已勾选 {count:N0} / {_rows.Count:N0} 个图块";
            _form.ClearChecks.IsEnabled = count > 0;
            _save.IsEnabled = count > 0 && !_rows.Any(row => row.Include && row.Problem != null);
        }

        private async System.Threading.Tasks.Task SaveAsync()
        {
            if (_saving || !_save.IsEnabled) return;
            _saving = true;
            SetPicking(false);
            _properties.IsEnabled = false;
            _form.SourceActions.IsEnabled = _form.ListActions.IsEnabled = _table.IsEnabled = _close.IsEnabled = false;
            _save.IsEnabled = false;
            var failures = new List<string>();
            var saved = 0;
            try
            {
                var pending = _rows.Where(row => row.Include).ToList();
                for (var index = 0; index < pending.Count; index++)
                {
                    var row = pending[index];
                    _status.Text = $"正在收录 {index + 1} / {pending.Count} · {row.Name}";
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    ExternalCadFolders.RequireDirectory(_root, _folder);
                    try
                    {
                        row.TryOffset(out var offset);
                        row.Block.Save(_source, _folder, row.SaveNameKey, row.BlockName, offset);
                        _existing.Add(row.SaveNameKey);
                        row.SetStored();
                        saved++;
                        Saved++;
                    }
                    catch (Exception error)
                    {
                        failures.Add(row.Name + " · " + error.Message);
                    }
                }
            }
            catch (Exception error) { failures.Add(error.Message); }
            finally
            {
                _saving = false;
                _form.SourceActions.IsEnabled = _form.ListActions.IsEnabled = _table.IsEnabled = _close.IsEnabled = true;
                _properties.IsEnabled = _table.SelectedItem is Row row && !row.Stored;
                _status.Text = "本次已收录 " + saved + " 个图块。" + (failures.Count == 0 ? "" : "\n" + string.Join("\n", failures));
                RefreshView();
                UpdateCount();
            }
        }

        private sealed class Row : INotifyPropertyChanged
        {
            internal Row(ExternalCadBlockCapture block, string name)
            {
                Block = block;
                Edit(block.Name, name, new[] { "0", "0", "0" });
            }

            internal readonly ExternalCadBlockCapture Block;
            public string Name => Block.Name;
            public string BlockName { get; private set; }
            public string SaveName { get; private set; }
            public string SaveAlias => string.Equals(SaveName, BlockName, StringComparison.Ordinal) ? "" : SaveName;
            public string Status => Stored ? "已收录" : Problem != null ? "请检查" : Include ? "已勾选" : "待收录";
            public bool Available => !Stored && (Problem == null || Include);
            internal bool Stored { get; private set; }
            public string Problem { get; private set; }
            internal string InputProblem { get; private set; }
            internal string SaveNameKey { get; private set; }
            internal string[] OffsetText { get; private set; }
            private bool _include;
            public bool Include { get => _include; set => SetIncluded(value); }
            public event PropertyChangedEventHandler PropertyChanged;

            internal void SetIncluded(bool include)
            {
                if (include && (Stored || Problem != null) || include == _include) return;
                _include = include;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Include)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Available)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            }

            internal void Edit(string blockName, string name, string[] offset)
            {
                BlockName = blockName;
                SaveName = name;
                OffsetText = offset;
                SaveNameKey = InputProblem = null;
                try
                {
                    SaveNameKey = ExternalCadBlockCapture.ValidateFileName(name);
                    ExternalCadBlockCapture.ValidateBlockName(blockName);
                    if (!TryOffset(out _)) throw new InvalidOperationException("请输入有效的 X、Y、Z 基点偏移。");
                }
                catch (InvalidOperationException error) { InputProblem = error.Message; }
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BlockName)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SaveName)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SaveAlias)));
            }

            internal bool TryOffset(out Vector3d offset)
            {
                offset = default;
                if (!Read(OffsetText[0], out var x) || !Read(OffsetText[1], out var y) || !Read(OffsetText[2], out var z)) return false;
                offset = new Vector3d(x, y, z);
                return true;

                bool Read(string text, out double value) => (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                    || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && !double.IsNaN(value) && !double.IsInfinity(value);
            }

            internal void SetStored()
            {
                Stored = true;
                SetIncluded(false);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            }

            internal void SetProblem(string problem)
            {
                if (Problem == problem) return;
                Problem = problem;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Available)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Problem)));
            }
        }
    }

    internal sealed partial class ExternalCadBlockCaptureForm : UserControl
    {
        internal ExternalCadBlockCaptureForm() => InitializeComponent();
    }
}
