using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;

namespace BatchPdfPublisher.Views
{
    public partial class ProjectWorkspaceWindow : Window
    {
        private readonly PublishPlanStore _store = new PublishPlanStore();
        private readonly Func<Window, Task<string>> _pickText;
        private readonly Func<ProjectProfile, Task<bool>> _activate;
        private readonly Action<Window> _hostSettings;
        private List<ProjectProfile> _projects;
        private ProjectProfile _project;
        private ProjectDrawingWorkspace _workspace;
        private string _folder, _activeName;
        private bool _loading, _dirty, _busy, _filesLoaded;

        internal ProjectWorkspaceWindow(Func<Window, Task<string>> pickText = null,
            Func<ProjectProfile, Task<bool>> activate = null, Action<Window> hostSettings = null,
            string initialName = null, string hostSettingsTitle = "发布设置…")
        {
            _pickText = pickText;
            _activate = activate;
            _hostSettings = hostSettings;
            _loading = true;
            InitializeComponent();
            Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width));
            Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height));
            HostSettings.Visibility = _hostSettings == null ? Visibility.Collapsed : Visibility.Visible;
            HostSettings.Content = hostSettingsTitle;
            ReloadProjects(initialName);
        }

        private ProjectProfile FindProject(string name) => _projects.FirstOrDefault(project =>
            string.Equals(project.Name, name, StringComparison.OrdinalIgnoreCase));

        private void ReloadProjects(string name)
        {
            _projects = _store.LoadProjects(false);
            _activeName = FindProject(_store.LoadActiveProjectName())?.Name ?? _projects.First().Name;
            LoadProject(FindProject(name) ?? FindProject(_activeName));
            RefreshProjectList();
        }

        private void LoadProject(ProjectProfile project)
        {
            var folder = _store.GetProjectFolder(project);
            var workspace = BuildingModelCatalog.ReadProjectWorkspace(folder);
            var models = workspace.Buildings.Any(building => building.ModelId != null) ? BuildingModelCatalog.List(folder) : null;
            var companies = _store.LoadCompanyFrameLibraries();
            companies.Insert(0, new CompanyFrameLibrary { Id = "", Name = "仅使用本项目登记" });
            var companyId = project.CompanyFrameLibraryId ?? "";
            if (!companies.Any(company => company.Id == companyId))
                companies.Add(new CompanyFrameLibrary { Id = companyId, Name = "本机缺少已选公司图框库" });
            _loading = true;
            try
            {
                _project = project;
                _folder = folder;
                _workspace = workspace;
                _models = models;
                _storeys.Clear();
                _filesLoaded = false;
                ProjectTitle.Text = ProjectName.Text = project.Name;
                FolderBox.Text = folder;
                CompanyBox.ItemsSource = companies;
                CompanyBox.SelectedValue = companyId;
                RefreshHeader();
                RefreshTree(null);
                RefreshScopes();
                Files.ItemsSource = null;
                FilesTitle.Text = "项目文件";
                SetDirty(false);
            }
            finally { _loading = false; }
            if (Pages.SelectedIndex == 2) LoadFiles();
        }

        private void RefreshHeader()
        {
            var active = string.Equals(_project.Name, _activeName, StringComparison.OrdinalIgnoreCase);
            ProjectState.Text = active ? "●  当前项目" : "正在查看";
            ActivateButton.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshProjectList()
        {
            _loading = true;
            var query = SearchBox.Text.Trim();
            ProjectList.ItemsSource = _projects.Where(project =>
                project.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            ProjectList.SelectedItem = _project;
            _loading = false;
        }

        private void Search_Changed(object sender, TextChangedEventArgs args)
        {
            if (!_loading && _projects != null) RefreshProjectList();
        }

        private void Project_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (_loading || _busy || !(ProjectList.SelectedItem is ProjectProfile project) || project == _project) return;
            if (!LeaveDraft()) { RefreshProjectList(); return; }
            try { LoadProject(project); }
            catch (Exception error) { RefreshProjectList(); Status.Text = error.Message; }
        }

        private void SetDirty(bool dirty)
        {
            _dirty = dirty;
            SaveButton.IsEnabled = DiscardButton.IsEnabled = dirty;
            Status.Text = dirty ? "有未保存的修改" : "项目资料已保存";
        }

        private bool LeaveDraft()
        {
            if (!_dirty) return true;
            switch (MessageBox.Show(this, "保存「" + _project.Name + "」的修改吗？\n选择「否」将放弃本次修改。", Title,
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes))
            {
                case MessageBoxResult.Yes: return Save();
                case MessageBoxResult.No: return true;
                default: return false;
            }
        }

        protected override void OnClosing(CancelEventArgs args)
        {
            args.Cancel = _busy || !LeaveDraft();
            base.OnClosing(args);
        }

        private bool Save()
        {
            try
            {
                var projects = _store.LoadProjects(false);
                var selected = projects.FirstOrDefault(project => string.Equals(project.Name, _project.Name, StringComparison.OrdinalIgnoreCase));
                if (selected == null || !string.Equals(_store.GetProjectFolder(selected), _folder, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("工程已改名或迁移，请重开项目管理。");
                BuildingModelCatalog.SaveProjectWorkspace(_folder, _workspace);
                var companyId = CompanyBox.SelectedValue as string;
                if (!string.Equals(companyId ?? "", selected.CompanyFrameLibraryId ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    selected.CompanyFrameLibraryId = string.IsNullOrEmpty(companyId) ? null : companyId;
                    _store.SaveProjects(projects);
                    _project.CompanyFrameLibraryId = selected.CompanyFrameLibraryId;
                }
                SetDirty(false);
                return true;
            }
            catch (Exception error) { Status.Text = "保存失败 · " + error.Message; return false; }
        }

        private void Save_Click(object sender, RoutedEventArgs args) => Save();
        private void Company_Changed(object sender, SelectionChangedEventArgs args) { if (!_loading && _workspace != null) SetDirty(true); }
        private void Discard_Click(object sender, RoutedEventArgs args)
        {
            try { LoadProject(_project); Status.Text = "已放弃本次修改"; }
            catch (Exception error) { Status.Text = error.Message; }
        }

        private async void Activate_Click(object sender, RoutedEventArgs args)
        {
            try
            {
                _busy = true;
                IsEnabled = false;
                if (_activate != null && !await _activate(_project)) return;
                _store.SetActiveProject(_project.Name);
                _activeName = _project.Name;
                RefreshHeader();
            }
            catch (Exception error) { Status.Text = error.Message; }
            finally { IsEnabled = true; _busy = false; }
        }

        private void NewProject_Click(object sender, RoutedEventArgs args)
        {
            if (!LeaveDraft()) return;
            var name = new TextBox();
            var folder = new TextBox();
            var panel = new StackPanel();
            panel.Children.Add(Labeled("项目列表名称", name));
            var row = new DockPanel();
            var browse = ActionButton("选择文件夹", () =>
            {
                using (var picker = new System.Windows.Forms.FolderBrowserDialog())
                    if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK) folder.Text = picker.SelectedPath;
            });
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(folder);
            panel.Children.Add(Labeled("工程文件夹（留空使用默认位置）", row));
            if (!EditDialog("新建项目", panel, "创建", () => !string.IsNullOrWhiteSpace(name.Text) &&
                FindProject(name.Text.Trim()) == null, "请输入尚未使用的项目名称。")) return;
            try
            {
                var project = _store.CreateProject(name.Text, folder.Text, activate: false);
                SearchBox.Clear();
                ReloadProjects(project.Name);
            }
            catch (Exception error) { Status.Text = error.Message; }
        }

        private void HostSettings_Click(object sender, RoutedEventArgs args)
        {
            if (!LeaveDraft()) return;
            try { _hostSettings?.Invoke(this); ReloadProjects(_project.Name); }
            catch (Exception error) { Status.Text = error.Message; }
        }
        private void Pages_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (_loading || _workspace == null || args.Source != Pages) return;
            if (Pages.SelectedIndex == 0) RefreshScopes();
            else if (Pages.SelectedIndex == 2) LoadFiles();
        }
        private void OpenFiles_Click(object sender, RoutedEventArgs args) => Pages.SelectedIndex = 2;
        private void OpenStructure_Click(object sender, RoutedEventArgs args) => Pages.SelectedIndex = 1;

        private async void LoadFiles()
        {
            if (_filesLoaded) return;
            _filesLoaded = true;
            var project = _project;
            FilesTitle.Text = "正在读取项目文件…";
            try
            {
                var files = await Task.Run(() => new ProjectManagementService().ListFiles(project));
                if (_project != project) return;
                Files.ItemsSource = files;
                FilesTitle.Text = "项目文件 · " + files.Count;
            }
            catch (Exception error) { if (_project == project) FilesTitle.Text = error.Message; }
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs args)
        {
            try
            {
                if (!Directory.Exists(_folder)) { Status.Text = "工程文件夹不存在。"; return; }
                Process.Start(new ProcessStartInfo(_folder) { UseShellExecute = true });
            }
            catch (Exception error) { Status.Text = error.Message; }
        }

        private string AskName(string title, string caption)
        {
            var input = new TextBox();
            return EditDialog(title, Labeled(caption, input), "添加",
                () => !string.IsNullOrWhiteSpace(input.Text), "请输入名称。") ? input.Text.Trim() : null;
        }

        private bool EditDialog(string title, FrameworkElement body, string action, Func<bool> valid, string error)
        {
            var dialog = new Window
            {
                Title = title, Width = 575, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = FontFamily,
                FontSize = FontSize, Background = Brushes.White, ShowInTaskbar = false
            };
            dialog.Resources.MergedDictionaries.Add(Resources);
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(body);
            var note = new TextBlock { Foreground = Brushes.DarkRed, Margin = new Thickness(0, 7, 0, 0), TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(note);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            buttons.Children.Add(new Button { Content = "取消", IsCancel = true });
            var apply = new Button { Content = action, Style = (Style)Resources["Primary"], Margin = new Thickness(7, 0, 0, 0), IsDefault = true };
            apply.Click += (s, e) => { if (valid()) dialog.DialogResult = true; else note.Text = error; };
            buttons.Children.Add(apply);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            return dialog.ShowDialog() == true;
        }

        private static StackPanel Labeled(string label, UIElement control)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 8, 11) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5) });
            panel.Children.Add(control);
            return panel;
        }
        private static Button ActionButton(string text, Action action)
        {
            var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 6) };
            button.Click += (sender, args) => action();
            return button;
        }
        private static void AddColumn(Grid grid, UIElement element, int column)
        {
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
    }
}
