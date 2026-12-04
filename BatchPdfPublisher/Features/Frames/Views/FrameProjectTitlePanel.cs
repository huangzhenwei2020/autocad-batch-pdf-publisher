using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Autodesk.AutoCAD.ApplicationServices;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;

namespace BatchPdfPublisher.Views
{
    internal sealed class FrameProjectTitlePanel : DockPanel
    {
        private static string SettingsPath => UserDataPaths.SettingsFile("frame-project-title.settings");
        private readonly Document _document;
        private readonly ComboBox _scope = new ComboBox { DisplayMemberPath = "Caption" };
        private readonly ComboBox _end = new ComboBox { DisplayMemberPath = "FloorName", MinWidth = 76 };
        private readonly ScrollViewer _fieldList;
        private readonly Panel _values;
        private readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 3, 3, 0) };
        private Button _mappingButton;
        private FrameProjectTitle _title;
        private FrameDefinition _frame;
        private IReadOnlyList<FrameTitleAttribute> _attributes = Array.Empty<FrameTitleAttribute>();
        private string _projectId, _scopeKey, _error, _selectedIdentity;
        private bool _loading;
        private readonly bool _useFieldCards;
        internal Action ProjectManagerClosed { get; set; }

        internal FrameProjectTitlePanel(Document document, bool showMappings = false, string heading = "项目信息", double cardSpacing = 6)
        {
            _document = document;
            _useFieldCards = showMappings;
            ClipToBounds = !_useFieldCards;
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var manager = new Button { Content = "项目管理", HorizontalAlignment = HorizontalAlignment.Right };
            if (_useFieldCards) BppIcons.SetKind(manager, "Gear");
            SetDock(manager, Dock.Right);
            manager.Click += (sender, args) => OpenProjectManager();
            header.Children.Add(manager);
            header.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) });
            var selectors = new DockPanel();
            SetDock(_end, Dock.Right);
            _end.ToolTip = "楼层范围的终点";
            _scope.ToolTip = "选择工程、子项目、楼栋或起始楼层";
            System.Windows.Automation.AutomationProperties.SetName(_scope, "出图范围");
            System.Windows.Automation.AutomationProperties.SetName(_end, "截止楼层");
            selectors.Children.Add(_end);
            selectors.Children.Add(_scope);
            if (showMappings)
            {
                selectors.SizeChanged += (sender, args) =>
                {
                    SetDock(_end, args.NewSize.Width < 240 ? Dock.Bottom : Dock.Right);
                };
            }
            _state.SetResourceReference(TextBlock.ForegroundProperty, "BppMuted");
            _fieldList = new ScrollViewer
            {
                MaxHeight = _useFieldCards ? 102 : 116,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _values = _useFieldCards ? (Panel)new UniformGrid { Columns = 3 } : new StackPanel();
            _fieldList.Content = _values;
            if (showMappings) Children.Add(BuildCards(header, selectors, cardSpacing));
            else
            {
                SetDock(header, Dock.Top);
                SetDock(selectors, Dock.Top);
                SetDock(_state, Dock.Bottom);
                Children.Add(header);
                Children.Add(selectors);
                Children.Add(_state);
                Children.Add(_fieldList);
            }
            _scope.SelectionChanged += (sender, args) =>
            {
                if (_loading) return;
                LoadEnd(null);
                Render();
            };
            _end.SelectionChanged += (sender, args) => { if (!_loading) Render(); };
            Visibility = Visibility.Collapsed;
        }

        private Grid BuildCards(DockPanel header, DockPanel selectors, double spacing)
        {
            var project = new StackPanel();
            project.Children.Add(header);
            var scopeLabel = Cell("出图范围", muted: true);
            scopeLabel.Margin = new Thickness(3, spacing, 3, 0);
            project.Children.Add(scopeLabel);
            project.Children.Add(selectors);
            project.Children.Add(_state);

            var values = new DockPanel();
            var titleRow = new DockPanel { Margin = new Thickness(0, 0, 0, spacing) };
            _mappingButton = new Button { Content = "属性对应…", IsEnabled = false };
            _mappingButton.Click += (sender, args) => OpenMappings();
            SetDock(_mappingButton, Dock.Right);
            titleRow.Children.Add(_mappingButton);
            var title = Cell("标题栏预填");
            title.FontWeight = FontWeights.SemiBold;
            title.Margin = new Thickness(3, 0, 3, 0);
            titleRow.Children.Add(title);
            SetDock(titleRow, Dock.Top);
            values.Children.Add(titleRow);
            values.Children.Add(_fieldList);

            var cards = new Grid();
            cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(spacing) });
            cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            cards.Children.Add(MakeCard(project, spacing, "TkkProjectCard"));
            var titleCard = MakeCard(values, spacing, "TkkTitleCard");
            Grid.SetColumn(titleCard, 2);
            cards.Children.Add(titleCard);
            return cards;
        }

        private static Border MakeCard(UIElement child, double spacing, string name)
        {
            var card = new Border
            {
                Name = name, Child = child, Padding = new Thickness(spacing),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6)
            };
            card.SetResourceReference(Border.BackgroundProperty, "BppSurface");
            card.SetResourceReference(Border.BorderBrushProperty, "BppBorder");
            return card;
        }

        internal void SetFrame(FrameDefinition frame, string legacyScope = null, bool reload = false,
            IReadOnlyList<FrameTitleAttribute> recoveredAttributes = null)
        {
            if (!reload && ReferenceEquals(_frame, frame)) return;
            var previous = _selectedIdentity;
            _frame = frame;
            _error = null;
            _title = null;
            Visibility = frame == null ? Visibility.Collapsed : Visibility.Visible;
            if (frame == null) return;
            try
            {
                var title = new FrameProjectTitle(frame);
                var projectId = ProjectSyncProjectionStore.ProjectId(title.Project);
                if (_projectId != null && _projectId != projectId && ProjectManagerClosed == null)
                    throw new InvalidOperationException("当前工程已切换，请重新打开出图窗口。");
                _scopeKey = "Scope." + projectId;
                var identity = (_projectId == projectId ? previous : null)
                    ?? BppSettings.Value(BppSettings.Read(SettingsPath), _scopeKey, legacyScope ?? "");
                _projectId = projectId;
                _attributes = recoveredAttributes ?? ReadAttributes(frame);
                _attributes = _attributes.Where(item => !FrameCreationService.IsReservedTitleTag(frame, item.Tag)).ToList();
                _title = title;
                _loading = true;
                try { _scope.ItemsSource = title.Scopes; }
                finally { _loading = false; }
                SelectScope(identity);
                return;
            }
            catch (Exception error)
            {
                _title = null;
                _error = error.Message;
            }
            Render();
        }

        internal void SelectScope(string identity)
        {
            if (_title == null) return;
            _loading = true;
            try
            {
                _scope.SelectedItem = _title.Scopes.FirstOrDefault(item => item.Identity == identity ||
                    item.FloorId != null && (identity ?? "").StartsWith(item.Identity + "/to/", StringComparison.Ordinal)) ?? _title.Scopes[0];
            }
            finally { _loading = false; }
            LoadEnd(identity);
            Render();
        }

        private IReadOnlyList<FrameTitleAttribute> ReadAttributes(FrameDefinition frame)
        {
            if (_document == null) return FrameTemplateStore.ReadTitleAttributes(null, frame, allowRecovery: false);
            using (_document.LockDocument())
                return FrameTemplateStore.ReadTitleAttributes(_document, frame, allowRecovery: false);
        }

        internal FrameProjectTitle Capture()
        {
            if (_frame == null) return null;
            if (_title == null) throw new InvalidOperationException(_error ?? "图框资料尚未加载。");
            _title.VerifyCurrent();
            return _title;
        }

        internal void RememberScope()
        {
            if (_title == null) return;
            var settings = BppSettings.Read(SettingsPath);
            settings[_scopeKey] = _title.Scope.Identity;
            BppSettings.Save(SettingsPath, settings);
        }

        private void OpenProjectManager()
        {
            try
            {
                ProjectWorkspaceCad.ShowForFrame(Window.GetWindow(this), _title?.Scope?.Identity);
                if (ProjectManagerClosed == null) SetFrame(_frame, reload: true);
                else ProjectManagerClosed();
            }
            catch (Exception error) { _state.Text = error.Message; }
        }

        private void OpenMappings()
        {
            SetFrame(_frame, reload: true, recoveredAttributes: _attributes);
            if (_title == null || _attributes.Count == 0) return;
            if (FrameProjectTitleMappingsDialog.Show(Window.GetWindow(this), _title, _frame, _attributes))
                Render();
        }

        private void LoadEnd(string identity)
        {
            _loading = true;
            try
            {
                var start = _scope.SelectedItem as ProjectDrawingScope;
                var endings = new List<ProjectDrawingScope> { new ProjectDrawingScope { FloorName = "仅此层" } };
                if (start?.FloorId != null)
                    endings.AddRange(_title.Scopes.Where(item => item.Building == start.Building && item.FloorId != null)
                        .SkipWhile(item => item != start).Skip(1));
                _end.ItemsSource = endings;
                _end.SelectedItem = endings.FirstOrDefault(item => item.FloorId != null &&
                    start.Identity + "/to/" + item.FloorId == identity) ?? endings[0];
                _end.Visibility = endings.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { _loading = false; }
        }

        private void Render()
        {
            _values.Children.Clear();
            if (_mappingButton != null)
            {
                _mappingButton.IsEnabled = _title != null && _attributes.Count != 0 && _title.Workspace.Fields.Count != 0;
                _mappingButton.ToolTip = _mappingButton.IsEnabled
                    ? "设置项目类目与当前图框的 CAD 属性对应"
                    : "当前项目或图框没有可对应的属性";
            }
            _scope.IsEnabled = _title != null;
            if (_title == null) { _state.Text = _error ?? ""; return; }
            var start = (ProjectDrawingScope)_scope.SelectedItem;
            var end = _end.SelectedItem as ProjectDrawingScope;
            _title.Scope = end?.FloorId == null ? start : new ProjectDrawingScope
            {
                Group = start.Group, Building = start.Building, FloorId = start.FloorId,
                FloorName = start.FloorName + "～" + end.FloorName, EndFloorId = end.FloorId
            };
            _selectedIdentity = _title.Scope.Identity;
            _scope.ToolTip = _title.Scope.Caption ?? start.Caption;
            _end.ToolTip = end?.FloorId == null ? "楼层范围的终点" : end.FloorName;
            _title.Values.Clear();
            _title.ConfirmedTags.Clear();
            var fields = _title.Workspace.Fields.Select(field => new
            {
                Field = field, Text = field.Read(_title.Project.Name, _title.Scope),
                Tag = _title.TagFor(field, _frame, _attributes)
            }).ToList();
            var duplicates = new HashSet<string>(fields.Where(item => !string.IsNullOrWhiteSpace(item.Tag))
                .GroupBy(item => item.Tag, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1)
                .Select(group => group.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var item in fields)
            {
                var target = _attributes.FirstOrDefault(attribute => string.Equals(attribute.Tag, item.Tag, StringComparison.OrdinalIgnoreCase));
                var display = item.Text;
                var status = "";
                if (item.Tag == "") status = "不写入";
                else if (target == null) status = "无对应属性";
                else if (duplicates.Contains(item.Tag)) status = "属性对应重复";
                else if (string.IsNullOrWhiteSpace(item.Text))
                {
                    status = "沿用模板";
                    display = target.Original;
                }
                else
                {
                    _title.Values[target.Tag] = item.Text;
                    _title.ConfirmedTags[target.Tag] = target.Multiline ? "multiline" : "single";
                    if (!target.Multiline)
                        display = display.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
                }
                AddRow(item.Field, display, status);
            }
            _state.Text = fields.Count == 0 ? _title.Project.Name + " · 尚未配置图框类目" : _title.Project.Name;
        }

        private void AddRow(ProjectDrawingField field, string value, string status)
        {
            var display = string.IsNullOrWhiteSpace(value) ? "未填写" : value.Replace("\r\n", " ").Replace('\n', ' ');
            if (_useFieldCards)
            {
                var title = Cell(field.Name, muted: true);
                if (!string.IsNullOrWhiteSpace(status))
                {
                    title.ToolTip = field.Name + " · " + status;
                }
                var body = new StackPanel { Margin = new Thickness(3, 5, 5, 5) };
                body.Children.Add(title);
                var text = Cell(display, string.IsNullOrWhiteSpace(status) ? value : display + " · " + status);
                text.FontWeight = FontWeights.SemiBold;
                text.Margin = new Thickness(0, 2, 0, 0);
                if (!string.IsNullOrWhiteSpace(status))
                    text.Foreground = System.Windows.Media.Brushes.Khaki;
                body.Children.Add(text);
                _values.Children.Add(body);
                return;
            }
            var row = new Grid { Margin = new Thickness(3, 1, 3, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
            row.Children.Add(Cell(field.Name, muted: true));
            var content = Cell(display, value);
            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            if (!string.IsNullOrWhiteSpace(status))
            {
                var note = Cell(status, muted: true);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(note, 2);
                row.Children.Add(note);
            }
            _values.Children.Add(row);
        }

        private static TextBlock Cell(string text, string tooltip = null, bool muted = false)
        {
            var cell = new TextBlock { Text = text, ToolTip = tooltip ?? text, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            if (muted) cell.SetResourceReference(TextBlock.ForegroundProperty, "BppMuted");
            return cell;
        }

    }
}
