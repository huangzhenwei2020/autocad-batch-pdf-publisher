using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using BatchPdfPublisher.Views;

namespace BatchPdfPublisher.ViewModels
{
    public enum SheetSortMode
    {
        Custom,
        SheetNumberAscending,
        SheetNumberDescending,
        SheetNameAscending,
        SheetNameDescending,
        SourceFileAscending,
        LayoutsBeforeModel,
        PageNumberAscending,
        PageNumberDescending
    }

    public sealed class PublisherViewModel : INotifyPropertyChanged, IDisposable
    {
        public SheetSortMode CurrentSheetSort { get; private set; } = SheetSortMode.PageNumberAscending;
        private readonly DrawingScanner _scanner = new DrawingScanner();
        private readonly PublishPlanStore _store = new PublishPlanStore();
        private readonly PrintRangePreviewService _preview = new PrintRangePreviewService();
        private readonly PdfPublisherService _publisher = new PdfPublisherService();
        private string _selectedBuilding;
        private SheetItem _selectedSheet;
        private FrameDefinition _selectedFrame;
        private ProjectProfile _selectedProject;
        private FrameScanSource _selectedFrameScanSource;
        private string _newProjectName = "新工程";
        private string _plotStyle;
        private string _marginMode;
        private string _outputDirectory;
        private bool _outputNextToCadFile;
        private bool _includeProjectNameInFileName = true;
        private bool _includeBuildingNameInFileName = true;
        private bool _overwriteExistingPdf;
        private bool _scanModelSpace = true;
        private bool _scanAllLayouts = true;
        private bool _mergeByBuilding;
        private bool _previewEnabled;
        private string _status = "请先录入图框，再扫描当前图纸。";
        private int _publishProgressValue;
        private int _publishProgressMaximum = 1;
        private int _scanProgressValue;
        private int _scanProgressMaximum = 1;
        private bool _isScanning;
        private bool _isPublishing;
        private readonly System.Collections.Generic.HashSet<string> _cadFilesBeingOpened =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private SheetItem _previewErrorSheet;
        private bool _loadingProject;

        public PublisherViewModel()
        {
            Projects = new ObservableCollection<ProjectProfile>(_store.LoadProjects());
            Frames = new ObservableCollection<FrameDefinition>(_store.LoadFrames());
            Sheets = new ObservableCollection<SheetItem>();
            Buildings = new ObservableCollection<string>();
            CadFiles = new ObservableCollection<CadFileItem>();
            PublishBuildings = new ObservableCollection<BuildingPublishItem>();
            AvailablePlotStyles = new ObservableCollection<string>();
            SheetView = CollectionViewSource.GetDefaultView(Sheets);
            SheetView.Filter = x => string.IsNullOrEmpty(SelectedBuilding) || ((SheetItem)x).Building == SelectedBuilding;
            ScanCommand = new RelayCommand(ScanCurrentDrawing);
            RegisterFrameCommand = new RelayCommand(StartFrameRegistration);
            EditFrameCommand = new RelayCommand(EditSelectedFrame, () => SelectedFrame != null);
            RemoveFrameCommand = new RelayCommand(RemoveSelectedFrame, () => SelectedFrame != null);
            MoveUpCommand = new RelayCommand(() => Move(-1), () => CanMove(-1));
            MoveDownCommand = new RelayCommand(() => Move(1), () => CanMove(1));
            SaveFrameLibraryCommand = new RelayCommand(() => { _store.SaveFrames(Frames.ToList()); Status = "图框库已保存。"; });
            SaveProjectCommand = new RelayCommand(SaveCurrentProject);
            NewProjectCommand = new RelayCommand(CreateProject);
            RefreshPlotStylesCommand = new RelayCommand(RefreshPlotStyles);
            SaveFavoritePlotStyleCommand = new RelayCommand(SaveFavoritePlotStyle, () => !string.IsNullOrWhiteSpace(PlotStyle));
#if ACAD_R19
            PublishCommand = new RelayCommand(PublishPdf, () => Sheets.Count > 0);
#else
            PublishCommand = new RelayCommand(async () => await PublishPdfAsync(), () => Sheets.Count > 0);
#endif
            PublishPlanStore.FramesChanged += ReloadFrames;

            var activeName = _store.LoadActiveProjectName();
            SelectedProject = Projects.FirstOrDefault(x => string.Equals(x.Name, activeName, StringComparison.OrdinalIgnoreCase)) ?? Projects.FirstOrDefault();
            RefreshPlotStyles();
            if (!string.IsNullOrWhiteSpace(PublishPlanStore.LastRecoveryNotice))
                Status = "数据恢复提醒：" + PublishPlanStore.LastRecoveryNotice;
        }

        public ObservableCollection<ProjectProfile> Projects { get; }
        public ObservableCollection<FrameDefinition> Frames { get; }
        public List<FrameScanSource> FrameScanSources { get; private set; }
        public FrameScanSource SelectedFrameScanSource
        {
            get => _selectedFrameScanSource;
            set
            {
                if (value == null || ReferenceEquals(value, _selectedFrameScanSource)) return;
                _selectedFrameScanSource = value;
                OnPropertyChanged();
            }
        }

        public void RefreshFrameScanSources(bool reset = false)
        {
            var selectedId = reset ? null : SelectedFrameScanSource?.CompanyId;
            try { FrameScanSources = _store.GetFrameScanSources(_selectedProject); }
            catch (System.Exception error)
            {
                FrameScanSources = new List<FrameScanSource>
                {
                    new FrameScanSource(null, "跟随项目设置"),
                    new FrameScanSource(string.Empty, "仅扫描本项目图框")
                };
                Status = "公司图框库读取失败：" + error.Message;
            }
            OnPropertyChanged(nameof(FrameScanSources));
            SelectedFrameScanSource = FrameScanSources.FirstOrDefault(source => source.CompanyId == selectedId) ?? FrameScanSources[0];
        }

        public List<FrameDefinition> GetScanFrames(FrameScanSource source) =>
            _store.ResolveScanFrames(_selectedProject, source?.CompanyId);
        public ObservableCollection<SheetItem> Sheets { get; }
        public ObservableCollection<string> Buildings { get; }
        public ObservableCollection<CadFileItem> CadFiles { get; }
        public ObservableCollection<BuildingPublishItem> PublishBuildings { get; }
        public ObservableCollection<string> AvailablePlotStyles { get; }
        public ICollectionView SheetView { get; }
        public ICommand ScanCommand { get; }
        public ICommand RegisterFrameCommand { get; }
        public ICommand EditFrameCommand { get; }
        public ICommand RemoveFrameCommand { get; }
        public ICommand MoveUpCommand { get; }
        public ICommand MoveDownCommand { get; }
        public ICommand SaveFrameLibraryCommand { get; }
        public ICommand SaveProjectCommand { get; }
        public ICommand NewProjectCommand { get; }
        public ICommand RefreshPlotStylesCommand { get; }
        public ICommand SaveFavoritePlotStyleCommand { get; }
        public ICommand PublishCommand { get; }
        public int PublishProgressValue { get => _publishProgressValue; private set { _publishProgressValue = value; OnPropertyChanged(); } }
        public int PublishProgressMaximum { get => _publishProgressMaximum; private set { _publishProgressMaximum = value; OnPropertyChanged(); } }
        public int ScanProgressValue { get => _scanProgressValue; private set { _scanProgressValue = value; OnPropertyChanged(); } }
        public int ScanProgressMaximum { get => _scanProgressMaximum; private set { _scanProgressMaximum = value; OnPropertyChanged(); } }
        public bool IsScanning { get => _isScanning; private set { _isScanning = value; OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); } }
        public bool IsPublishing { get => _isPublishing; private set { _isPublishing = value; OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); } }

        public ProjectProfile SelectedProject
        {
            get => _selectedProject;
            set
            {
                if (ReferenceEquals(_selectedProject, value) || value == null) return;
                SaveCurrentProject();
                _selectedProject = value;
                _store.SetActiveProject(value.Name);
                LoadProjectIntoEditor(value);
                ProjectAutoSaveService.ApplyInterval(GetProjectAutoSaveMinutes(value));
                OnPropertyChanged();
                RefreshPlotStyles();
                Status = "已切换到工程：" + value.Name;
            }
        }

        public string NewProjectName { get => _newProjectName; set { _newProjectName = value; OnPropertyChanged(); } }
        public FrameDefinition SelectedFrame { get => _selectedFrame; set { _selectedFrame = value; OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); } }
        public string PlotStyle { get => _plotStyle; set { _plotStyle = value; if (!_loadingProject && _selectedProject != null) _selectedProject.PlotStyle = value; OnPropertyChanged(); } }
        public string MarginMode { get => _marginMode; set { _marginMode = value; if (!_loadingProject && _selectedProject != null) _selectedProject.MarginMode = value; OnPropertyChanged(); } }
        public string OutputDirectory { get => _outputDirectory; set { _outputDirectory = value; if (!_loadingProject && _selectedProject != null) _selectedProject.OutputDirectory = value; OnPropertyChanged(); } }
        public bool OutputNextToCadFile { get => _outputNextToCadFile; set { _outputNextToCadFile = value; if (!_loadingProject && _selectedProject != null) _selectedProject.OutputNextToCadFile = value; OnPropertyChanged(); } }
        public bool IncludeProjectNameInFileName { get => _includeProjectNameInFileName; set { _includeProjectNameInFileName = value; if (!_loadingProject && _selectedProject != null) _selectedProject.IncludeProjectNameInFileName = value; OnPropertyChanged(); } }
        public bool IncludeBuildingNameInFileName { get => _includeBuildingNameInFileName; set { _includeBuildingNameInFileName = value; if (!_loadingProject && _selectedProject != null) _selectedProject.IncludeBuildingNameInFileName = value; OnPropertyChanged(); } }
        public bool OverwriteExistingPdf { get => _overwriteExistingPdf; set { _overwriteExistingPdf = value; if (!_loadingProject && _selectedProject != null) _selectedProject.OverwriteExistingPdf = value; OnPropertyChanged(); } }
        public bool ScanModelSpace { get => _scanModelSpace; set { _scanModelSpace = value; if (!_loadingProject && _selectedProject != null) _selectedProject.ScanModelSpace = value; OnPropertyChanged(); } }
        public bool ScanAllLayouts { get => _scanAllLayouts; set { _scanAllLayouts = value; if (!_loadingProject && _selectedProject != null) _selectedProject.ScanAllLayouts = value; OnPropertyChanged(); } }
        public bool MergeByBuilding { get => _mergeByBuilding; set { _mergeByBuilding = value; if (!_loadingProject && _selectedProject != null) _selectedProject.MergeByBuilding = value; OnPropertyChanged(); } }
        public bool PreviewEnabled
        {
            get => _previewEnabled;
            set
            {
                if (_previewEnabled == value) return;
                _previewEnabled = value;
                if (!_loadingProject && _selectedProject != null) _selectedProject.PreviewEnabled = value;
                OnPropertyChanged();
                if (value) UpdatePreview(); else _preview.Clear();
            }
        }
        public string SelectedBuilding
        {
            get => _selectedBuilding;
            set
            {
                if (string.Equals(_selectedBuilding, value, StringComparison.Ordinal)) return;
                _selectedBuilding = value;
                SheetView.Refresh();
                var visible = VisibleSheets().ToList();
                if (_selectedSheet == null || !visible.Contains(_selectedSheet)) SelectedSheet = visible.FirstOrDefault();
                else UpdatePreview();
                // Notify the WinForms host only after the filtered view is ready.
                // Otherwise it briefly binds the old rows and immediately binds again.
                OnPropertyChanged();
            }
        }
        public SheetItem SelectedSheet
        {
            get => _selectedSheet;
            set
            {
                if (ReferenceEquals(_selectedSheet, value)) return;
                _selectedSheet = value;
                OnPropertyChanged();
                CommandManager.InvalidateRequerySuggested();
                UpdatePreview();
            }
        }
        public string Status { get => _status; private set { _status = value; OnPropertyChanged(); } }
        internal void ReportDrawingPackageStatus(string message) => Status = message;

        private void ScanCurrentDrawing()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) { Status = "没有打开的图纸。"; return; }
            var sourceFile = PreferredDocumentPath(document);
            AddCadFiles(new[] { sourceFile });
            ScanCadFiles(new[] { sourceFile });
        }

        public void ScanCadFiles(System.Collections.Generic.IEnumerable<string> files)
        {
            var paths = (files ?? Enumerable.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x) && string.Equals(System.IO.Path.GetExtension(x), ".dwg", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(x))
                .Select(System.IO.Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (paths.Count == 0) { Status = "没有选择可读取的 DWG 文件。"; return; }

            List<FrameDefinition> frames;
            var frameSource = SelectedFrameScanSource;
            try { frames = GetScanFrames(frameSource); }
            catch (System.Exception exception) { Status = "无法读取扫描图框：" + exception.Message; return; }
            if (frames.Count == 0) { Status = "当前扫描范围没有已登记的图框，请先登记或切换扫描图框范围。"; return; }
            var previousBuilding = SelectedBuilding;
            var previousSheets = Sheets.ToList();
            _preview.Clear();
            var failures = new System.Collections.Generic.List<string>();
            var tianzhengFiles = new System.Collections.Generic.List<string>();
            var successfulPaths = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var scannedSheets = new System.Collections.Generic.List<SheetItem>();
            ScanProgressValue = 0;
            ScanProgressMaximum = Math.Max(paths.Count, 1);
            IsScanning = true;
            Status = "正在扫描 CAD：0 / " + ScanProgressMaximum;
            foreach (var path in paths)
            {
                try
                {
                    var openDocument = FindOpenDocument(path);
                    WriteScanStage("开始扫描：" + path + "；" + (frameSource?.Name ?? "跟随项目设置") + "；图框规则=" + frames.Count + "；来源="
                        + (openDocument == null ? "磁盘只读" : "已打开文档")
                        + (openDocument == null ? string.Empty : "；Name=" + openDocument.Name + "；Database=" + openDocument.Database?.Filename));
                    var beforeCount = scannedSheets.Count;
                    if (openDocument != null)
                    {
                        using (openDocument.LockDocument())
                        {
                            if (CadCompatibilityService.IsTianzhengDrawing(openDocument.Database)) tianzhengFiles.Add(path);
                            // Keep the project DWG path as the catalog source even when
                            // AutoCAD currently exposes an autosave .sv$ database path.
                            scannedSheets.AddRange(_scanner.Scan(openDocument.Database, path, frames, ScanModelSpace, ScanAllLayouts, _selectedProject?.SelectedLayouts));
                        }
                    }
                    else
                    {
                        using (var database = new Database(false, true))
                        {
                            database.ReadDwgFile(path, System.IO.FileShare.Read, true, string.Empty);
                            if (CadCompatibilityService.IsTianzhengDrawing(database)) tianzhengFiles.Add(path);
                            scannedSheets.AddRange(_scanner.Scan(database, path, frames, ScanModelSpace, ScanAllLayouts, _selectedProject?.SelectedLayouts));
                        }
                    }
                    var cadItem = CadFiles.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
                    if (cadItem != null) cadItem.IsTianzheng = tianzhengFiles.Contains(path, StringComparer.OrdinalIgnoreCase);
                    successfulPaths.Add(path);
                    WriteScanStage("扫描完成：" + path + "；识别=" + (scannedSheets.Count - beforeCount) + " 张");
                }
                catch (System.Exception exception)
                {
                    failures.Add(System.IO.Path.GetFileName(path) + "（" + exception.Message + "）");
                    WriteScanStage("扫描失败：" + path + "；" + exception);
                }
                ScanProgressValue++;
                Status = "正在扫描 CAD：" + ScanProgressValue + " / " + ScanProgressMaximum + " · " + System.IO.Path.GetFileName(path);
                // Scanning uses AutoCAD's document/database API and therefore
                // stays on the CAD thread. Pump only the WinForms paint queue
                // so the progress track can visibly advance between files.
                System.Windows.Forms.Application.DoEvents();
            }
            IsScanning = false;
            // Only replace catalog rows belonging to files that were actually
            // rescanned. Other project DWGs stay in the accumulated catalog.
            var orphanedCount = 0;
            var successfulNames = successfulPaths
                .GroupBy(x => System.IO.Path.GetFileName(x), StringComparer.OrdinalIgnoreCase)
                .Where(x => x.Count() == 1)
                .Select(x => x.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var projectPaths = CadFiles.Select(x => x.Path)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x =>
                {
                    try { return System.IO.Path.GetFullPath(x); }
                    catch { return x; }
                })
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var projectNames = projectPaths
                .GroupBy(x => System.IO.Path.GetFileName(x), StringComparer.OrdinalIgnoreCase)
                .Where(x => x.Count() == 1)
                .Select(x => x.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var retained = Sheets.Where(x =>
            {
                if (string.IsNullOrWhiteSpace(x.SourceFile)) return false;
                // A successful rescan replaces every old row for that DWG.
                if (IsSourceInSet(x.SourceFile, successfulPaths, successfulNames)) return false;
                // The left project CAD list defines the project boundary.
                // Existing TArch template drawings such as sys24x64\Drawing1.dwg
                // must not survive merely because the physical file exists.
                if (!IsSourceInSet(x.SourceFile, projectPaths, projectNames))
                {
                    orphanedCount++;
                    return false;
                }
                if (IsSourceAvailable(x.SourceFile)) return true;
                orphanedCount++;
                return false;
            }).ToList();
            var mergedSheets = MergeRescannedSheets(previousSheets, retained, scannedSheets);
            Sheets.Clear();
            foreach (var item in mergedSheets) Sheets.Add(item);
            ApplySavedSort();
            NormalizeSheetOrder();
            RebuildBuildings(previousBuilding);
            SaveCurrentProject();
            var compatibilityWarning = tianzhengFiles.Count > 0 && !CadCompatibilityService.IsTianzhengHostLoaded()
                ? " 警告：检测到 " + tianzhengFiles.Count + " 个天正图纸，当前是纯 AutoCAD 环境（未加载 T20/T30 天正运行环境）；请用对应版本天正打开后发布，否则专业对象可能缺失。"
                : string.Empty;
            Status = $"已更新 {successfulPaths.Count} 个 CAD 文件，本次读取 {scannedSheets.Count} 张，工程清单共 {Sheets.Count} 张。"
                + (orphanedCount == 0 ? string.Empty : " 已清理 " + orphanedCount + " 张来源文件已不存在的旧图纸。")
                + compatibilityWarning + (failures.Count == 0 ? string.Empty : " 未读取：" + string.Join("；", failures));
        }

        public void AddCadFiles(System.Collections.Generic.IEnumerable<string> files)
        {
            var paths = (files ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x))
                .Where(x => string.Equals(System.IO.Path.GetExtension(x), ".dwg", StringComparison.OrdinalIgnoreCase))
                .Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var path in paths)
                if (!CadFiles.Any(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)))
                    CadFiles.Add(new CadFileItem { Path = path, IsSelected = true });
            SaveCurrentProject();
        }

        public void MoveCadFile(string sourcePath, string targetPath, bool insertAfter)
        {
            if (IsPublishing) return;
            var source = CadFiles.FirstOrDefault(file => string.Equals(file.Path, sourcePath, StringComparison.OrdinalIgnoreCase));
            var target = CadFiles.FirstOrDefault(file => string.Equals(file.Path, targetPath, StringComparison.OrdinalIgnoreCase));
            if (source == null || target == null || ReferenceEquals(source, target)) return;
            var sourceIndex = CadFiles.IndexOf(source);
            var destination = CadFiles.IndexOf(target) + (insertAfter ? 1 : 0);
            if (sourceIndex < destination) destination--;
            if (sourceIndex == destination) return;
            CadFiles.Move(sourceIndex, destination);
            var fileOrder = CadFiles.Select((file, index) => new { Path = NormalizeCadPath(file.Path), Index = index })
                .GroupBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Index, StringComparer.OrdinalIgnoreCase);
            var ordered = Sheets.OrderBy(sheet => fileOrder.TryGetValue(NormalizeCadPath(sheet.SourceFile), out var index) ? index : int.MaxValue)
                .ThenBy(sheet => sheet.Order).ToList();
            foreach (var group in ordered.GroupBy(sheet => sheet.Building))
            {
                var order = 1;
                foreach (var sheet in group) sheet.Order = order++;
            }
            ApplySheetEdits();
            Status = "CAD 文件及其图纸发布顺序已保存。";
        }

        public void MoveBuilding(string source, string target, bool insertAfter)
        {
            if (IsPublishing || _selectedProject == null || source == target || !Buildings.Contains(source) || !Buildings.Contains(target)) return;
            var sourceIndex = Buildings.IndexOf(source);
            var destination = Buildings.IndexOf(target) + (insertAfter ? 1 : 0);
            if (sourceIndex < destination) destination--;
            if (sourceIndex == destination) return;
            Buildings.Move(sourceIndex, destination);
            _selectedProject.BuildingOrder = Buildings.ToList();
            NormalizeSheetOrder();
            RebuildBuildings(source);
            SaveCurrentProject();
            OnPropertyChanged(nameof(Sheets));
            Status = "子项目及其发布顺序已保存。";
        }

        private int BuildingRank(string building)
        {
            var index = _selectedProject?.BuildingOrder?.IndexOf(building) ?? -1;
            return index < 0 ? int.MaxValue : index;
        }

        public void ScanSelectedCadFiles()
        {
            var selected = CadFiles.Where(x => x.IsSelected).Select(x => x.Path).ToList();
            if (selected.Count == 0) { Status = "请在工程文件列表中至少勾选一个 CAD 文件。"; return; }
            ScanCadFiles(selected);
        }

        public void SetCadFileSelected(string path, bool isSelected)
        {
            var item = CadFiles.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (item != null) item.IsSelected = isSelected;
            SaveCurrentProject();
        }

        public void RemoveCadFile(string path)
        {
            var item = CadFiles.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (item == null) return;
            CadFiles.Remove(item);
            var removedSheets = Sheets.Where(x => IsSameSourcePath(x.SourceFile, path)).ToList();
            foreach (var sheet in removedSheets) Sheets.Remove(sheet);
            NormalizeSheetOrder();
            RebuildBuildings(SelectedBuilding);
            if (_selectedProject != null)
                _selectedProject.SelectedPublishBuildings = PublishBuildings.Where(x => x.IsSelected).Select(x => x.Name).ToList();
            SaveCurrentProject();
            Status = "已从工程文件列表移除：" + System.IO.Path.GetFileName(path)
                + (removedSheets.Count == 0 ? string.Empty : "，同时移除 " + removedSheets.Count + " 张关联图纸");
        }

        public void OpenCadFile(string path)
        {
            var normalizedPath = NormalizeCadPath(path);
            var existing = FindOpenDocument(path);
            if (existing != null)
            {
                Application.DocumentManager.MdiActiveDocument = existing;
                WritePublishStage("工程文件双击：匹配已打开文档。请求=" + normalizedPath + "；命中=" + SafeDocumentPath(existing));
                Status = "已激活 CAD 文件：" + System.IO.Path.GetFileName(path);
                return;
            }
            if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) { Status = "CAD 文件不存在：" + path; return; }
            if (!_cadFilesBeingOpened.Add(normalizedPath))
            {
                Status = "CAD 文件正在打开：" + System.IO.Path.GetFileName(path);
                return;
            }
            try
            {
                existing = FindOpenDocument(path);
                if (existing == null)
                {
                    WritePublishStage("工程文件双击：未匹配已打开文档，执行打开。请求=" + normalizedPath + "；当前文档=" + DescribeOpenDocuments());
                    existing = Application.DocumentManager.Open(path, false);
                }
                if (existing != null) Application.DocumentManager.MdiActiveDocument = existing;
                Status = "已打开 CAD 文件：" + System.IO.Path.GetFileName(path);
            }
            catch (System.Exception exception)
            {
                Status = "打开 CAD 文件失败：" + exception.Message;
                WritePublishStage("工程文件双击打开失败：" + normalizedPath + "；" + exception);
                Application.ShowAlertDialog(Status);
            }
            finally
            {
                _cadFilesBeingOpened.Remove(normalizedPath);
            }
        }

        public void ApplySheetEdits()
        {
            CurrentSheetSort = SheetSortMode.Custom;
            var selected = SelectedSheet;
            var ordered = Sheets.OrderBy(x => BuildingRank(x.Building)).ThenBy(x => x.Building)
                .ThenBy(x => x.Order)
                .ToList();
            for (var target = 0; target < ordered.Count; target++)
            {
                var current = Sheets.IndexOf(ordered[target]);
                if (current != target) Sheets.Move(current, target);
            }
            NormalizeSheetOrder();
            var preferredBuilding = selected?.Building ?? SelectedBuilding;
            RebuildBuildings(preferredBuilding);
            SelectedSheet = selected;
            SaveCurrentProject();
            Status = "图纸列表和自定义发布顺序已保存。";
        }

        private void StartFrameRegistration()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) { Status = "没有打开的图纸。"; return; }
            document.SendStringToExecute("BPPICKFRAME ", true, false, false);
            Status = "请在图中选择图框图块，随后会弹出登记对话框。";
        }

        private void EditSelectedFrame()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null || SelectedFrame == null) { Status = "请选择要修改的图框登记。"; return; }
            new FrameRegistrationService().Edit(document, SelectedFrame);
        }

        private void RemoveSelectedFrame()
        {
            var removed = SelectedFrame;
            Frames.Remove(removed);
            SelectedFrame = null;
            _store.SaveFrames(Frames.ToList());
            string templateError;
            Status = FrameTemplateStore.DeleteIfUnused(removed, Frames, out templateError)
                ? "已删除选中的图框登记及其便携模板文件。"
                : "图框登记已删除，但模板文件删除失败：" + templateError;
        }

        private void CreateProject()
        {
            CreateOrSelectProject(NewProjectName);
        }

        public bool CreateOrSelectProject(string requestedName, string projectFolder = null)
        {
            var name = (requestedName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name)) { Status = "请输入工程名称。"; return false; }
            var existing = Projects.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { SelectedProject = existing; Status = "已切换到已有工程：" + name; return true; }
            ProjectProfile project;
            try
            {
                project = _store.CreateProject(name, projectFolder);
                System.IO.Directory.CreateDirectory(_store.GetProjectFolder(project));
            }
            catch (System.Exception exception)
            {
                Status = "创建工程失败：" + exception.Message;
                return false;
            }
            Projects.Add(project);
            SelectedProject = project;
            NewProjectName = "新工程";
            Status = "已创建工程：" + name;
            return true;
        }

        public bool DeleteProject(ProjectProfile project)
        {
            if (project == null) { Status = "请选择要删除的工程。"; return false; }
            if (Projects.Count <= 1) { Status = "至少保留一个工程，不能删除最后一个工程。"; return false; }
            var wasSelected = ReferenceEquals(_selectedProject, project);
            if (!_store.DeleteProject(project.Name)) { Status = "删除工程失败。"; return false; }
            Projects.Remove(project);
            if (wasSelected)
            {
                // Do not go through SelectedProject here: its normal setter first saves
                // the old project, which would accidentally write the deleted profile back.
                _selectedProject = Projects.FirstOrDefault();
                if (_selectedProject != null)
                {
                    _store.SetActiveProject(_selectedProject.Name);
                    LoadProjectIntoEditor(_selectedProject);
                    RefreshPlotStyles();
                    OnPropertyChanged(nameof(SelectedProject));
                }
            }
            Status = "已删除工程参数：" + project.Name + "。项目文件夹中的 CAD 文件已保留。";
            return true;
        }

        public void SaveProjectParameters()
        {
            SaveCurrentProject();
            Status = "工程参数已保存。";
        }

        internal void ReloadProjectWorkspace()
        {
            var projects = _store.LoadProjects(false);
            var name = _store.LoadActiveProjectName();
            _selectedProject = projects.FirstOrDefault(project => string.Equals(project.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? projects.First();
            Projects.Clear();
            foreach (var project in projects) Projects.Add(project);
            LoadProjectIntoEditor(_selectedProject);
            ProjectAutoSaveService.ApplyInterval(GetProjectAutoSaveMinutes(_selectedProject));
            OnPropertyChanged(nameof(SelectedProject));
            RefreshPlotStyles();
        }

        public void SetCompanyFrameLibrary(string libraryId)
        {
            if (_selectedProject == null) return;
            var previous = _selectedProject.CompanyFrameLibraryId;
            _selectedProject.CompanyFrameLibraryId = libraryId;
            try
            {
                SaveCurrentProject();
                RefreshFrameScanSources();
                Status = "公司图框设置已保存。扫描 CAD 可刷新已有图纸列表。";
            }
            catch
            {
                _selectedProject.CompanyFrameLibraryId = previous;
                throw;
            }
        }

        public string GetProjectFolder(ProjectProfile project = null)
        {
            return _store.GetProjectFolder(project ?? SelectedProject);
        }

        public bool SetProjectFolder(string folder)
        {
            if (SelectedProject == null) { Status = "请先选择工程。"; return false; }
            if (string.IsNullOrWhiteSpace(folder)) { Status = "项目文件夹不能为空。"; return false; }
            try
            {
                var requested = folder.Trim();
                if (!System.IO.Path.IsPathRooted(requested)) { Status = "项目文件夹必须使用绝对路径。"; return false; }
                var previous = GetProjectFolder();
                var resolved = System.IO.Path.GetFullPath(requested).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
                System.IO.Directory.CreateDirectory(resolved);
                var previousDefaultOutput = System.IO.Path.Combine(previous, "PDF输出");
                var followsProjectFolder = string.IsNullOrWhiteSpace(SelectedProject.OutputDirectory)
                    || string.Equals(System.IO.Path.GetFullPath(SelectedProject.OutputDirectory), System.IO.Path.GetFullPath(previousDefaultOutput), StringComparison.OrdinalIgnoreCase);
                SelectedProject.ProjectFolder = resolved;
                if (followsProjectFolder) OutputDirectory = System.IO.Path.Combine(resolved, "PDF输出");
                SaveCurrentProject();
                Status = "项目文件夹已更新：" + resolved;
                return true;
            }
            catch (System.Exception exception)
            {
                Status = "项目文件夹更新失败：" + exception.Message;
                return false;
            }
        }

        public bool MigrateProjectFolder(string folder)
        {
            if (SelectedProject == null) { Status = "请先选择工程。"; return false; }
            if (string.IsNullOrWhiteSpace(folder)) { Status = "请选择新的项目文件夹。"; return false; }
            var previous = GetProjectFolder();
            try
            {
                var source = System.IO.Path.GetFullPath(previous).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
                var target = System.IO.Path.GetFullPath(folder.Trim()).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
                if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) { Status = "新旧项目文件夹相同，无需迁移。"; return false; }
                var sourcePrefix = source + System.IO.Path.DirectorySeparatorChar;
                var targetPrefix = target + System.IO.Path.DirectorySeparatorChar;
                if (targetPrefix.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase) ||
                    sourcePrefix.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    Status = "新旧项目文件夹不能互相包含。";
                    return false;
                }
                if (!System.IO.Directory.Exists(source)) { Status = "原项目文件夹不存在：" + source; return false; }
                if (System.IO.Directory.Exists(target) && System.IO.Directory.EnumerateFileSystemEntries(target).Any())
                {
                    Status = "为防止覆盖文件，请选择一个空文件夹进行迁移。";
                    return false;
                }
                System.IO.Directory.CreateDirectory(target);
                foreach (var directory in System.IO.Directory.GetDirectories(source, "*", System.IO.SearchOption.AllDirectories))
                {
                    var relative = directory.Substring(sourcePrefix.Length);
                    System.IO.Directory.CreateDirectory(System.IO.Path.Combine(target, relative));
                }
                foreach (var file in System.IO.Directory.GetFiles(source, "*", System.IO.SearchOption.AllDirectories))
                {
                    var relative = file.Substring(sourcePrefix.Length);
                    var destination = System.IO.Path.Combine(target, relative);
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination));
                    System.IO.File.Copy(file, destination, false);
                    if (new System.IO.FileInfo(file).Length != new System.IO.FileInfo(destination).Length)
                        throw new System.IO.IOException("复制后文件大小不一致：" + relative);
                }

                SelectedProject.ProjectFolder = target;
                SelectedProject.CadFiles = RemapProjectPaths(SelectedProject.CadFiles, source, target);
                SelectedProject.SelectedCadFiles = RemapProjectPaths(SelectedProject.SelectedCadFiles, source, target);
                foreach (var sheet in SelectedProject.SavedSheets ?? new System.Collections.Generic.List<SheetCatalogItem>())
                    sheet.SourceFile = RemapProjectPath(sheet.SourceFile, source, target);
                OutputDirectory = RemapProjectPath(OutputDirectory, source, target);
                SaveCurrentProject();
                LoadProjectIntoEditor(SelectedProject);
                Status = "项目已复制迁移到：" + target + "。原目录已保留，请确认新目录正常后再自行删除。";
                return true;
            }
            catch (System.Exception exception)
            {
                Status = "项目迁移失败，原项目未切换：" + exception.Message;
                return false;
            }
        }

        private static System.Collections.Generic.List<string> RemapProjectPaths(
            System.Collections.Generic.IEnumerable<string> paths, string source, string target)
        {
            return (paths ?? Enumerable.Empty<string>()).Select(path => RemapProjectPath(path, source, target)).ToList();
        }

        private static string RemapProjectPath(string path, string source, string target)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            try
            {
                var full = System.IO.Path.GetFullPath(path);
                var prefix = source.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
                return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    ? System.IO.Path.Combine(target, full.Substring(prefix.Length))
                    : path;
            }
            catch { return path; }
        }

        public bool SaveCurrentCadToProjectFolder(out string destination, out string error)
        {
            destination = string.Empty;
            error = string.Empty;
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null || SelectedProject == null) { error = "请先打开 CAD 图纸并选择工程。"; return false; }
            try
            {
                var folder = System.IO.Path.Combine(GetProjectFolder(), "CAD");
                System.IO.Directory.CreateDirectory(folder);
                var sourceName = System.IO.Path.GetFileName(document.Database.Filename);
                if (string.IsNullOrWhiteSpace(sourceName)) sourceName = "未命名图纸.dwg";
                destination = System.IO.Path.Combine(folder, sourceName);
                using (document.LockDocument()) document.Database.SaveAs(destination, DwgVersion.Current);
                AddCadFiles(new[] { destination });
                SaveCurrentProject();
                CloudSyncCoordinator.RequestSynchronization(false);
                Status = "已将当前 CAD 保存到工程文件夹：" + destination;
                return true;
            }
            catch (System.Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        private void SaveCurrentProject()
        {
            if (_selectedProject == null || _loadingProject) return;
            _selectedProject.Frames = Frames.ToList();
            _selectedProject.SavedSheets = Sheets.Select(ToCatalogItem).ToList();
            _selectedProject.PlotStyle = PlotStyle;
            _selectedProject.MarginMode = MarginMode;
            _selectedProject.OutputDirectory = OutputDirectory;
            _selectedProject.OutputNextToCadFile = OutputNextToCadFile;
            _selectedProject.IncludeProjectNameInFileName = IncludeProjectNameInFileName;
            _selectedProject.IncludeBuildingNameInFileName = IncludeBuildingNameInFileName;
            _selectedProject.OverwriteExistingPdf = OverwriteExistingPdf;
            _selectedProject.ScanModelSpace = ScanModelSpace;
            _selectedProject.ScanAllLayouts = ScanAllLayouts;
            _selectedProject.SelectedPublishBuildings = PublishBuildings.Where(x => x.IsSelected).Select(x => x.Name).ToList();
            _selectedProject.CadFiles = CadFiles.Select(x => x.Path).ToList();
            _selectedProject.BuildingOrder = Buildings.ToList();
            _selectedProject.SheetSort = CurrentSheetSort.ToString();
            _selectedProject.SelectedCadFiles = CadFiles.Where(x => x.IsSelected).Select(x => x.Path).ToList();
            _selectedProject.MergeByBuilding = MergeByBuilding;
            _selectedProject.PreviewEnabled = PreviewEnabled;
            _store.SaveProject(_selectedProject);
        }

        private void LoadProjectIntoEditor(ProjectProfile project)
        {
            _loadingProject = true;
            try
            {
                Frames.Clear();
                CadFiles.Clear();
                var selectedCadFiles = project.SelectedCadFiles ?? new System.Collections.Generic.List<string>();
                foreach (var path in project.CadFiles ?? new System.Collections.Generic.List<string>())
                    CadFiles.Add(new CadFileItem { Path = path, IsSelected = selectedCadFiles.Count == 0 || selectedCadFiles.Contains(path) });
                foreach (var frame in project.Frames ?? new System.Collections.Generic.List<FrameDefinition>()) Frames.Add(frame);
                Sheets.Clear();
                foreach (var sheet in project.SavedSheets ?? new System.Collections.Generic.List<SheetCatalogItem>()) Sheets.Add(ToSheetItem(sheet));
                CurrentSheetSort = Enum.TryParse(project.SheetSort, out SheetSortMode sort) && Enum.IsDefined(typeof(SheetSortMode), sort)
                    ? sort : SheetSortMode.PageNumberAscending;
                ApplySavedSort();
                NormalizeSheetOrder();
                RebuildBuildings(null);
                PlotStyle = project.PlotStyle;
                MarginMode = project.MarginMode;
                OutputDirectory = project.OutputDirectory;
                OutputNextToCadFile = project.OutputNextToCadFile;
                IncludeProjectNameInFileName = project.IncludeProjectNameInFileName;
                IncludeBuildingNameInFileName = project.IncludeBuildingNameInFileName;
                OverwriteExistingPdf = project.OverwriteExistingPdf;
                ScanModelSpace = project.ScanModelSpace;
                ScanAllLayouts = project.ScanAllLayouts;
                MergeByBuilding = project.MergeByBuilding;
                // Preview is a session-only visual aid. Always start disabled
                // when an engineering project is opened.
                PreviewEnabled = false;
                project.PreviewEnabled = false;
                SelectedFrame = Frames.FirstOrDefault();
                RefreshFrameScanSources(true);
            }
            finally { _loadingProject = false; }
        }

        private void ReloadFrames()
        {
            Frames.Clear();
            foreach (var frame in _store.LoadFrames()) Frames.Add(frame);
            if (_selectedProject != null) _selectedProject.Frames = Frames.ToList();
            Status = "图框登记已保存。";
        }

        private void NormalizeSheetOrder()
        {
            var ordered = Sheets.OrderBy(x => BuildingRank(x.Building)).ThenBy(x => x.Building).ThenBy(x => x.Order).ToList();
            for (var target = 0; target < ordered.Count; target++)
            {
                var current = Sheets.IndexOf(ordered[target]);
                if (current != target) Sheets.Move(current, target);
            }
            foreach (var group in Sheets.GroupBy(x => x.Building))
            {
                var order = 1;
                foreach (var item in group) item.Order = order++;
            }
        }

        private void RebuildBuildings(string preferredBuilding)
        {
            Buildings.Clear();
            foreach (var building in Sheets.Select(x => x.Building).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(BuildingRank)) Buildings.Add(building);
            var selected = Buildings.Contains(preferredBuilding) ? preferredBuilding : Buildings.FirstOrDefault();
            if (!string.Equals(SelectedBuilding, selected, StringComparison.Ordinal)) SelectedBuilding = selected;
            else { SheetView.Refresh(); UpdatePreview(); }
            var selectedForPublish = _selectedProject?.SelectedPublishBuildings ?? new System.Collections.Generic.List<string>();
            PublishBuildings.Clear();
            foreach (var building in Buildings)
                PublishBuildings.Add(new BuildingPublishItem { Name = building, ProjectName = _selectedProject?.Name, IsSelected = selectedForPublish.Count == 0 || selectedForPublish.Contains(building) });
        }

        public void SetPublishBuilding(string building, bool isSelected)
        {
            var item = PublishBuildings.FirstOrDefault(x => string.Equals(x.Name, building, StringComparison.Ordinal));
            if (item != null) item.IsSelected = isSelected;
            SaveCurrentProject();
        }

        public System.Collections.Generic.IList<string> GetActiveLayoutNames()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return new System.Collections.Generic.List<string>();
            using (document.LockDocument()) return _scanner.GetLayoutNames(document.Database);
        }

        public void SetSelectedLayouts(System.Collections.Generic.IEnumerable<string> names)
        {
            if (_selectedProject == null) return;
            _selectedProject.SelectedLayouts = (names ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            ScanAllLayouts = false;
            SaveCurrentProject();
        }

        public void SetScanScope(bool scanModelSpace, System.Collections.Generic.IEnumerable<string> layouts, bool allLayouts)
        {
            if (_selectedProject == null) return;
            _selectedProject.SelectedLayouts = (layouts ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            ScanModelSpace = scanModelSpace;
            ScanAllLayouts = allLayouts;
            SaveCurrentProject();
        }

        private static SheetCatalogItem ToCatalogItem(SheetItem sheet)
        {
            return new SheetCatalogItem
            {
                Order = sheet.Order, BlockHandle = sheet.BlockHandle, BlockName = sheet.BlockName, FrameRegistrationId = sheet.FrameRegistrationId, Building = sheet.Building, SheetNumber = sheet.SheetNumber, PageNumber = sheet.PageNumber, SheetName = sheet.SheetName,
                Frame = sheet.Frame, Extension = sheet.Extension, FrameNote = sheet.FrameNote, PaperOrientation = sheet.PaperOrientation,
                PrintScale = sheet.PrintScale, PlotStyle = sheet.PlotStyle, SourceFile = sheet.SourceFile, SourceLayout = sheet.SourceLayout, SourceLayoutOrder = sheet.SourceLayoutOrder,
                MinX = sheet.MinX, MinY = sheet.MinY, MaxX = sheet.MaxX, MaxY = sheet.MaxY
            };
        }

        private static SheetItem ToSheetItem(SheetCatalogItem sheet)
        {
            return new SheetItem
            {
                Order = sheet.Order, BlockHandle = sheet.BlockHandle, BlockName = sheet.BlockName, FrameRegistrationId = sheet.FrameRegistrationId, Building = sheet.Building, SheetNumber = sheet.SheetNumber, PageNumber = sheet.PageNumber, SheetName = sheet.SheetName,
                Frame = sheet.Frame, Extension = sheet.Extension, FrameNote = sheet.FrameNote, PaperOrientation = sheet.PaperOrientation,
                PrintScale = sheet.PrintScale, PlotStyle = sheet.PlotStyle, SourceFile = sheet.SourceFile, SourceLayout = sheet.SourceLayout, SourceLayoutOrder = sheet.SourceLayoutOrder,
                MinX = sheet.MinX, MinY = sheet.MinY, MaxX = sheet.MaxX, MaxY = sheet.MaxY
            };
        }

        private void Move(int delta)
        {
            MoveSheetsByOffset(new[] { SelectedSheet }, delta);
        }

        private static string SheetIdentity(SheetItem sheet)
        {
            if (sheet == null) return string.Empty;
            string source;
            try { source = System.IO.Path.GetFullPath(sheet.SourceFile ?? string.Empty); }
            catch { source = sheet.SourceFile ?? string.Empty; }
            var handle = sheet.BlockHandle;
            if (string.IsNullOrWhiteSpace(handle))
                handle = sheet.MinX.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ","
                    + sheet.MinY.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ","
                    + sheet.MaxX.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ","
                    + sheet.MaxY.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            return source + "|" + (sheet.SourceLayout ?? string.Empty) + "|" + handle;
        }

        private static System.Collections.Generic.List<SheetItem> MergeRescannedSheets(
            System.Collections.Generic.IList<SheetItem> previousSheets,
            System.Collections.Generic.IList<SheetItem> retainedSheets,
            System.Collections.Generic.IList<SheetItem> scannedSheets)
        {
            var retained = new System.Collections.Generic.HashSet<SheetItem>(retainedSheets);
            var availableScanned = scannedSheets
                .GroupBy(SheetIdentity, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => new Queue<SheetItem>(group), StringComparer.OrdinalIgnoreCase);
            var used = new System.Collections.Generic.HashSet<SheetItem>();
            var result = new System.Collections.Generic.List<SheetItem>();

            // Existing rows are the stable skeleton. A successful rescan only
            // replaces their current data object; it never changes their order.
            foreach (var previous in previousSheets)
            {
                if (retained.Contains(previous))
                {
                    result.Add(previous);
                    continue;
                }
                Queue<SheetItem> matches;
                if (!availableScanned.TryGetValue(SheetIdentity(previous), out matches) || matches.Count == 0) continue;
                var replacement = matches.Dequeue();
                used.Add(replacement);
                result.Add(replacement);
            }

            // Insert genuinely new frames beside the nearest frame that the
            // scanner saw before/after them. This adds and removes rows without
            // disturbing the relative order the user previously arranged.
            for (var scanIndex = 0; scanIndex < scannedSheets.Count; scanIndex++)
            {
                var added = scannedSheets[scanIndex];
                if (used.Contains(added)) continue;
                var insertionIndex = -1;
                for (var before = scanIndex - 1; before >= 0; before--)
                {
                    var anchor = scannedSheets[before];
                    if (!SameBuilding(anchor, added)) continue;
                    var anchorIndex = result.IndexOf(anchor);
                    if (anchorIndex < 0) continue;
                    insertionIndex = anchorIndex + 1;
                    break;
                }
                if (insertionIndex < 0)
                {
                    for (var after = scanIndex + 1; after < scannedSheets.Count; after++)
                    {
                        var anchor = scannedSheets[after];
                        if (!SameBuilding(anchor, added)) continue;
                        var anchorIndex = result.IndexOf(anchor);
                        if (anchorIndex < 0) continue;
                        insertionIndex = anchorIndex;
                        break;
                    }
                }
                if (insertionIndex < 0)
                {
                    insertionIndex = result.FindLastIndex(sheet => SameBuilding(sheet, added));
                    insertionIndex = insertionIndex < 0 ? result.Count : insertionIndex + 1;
                }
                result.Insert(insertionIndex, added);
                used.Add(added);
            }

            foreach (var group in result.GroupBy(sheet => sheet.Building ?? string.Empty, StringComparer.Ordinal))
            {
                var order = 1;
                foreach (var sheet in group) sheet.Order = order++;
            }
            return result;
        }

        private static bool SameBuilding(SheetItem left, SheetItem right)
        {
            return string.Equals(left?.Building ?? string.Empty, right?.Building ?? string.Empty, StringComparison.Ordinal);
        }

        public void MoveSheet(SheetItem source, SheetItem target, bool insertAfter)
        {
            MoveSheets(new[] { source }, target, insertAfter);
        }

        public void MoveSheets(IEnumerable<SheetItem> sources, SheetItem target, bool insertAfter)
        {
            if (IsPublishing || IsScanning || sources == null) return;
            var visible = VisibleSheets().ToList();
            var sourceSet = new HashSet<SheetItem>(sources);
            var selected = visible.Where(sourceSet.Contains).ToList();
            if (selected.Count == 0 || selected.Count != sourceSet.Count || selected.Any(sheet => !SameBuilding(sheet, selected[0]))) return;
            if (target != null && (!SameBuilding(selected[0], target) || sourceSet.Contains(target))) return;
            visible.RemoveAll(sourceSet.Contains);
            var targetIndex = target == null ? visible.Count : visible.IndexOf(target);
            if (targetIndex < 0) return;
            if (insertAfter && target != null) targetIndex++;
            visible.InsertRange(targetIndex, selected);
            if (visible.SequenceEqual(VisibleSheets())) return;
            ApplyVisibleOrder(visible, sourceSet.Contains(SelectedSheet) ? SelectedSheet : selected[0],
                "已移动 " + selected.Count + " 张图纸并保存自定义顺序。");
        }

        public void MoveSheetsByOffset(IEnumerable<SheetItem> sources, int delta, IEnumerable<SheetItem> displayedSheets = null)
        {
            if (IsPublishing || IsScanning || sources == null || (delta != -1 && delta != 1)) return;
            var visible = VisibleSheets().ToList();
            var displayed = new HashSet<SheetItem>(displayedSheets ?? visible);
            var ordered = visible.Where(displayed.Contains).ToList();
            var selected = new HashSet<SheetItem>(sources);
            if (selected.Count == 0 || selected.Any(sheet => !ordered.Contains(sheet)) || selected.Any(sheet => !SameBuilding(sheet, selected.First()))) return;
            var moved = false;
            var start = delta < 0 ? 1 : ordered.Count - 2;
            for (var index = start; index >= 0 && index < ordered.Count; index -= delta)
            {
                var neighbor = index + delta;
                if (neighbor < 0 || neighbor >= ordered.Count || !selected.Contains(ordered[index]) || selected.Contains(ordered[neighbor]) || !SameBuilding(ordered[index], ordered[neighbor])) continue;
                var sheet = ordered[index];
                ordered[index] = ordered[neighbor];
                ordered[neighbor] = sheet;
                moved = true;
            }
            if (!moved) return;
            var next = 0;
            for (var index = 0; index < visible.Count; index++)
                if (displayed.Contains(visible[index])) visible[index] = ordered[next++];
            ApplyVisibleOrder(visible, selected.Contains(SelectedSheet) ? SelectedSheet : ordered.First(selected.Contains),
                "已移动 " + selected.Count + " 张图纸并保存自定义顺序。");
        }

        public void MoveSheetsToEdge(IEnumerable<SheetItem> sources, bool toEnd)
        {
            if (sources == null) return;
            var selected = new HashSet<SheetItem>(sources);
            if (selected.Count == 0) return;
            var target = toEnd ? null : VisibleSheets().FirstOrDefault(sheet => SameBuilding(sheet, selected.First()) && !selected.Contains(sheet));
            MoveSheets(selected, target, toEnd);
        }

        public void SortVisibleSheets(SheetSortMode mode)
        {
            if (mode != SheetSortMode.Custom)
                ApplyVisibleOrder(SortSheets(VisibleSheets(), mode).ToList(), SelectedSheet, "图纸已按所选字段排列，可继续拖动微调。");
            CurrentSheetSort = mode;
            SaveCurrentProject();
        }

        private void ApplySavedSort()
        {
            if (CurrentSheetSort == SheetSortMode.Custom) return;
            foreach (var group in Sheets.GroupBy(sheet => sheet.Building))
            {
                var ordered = SortSheets(group, CurrentSheetSort).ToList();
                for (var index = 0; index < ordered.Count; index++) ordered[index].Order = index + 1;
            }
        }

        private static IEnumerable<SheetItem> SortSheets(IEnumerable<SheetItem> visible, SheetSortMode mode)
        {
            var comparer = NaturalTextComparer.Instance;
            IEnumerable<SheetItem> ordered;
            switch (mode)
            {
                case SheetSortMode.SheetNumberDescending:
                    ordered = visible.OrderByDescending(x => x.SheetNumber, comparer).ThenBy(x => x.SheetName, comparer);
                    break;
                case SheetSortMode.SheetNameAscending:
                    ordered = visible.OrderBy(x => x.SheetName, comparer).ThenBy(x => x.SheetNumber, comparer);
                    break;
                case SheetSortMode.SheetNameDescending:
                    ordered = visible.OrderByDescending(x => x.SheetName, comparer).ThenBy(x => x.SheetNumber, comparer);
                    break;
                case SheetSortMode.SourceFileAscending:
                    ordered = visible.OrderBy(x => x.SourceFileName, comparer).ThenBy(x => x.IsModelSpace).ThenBy(x => x.SourceLayoutOrder ?? int.MaxValue).ThenBy(x => x.SourceLayout, comparer).ThenBy(x => x.Order);
                    break;
                case SheetSortMode.LayoutsBeforeModel:
                    ordered = visible.OrderBy(x => x.IsModelSpace).ThenBy(x => x.SourceFileName, comparer)
                        .ThenBy(x => x.SourceLayoutOrder ?? int.MaxValue).ThenBy(x => x.SourceLayout, comparer).ThenBy(x => x.Order);
                    break;
                case SheetSortMode.PageNumberAscending:
                    ordered = visible.OrderBy(x => string.IsNullOrWhiteSpace(x.PageNumber)).ThenBy(x => x.PageNumber, comparer).ThenBy(x => x.Order);
                    break;
                case SheetSortMode.PageNumberDescending:
                    ordered = visible.OrderBy(x => string.IsNullOrWhiteSpace(x.PageNumber)).ThenByDescending(x => x.PageNumber, comparer).ThenBy(x => x.Order);
                    break;
                default:
                    ordered = visible.OrderBy(x => x.SheetNumber, comparer).ThenBy(x => x.SheetName, comparer);
                    break;
            }
            return ordered;
        }

        private void ApplyVisibleOrder(System.Collections.Generic.IList<SheetItem> visible, SheetItem selected, string status)
        {
            for (var index = 0; index < visible.Count; index++) visible[index].Order = index + 1;
            ApplySheetEdits();
            SelectedSheet = selected;
            Status = status;
            OnPropertyChanged(nameof(Sheets));
        }

        private bool CanMove(int delta)
        {
            if (SelectedSheet == null) return false;
            var visible = VisibleSheets().ToList();
            var index = visible.IndexOf(SelectedSheet);
            var target = index + delta;
            return index >= 0 && target >= 0 && target < visible.Count;
        }

        private System.Collections.Generic.IEnumerable<SheetItem> VisibleSheets()
        {
            return Sheets.Where(x => string.IsNullOrEmpty(SelectedBuilding) || x.Building == SelectedBuilding);
        }

        private void UpdatePreview()
        {
            if (!PreviewEnabled || string.IsNullOrWhiteSpace(SelectedBuilding))
            {
                _preview.Clear();
                return;
            }
            try
            {
                var document = Application.DocumentManager.MdiActiveDocument;
                var currentFile = document?.Database?.Filename;
                var visible = Sheets.Where(x => string.Equals(x.Building, SelectedBuilding, StringComparison.Ordinal)
                    && IsSheetInCurrentSpace(x, document, currentFile)).ToList();
                _preview.Show(document,
                    visible,
                    SelectedSheet != null && visible.Contains(SelectedSheet) ? SelectedSheet : visible.FirstOrDefault(),
                    _previewErrorSheet != null && visible.Contains(_previewErrorSheet) ? _previewErrorSheet : null);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                _preview.Clear();
                Status = "部分第三方图框的范围无效，已跳过预览；图纸列表仍可继续使用。";
            }
        }

        private void RefreshPlotStyles()
        {
            var names = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string name in PlotSettingsValidator.Current.GetPlotStyleSheetList())
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
            }
            catch { }
            if (_selectedProject?.FavoritePlotStyles != null)
                foreach (var name in _selectedProject.FavoritePlotStyles)
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
            if (!string.IsNullOrWhiteSpace(PlotStyle)) names.Add(PlotStyle);
            AvailablePlotStyles.Clear();
            foreach (var name in names.OrderBy(x => x)) AvailablePlotStyles.Add(name);
        }

        private void SaveFavoritePlotStyle()
        {
            if (_selectedProject == null || string.IsNullOrWhiteSpace(PlotStyle)) return;
            if (_selectedProject.FavoritePlotStyles == null) _selectedProject.FavoritePlotStyles = new System.Collections.Generic.List<string>();
            if (!_selectedProject.FavoritePlotStyles.Any(x => string.Equals(x, PlotStyle, StringComparison.OrdinalIgnoreCase)))
                _selectedProject.FavoritePlotStyles.Add(PlotStyle);
            SaveCurrentProject();
            RefreshPlotStyles();
            Status = "已收藏打印样式：" + PlotStyle;
        }

#if ACAD_R19
        private void PublishPdf()
#else
        private async System.Threading.Tasks.Task PublishPdfAsync()
#endif
        {
            var initialDocument = Application.DocumentManager.MdiActiveDocument;
            var preparedPages = new System.Collections.Generic.List<PreparedPdfPage>();

            // 防止并发发布
            if (IsPublishing)
            {
                Status = "发布任务正在进行中，请等待完成后再试。";
                return;
            }
            IsPublishing = true;
            var selectedNames = PublishBuildings.Where(x => x.IsSelected).Select(x => x.Name).ToList();
            var sheetsForPublish = Sheets.Where(x => selectedNames.Contains(x.Building)).ToList();
            if (sheetsForPublish.Count == 0) { Status = "请至少勾选一个要发布的子项目。"; IsPublishing = false; return; }
            if (!ConfirmFilesSavedBeforePublish()) { IsPublishing = false; return; }
            if (!ConfirmTianzhengPublish(sheetsForPublish)) { IsPublishing = false; return; }
            PublishProgressValue = 0;
            PublishProgressMaximum = Math.Max(sheetsForPublish.Count, 1);
            try
            {
                var validationIssues = _publisher.ValidateAndNormalizeSheets(sheetsForPublish);
                OnPropertyChanged(nameof(Sheets));
                if (validationIssues.Count > 0)
                {
                    var issue = validationIssues[0];
                    _previewErrorSheet = issue.Sheet;
                    SelectedBuilding = issue.Sheet.Building;
                    SelectedSheet = issue.Sheet;
                    if (!PreviewEnabled) PreviewEnabled = true;
                    else UpdatePreview();
                    SaveCurrentProject();
                    Status = $"发布前检查发现 {validationIssues.Count} 个图框问题。请在问题列表中定位或修改图框登记。";
                    var dialog = new BppValidationWindow(validationIssues, LocateValidationIssue, EditValidationIssue);
                    Autodesk.AutoCAD.ApplicationServices.Application.ShowModalWindow(dialog);
                    return;
                }
                _previewErrorSheet = null;
                _preview.Clear();
                SaveCurrentProject();
                Status = $"正在生成 PDF：0 / {PublishProgressMaximum}";
                var project = _selectedProject ?? new ProjectProfile
                {
                    Name = "默认工程",
                    PlotStyle = PlotStyle,
                    MarginMode = MarginMode,
                    OutputDirectory = OutputDirectory,
                    OutputNextToCadFile = OutputNextToCadFile,
                    MergeByBuilding = MergeByBuilding
                };
                var engineeringFolder = _publisher.CreateEngineeringOutputFolder(project);
                var completedBeforeGroup = 0;
                var publishFailures = new System.Collections.Generic.List<string>();
                // Materialize every source group before activating another DWG.
                // AutoCAD can invalidate the original document wrapper while an
                // application-context continuation is resumed; deferred GroupBy
                // code must therefore never read document.Database mid-publish.
                var initialSourcePath = SafeDocumentPath(initialDocument);
                // A scanned row may retain a short/display path (for example
                // "Drawing1.dwg" or "[天正] Drawing1.dwg") even after the
                // drawing has been saved. Rebind those rows to the canonical
                // path of the already-open document before grouping jobs.
                foreach (var sheet in sheetsForPublish)
                {
                    var open = FindOpenDocument(sheet.SourceFile);
                    if (open != null)
                    {
                        var canonical = SafeDocumentPath(open);
                        if (!string.IsNullOrWhiteSpace(canonical)) sheet.SourceFile = canonical;
                    }
                }
                var sourceGroups = sheetsForPublish
                    .GroupBy(x => string.IsNullOrWhiteSpace(x.SourceFile) ? initialSourcePath : x.SourceFile, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new { SourcePath = x.Key, Sheets = x.Where(sheet => sheet != null).ToList() })
                    .Where(x => x.Sheets.Count > 0)
                    .ToList();
                WritePublishStage("发布计划已固化：" + sourceGroups.Count + " 个 CAD，" + sheetsForPublish.Count + " 张图纸。");
                foreach (var sourceGroup in sourceGroups)
                {
                    var sourcePath = sourceGroup.SourcePath;
                    Document sourceDocument = null;
                    var openedForPublish = false;
                    WritePublishStage("准备切换 CAD：" + sourcePath + "；" + sourceGroup.Sheets.Count + " 张。");
                    try
                    {
                        sourceDocument = FindOpenDocument(sourcePath);
                        if (sourceDocument == null && initialDocument != null && string.Equals(sourcePath, initialSourcePath, StringComparison.OrdinalIgnoreCase))
                            sourceDocument = initialDocument;
                        if (sourceDocument == null && !string.IsNullOrWhiteSpace(sourcePath))
                        {
                            if (!System.IO.File.Exists(sourcePath))
                                throw new System.IO.FileNotFoundException("发布所需的 CAD 文件不存在。", sourcePath);
                            sourceDocument = Application.DocumentManager.Open(sourcePath, false);
                            openedForPublish = true;
                        }
                        if (sourceDocument == null || sourceDocument.Database == null)
                            throw new System.InvalidOperationException("AutoCAD 无法打开发布所需的 CAD 文件：" + sourcePath);

                    // ExecuteInCommandContextAsync binds its command context to
                    // the document that is active when it is called. Opening and
                    // switching DWGs inside one callback leaves the callback bound
                    // to the original document, so PlotInfoValidator reports
                    // eLayoutNotCurrent even when the layout ObjectId is correct.

                        // 【修复】验证文档切换前状态，避免并发冲突
                        var previousDocument = Application.DocumentManager.MdiActiveDocument;
                        Application.DocumentManager.MdiActiveDocument = sourceDocument;
                        if (!ReferenceEquals(Application.DocumentManager.MdiActiveDocument, sourceDocument))
                        {
                            WritePublishStage("文档切换失败，尝试恢复：prev=" + SafeDocumentPath(previousDocument) + ", target=" + sourcePath);
                            throw new System.InvalidOperationException("AutoCAD 无法把图纸切换为当前文档：" + sourcePath);
                        }
                        WritePublishStage("文档切换成功：" + sourcePath);
                        var baseProgress = completedBeforeGroup;
                        System.Collections.Generic.List<PreparedPdfPage> groupPages = null;
                        System.Exception groupException = null;
#if ACAD_R19
                        CadCommandContext.Execute(() =>
#else
                        await CadCommandContext.ExecuteAsync(() =>
#endif
                        {
                            try
                            {
                                var completedInGroup = 0;
                                groupPages = _publisher.PreparePages(sourceDocument, sourceGroup.Sheets, project, sheet =>
                                {
                                    completedInGroup++;
                                    PublishProgressMaximum = Math.Max(sheetsForPublish.Count, 1);
                                    PublishProgressValue = baseProgress + completedInGroup;
                                    Status = $"正在生成 PDF：{PublishProgressValue} / {PublishProgressMaximum} · {SheetPublishLabel(sheet)}";
                                    PumpPublishingUi();
                                }, (sheet, error) =>
                                {
                                    completedInGroup++;
                                    PublishProgressValue = baseProgress + completedInGroup;
                                    publishFailures.Add(SheetPublishLabel(sheet) + "（" + error + "）");
                                    Status = $"生成失败，继续后续图纸：{PublishProgressValue} / {PublishProgressMaximum} · {SheetPublishLabel(sheet)} · {error}";
                                    PumpPublishingUi();
                                });
                            }
                            catch (System.Exception exception) { groupException = exception; }
                        });
                        if (groupException != null)
#if ACAD_R19
                            throw groupException;
#else
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(groupException).Throw();
#endif
                        if (groupPages == null)
                            throw new System.InvalidOperationException("AutoCAD 没有返回当前 CAD 文件的临时 PDF 页。");
                        preparedPages.AddRange(groupPages);
                        WritePublishStage("CAD 发布完成：" + sourcePath + "；累计 " + (completedBeforeGroup + sourceGroup.Sheets.Count) + " / " + sheetsForPublish.Count + " 张。");
                    }
                    catch (System.Exception groupFailure)
                    {
                        var failure = System.IO.Path.GetFileName(sourcePath) + "（" + groupFailure.Message + "）";
                        publishFailures.Add(failure);
                        WritePublishStage("CAD 发布失败，继续后续文件：" + sourcePath + "；" + groupFailure);
                    }
                    finally
                    {
                        if (openedForPublish && sourceDocument != null)
                        {
                            try { sourceDocument.CloseAndDiscard(); }
                            catch (System.Exception closeFailure) { WritePublishStage("关闭插件自动打开的 CAD 失败：" + sourcePath + "；" + closeFailure.Message); }
                        }
                        completedBeforeGroup += sourceGroup.Sheets.Count;
                        PublishProgressValue = Math.Min(completedBeforeGroup, PublishProgressMaximum);
                        // AutoCAD documents carry large native databases. Give
                        // their managed wrappers a chance to release between
                        // files during projects containing hundreds of DWGs.
                        if (openedForPublish) GC.Collect(1, GCCollectionMode.Optimized);
                    }
                }
                PublishProgressValue = 0;
                PublishProgressMaximum = Math.Max(preparedPages.Count, 1);
                Status = "所有 CAD 已处理，正在按子项目整理 PDF：0 / " + preparedPages.Count;
                PumpPublishingUi();
                var result = _publisher.FinalizePreparedPages(preparedPages, project, engineeringFolder, (current, total, sheet) =>
                {
                    PublishProgressValue = current;
                    PublishProgressMaximum = Math.Max(total, 1);
                    Status = $"正在整理 PDF：{current} / {total} · {SheetPublishLabel(sheet)}";
                    PumpPublishingUi();
                });
                publishFailures.AddRange(result.Failures);
                var outputDirectories = result.Files
                    .Select(System.IO.Path.GetDirectoryName)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var outputSummary = outputDirectories.Count == 1
                    ? outputDirectories[0]
                    : outputDirectories.Count + " 个目录";
                Status = publishFailures.Count == 0
                    ? $"发布完成：{result.SheetCount} 张图纸，生成 {result.Files.Count} 个 PDF。输出到 {outputSummary}"
                    : $"发布完成，但有 {publishFailures.Count} 个 CAD 失败：{string.Join("；", publishFailures)}。已生成 {result.Files.Count} 个 PDF，输出到 {engineeringFolder}";
                if (publishFailures.Count > 0) Application.ShowAlertDialog(Status);
                if (PreviewEnabled) UpdatePreview();
            }
            catch (System.Exception exception)
            {
                Status = "PDF 发布失败：" + exception.Message;
                PdfPublisherService.WritePublishDiagnostic("发布入口异常" + System.Environment.NewLine + exception + System.Environment.NewLine);
                Application.ShowAlertDialog(Status);
            }
            finally
            {
                _publisher.CleanupPreparedPages(preparedPages);
                TryRestoreActiveDocument(initialDocument);
                IsPublishing = false;
            }
        }

        private void LocateValidationIssue(SheetValidationIssue issue)
        {
            var sheet = issue?.Sheet;
            if (sheet == null) return;
            try
            {
                var document = FindOpenDocument(sheet.SourceFile);
                if (document == null && !string.IsNullOrWhiteSpace(sheet.SourceFile) && System.IO.File.Exists(sheet.SourceFile))
                    document = Application.DocumentManager.Open(sheet.SourceFile, false);
                if (document == null) throw new InvalidOperationException("找不到对应 DWG：" + sheet.SourceFile);
                Application.DocumentManager.MdiActiveDocument = document;
                if (!string.IsNullOrWhiteSpace(sheet.SourceLayout))
                {
                    var layout = string.Equals(sheet.SourceLayout, "模型空间", StringComparison.OrdinalIgnoreCase) ? "Model" : sheet.SourceLayout;
                    Autodesk.AutoCAD.DatabaseServices.LayoutManager.Current.CurrentLayout = layout;
                }
                using (var view = document.Editor.GetCurrentView())
                {
                    var width = Math.Max(Math.Abs(sheet.MaxX - sheet.MinX), 1d);
                    var height = Math.Max(Math.Abs(sheet.MaxY - sheet.MinY), 1d);
                    var ratio = view.Height <= 1e-9 ? 1d : view.Width / view.Height;
                    if (width / height > ratio) height = width / ratio; else width = height * ratio;
                    view.CenterPoint = new Autodesk.AutoCAD.Geometry.Point2d((sheet.MinX + sheet.MaxX) / 2d, (sheet.MinY + sheet.MaxY) / 2d);
                    view.Width = width * 1.15d; view.Height = height * 1.15d;
                    document.Editor.SetCurrentView(view);
                }
                document.Editor.UpdateScreen();
                Status = "已定位：" + sheet.SourceFileName + " / " + sheet.SourceLayout + " / 图框 " + sheet.FrameDisplay;
            }
            catch (Exception exception) { Application.ShowAlertDialog("无法定位图框：" + exception.Message); }
        }

        public async System.Threading.Tasks.Task<string> CreatePrintPreviewAsync(SheetItem sheet)
        {
            if (sheet == null) throw new InvalidOperationException("请先选择一张图纸。");
            var initialDocument = Application.DocumentManager.MdiActiveDocument;
            Document sourceDocument = null;
            var openedForPreview = false;
            try
            {
                sourceDocument = FindOpenDocument(sheet.SourceFile);
                if (sourceDocument == null && !string.IsNullOrWhiteSpace(sheet.SourceFile) && System.IO.File.Exists(sheet.SourceFile))
                {
                    sourceDocument = Application.DocumentManager.Open(sheet.SourceFile, true);
                    openedForPreview = true;
                }
                if (sourceDocument == null || sourceDocument.Database == null)
                    throw new InvalidOperationException("找不到对应 DWG：" + sheet.SourceFile);
                Application.DocumentManager.MdiActiveDocument = sourceDocument;
                string previewPath = null;
                await CadCommandContext.ExecuteAsync(() => previewPath = _publisher.PreparePreviewPage(sourceDocument, sheet, _selectedProject));
                return previewPath;
            }
            finally
            {
                if (openedForPreview && sourceDocument != null)
                    try { sourceDocument.CloseAndDiscard(); } catch { }
                TryRestoreActiveDocument(initialDocument);
            }
        }

        public async System.Threading.Tasks.Task CreatePrintPreviewsAsync(
            System.Collections.Generic.IEnumerable<SheetItem> sourceSheets,
            System.Action<int, int, SheetItem, string, System.Exception> completed)
        {
            var sheets = (sourceSheets ?? Enumerable.Empty<SheetItem>()).Where(x => x != null).ToList();
            if (sheets.Count == 0) return;
            var initialDocument = Application.DocumentManager.MdiActiveDocument;
            var processed = 0;
            try
            {
                foreach (var group in sheets.GroupBy(x => x.SourceFile ?? string.Empty, StringComparer.OrdinalIgnoreCase))
                {
                    var groupSheets = group.ToList();
                    Document sourceDocument = null;
                    var openedForPreview = false;
                    var groupProcessed = 0;
                    try
                    {
                        sourceDocument = FindOpenDocument(group.Key);
                        if (sourceDocument == null && !string.IsNullOrWhiteSpace(group.Key) && System.IO.File.Exists(group.Key))
                        {
                            sourceDocument = Application.DocumentManager.Open(group.Key, true);
                            openedForPreview = true;
                        }
                        if (sourceDocument == null || sourceDocument.Database == null)
                        {
                            foreach (var sheet in groupSheets)
                            {
                                processed++;
                                groupProcessed++;
                                completed?.Invoke(processed, sheets.Count, sheet, null,
                                    new InvalidOperationException("找不到对应 DWG：" + sheet.SourceFile));
                            }
                            continue;
                        }

                        Application.DocumentManager.MdiActiveDocument = sourceDocument;
                        foreach (var sheet in groupSheets)
                        {
                            string previewPath = null;
                            System.Exception error = null;
                            try
                            {
                                await CadCommandContext.ExecuteAsync(() =>
                                    previewPath = _publisher.PreparePreviewPage(sourceDocument, sheet, _selectedProject));
                            }
                            catch (System.Exception exception) { error = exception; }
                            processed++;
                            groupProcessed++;
                            completed?.Invoke(processed, sheets.Count, sheet, previewPath, error);
                        }
                    }
                    catch (System.Exception exception)
                    {
                        foreach (var sheet in groupSheets.Skip(groupProcessed))
                        {
                            processed++;
                            completed?.Invoke(processed, sheets.Count, sheet, null, exception);
                        }
                    }
                    finally
                    {
                        if (openedForPreview && sourceDocument != null)
                            try { sourceDocument.CloseAndDiscard(); } catch { }
                    }
                }
            }
            finally { TryRestoreActiveDocument(initialDocument); }
        }

        private void EditValidationIssue(SheetValidationIssue issue)
        {
            var sheet = issue?.Sheet;
            if (sheet == null) return;
            // Match by the actual block name first (reliable), then fall back to
            // paper size for entries restored from an older project file that did
            // not record the block name.
            var frames = _store.ResolveInsertionFrames(_selectedProject);
            var frame = !string.IsNullOrWhiteSpace(sheet.FrameRegistrationId)
                ? frames.FirstOrDefault(x => string.Equals(x.RegistrationId, sheet.FrameRegistrationId, StringComparison.OrdinalIgnoreCase))
                : frames.FirstOrDefault(x => !string.IsNullOrWhiteSpace(sheet.BlockName)
                    && x.MatchesBlockName(sheet.BlockName))
                    ?? frames.FirstOrDefault(x => string.Equals(x.BlockName, sheet.Frame, StringComparison.OrdinalIgnoreCase));
            if (frame == null) { Application.ShowAlertDialog("当前工程没有找到图框登记：" + (string.IsNullOrWhiteSpace(sheet.BlockName) ? sheet.Frame : sheet.BlockName)); return; }
            if (!frame.IsCompanyFrame) SelectedFrame = frame;
            var document = FindOpenDocument(sheet.SourceFile);
            if (document == null && !string.IsNullOrWhiteSpace(sheet.SourceFile) && System.IO.File.Exists(sheet.SourceFile)) document = Application.DocumentManager.Open(sheet.SourceFile, false);
            if (document == null) { Application.ShowAlertDialog("找不到对应 DWG：" + sheet.SourceFile); return; }
            Application.DocumentManager.MdiActiveDocument = document;
            new FrameRegistrationService().Edit(document, frame);
        }

        public string SaveAllOpenCadFiles()
        {
            var projectPaths = CadFiles.Select(x => x.Path).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            if (projectPaths.Count == 0) return "当前工程 CAD 文件列表为空。";
            var documents = projectPaths.Select(FindOpenDocument).Where(x => x?.Database != null).Distinct().ToList();
            if (documents.Count == 0) return "当前工程没有正在打开的 CAD 文件，无需保存。";
            var saved = 0;
            var failures = new System.Collections.Generic.List<string>();
            var active = Application.DocumentManager.MdiActiveDocument;
            foreach (var document in documents)
            {
                var path = SafeDocumentPath(document);
                if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathRooted(path))
                {
                    failures.Add(document.Name + "：图纸尚未命名，无法按原路径保存");
                    continue;
                }
                try
                {
                    if (document.IsReadOnly)
                    {
                        failures.Add(System.IO.Path.GetFileName(path) + "：文件以只读方式打开，无法保存");
                        continue;
                    }
                    // 让 AutoCAD 自己执行 QSAVE，避免插件直接 SaveAs 正在使用的数据库导致原生崩溃。
                    Application.DocumentManager.MdiActiveDocument = document;
                    document.SendStringToExecute("_.QSAVE ", true, false, false);
                    saved++;
                }
                catch (System.Exception exception)
                {
                    failures.Add(System.IO.Path.GetFileName(path) + "：" + exception.Message);
                }
            }
            TryRestoreActiveDocument(active);
            var message = "当前工程有 " + documents.Count + " 个 CAD 文件正在打开，已向 AutoCAD 请求保存 " + saved + " 个。";
            if (failures.Count > 0) message += "\r\n失败 " + failures.Count + " 个：\r\n" + string.Join("\r\n", failures);
            Status = message;
            return message;
        }

        public void RefreshPreview()
        {
            if (!PreviewEnabled)
            {
                Status = "请先勾选“在 CAD 中显示当前子项目图框范围”。";
                return;
            }
            UpdatePreview();
            Status = "已更新当前子项目的图框预览。";
        }

        private static void PumpPublishingUi()
        {
            System.Windows.Forms.Application.DoEvents();
            try { Application.UpdateScreen(); } catch { }
        }

        private static string SafeDocumentPath(Document document)
        {
            try
            {
                if (document == null || document.Database == null) return string.Empty;
                return string.IsNullOrWhiteSpace(document.Database.Filename) ? document.Name : document.Database.Filename;
            }
            catch { return string.Empty; }
        }

        private static string PreferredDocumentPath(Document document)
        {
            if (document == null) return string.Empty;
            foreach (var candidate in OpenDocumentAliases(document).OrderBy(path =>
                string.Equals(System.IO.Path.GetExtension(path), ".dwg", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            {
                try
                {
                    if (string.Equals(System.IO.Path.GetExtension(candidate), ".dwg", StringComparison.OrdinalIgnoreCase)
                        && System.IO.Path.IsPathRooted(candidate) && System.IO.File.Exists(candidate))
                        return System.IO.Path.GetFullPath(candidate);
                }
                catch { }
            }
            return SafeDocumentPath(document);
        }

        private static void WriteScanStage(string message)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(UserDataPaths.LogsDirectory, "BatchPdfPublisher.scan.log"),
                    DateTime.Now.ToString("O") + " " + message + Environment.NewLine);
            }
            catch { }
        }

        private static Document FindOpenDocument(string sourcePath)
        {
            if (string.IsNullOrWhiteSpace(sourcePath)) return Application.DocumentManager.MdiActiveDocument;
            var requestedFull = NormalizeCadPath(sourcePath);
            var requestedName = System.IO.Path.GetFileName(requestedFull);
            var documents = new System.Collections.Generic.List<Document>();
            var active = Application.DocumentManager.MdiActiveDocument;
            if (active != null) documents.Add(active);
            foreach (Document candidate in Application.DocumentManager)
            {
                if (candidate != null && !documents.Contains(candidate)) documents.Add(candidate);
            }
            foreach (var candidate in documents)
            {
                foreach (var alias in OpenDocumentAliases(candidate))
                    if (string.Equals(NormalizeCadPath(alias), requestedFull, StringComparison.OrdinalIgnoreCase)) return candidate;
            }

            // Some TArch hosts expose only the drawing name through Document.Name.
            var nameMatches = documents.Where(candidate => OpenDocumentAliases(candidate).Any(alias =>
                string.Equals(CleanCadDisplayName(System.IO.Path.GetFileName(alias)), CleanCadDisplayName(requestedName), StringComparison.OrdinalIgnoreCase))).ToList();
            return nameMatches.Count == 1 ? nameMatches[0] : null;
        }

        private static void TryRestoreActiveDocument(Document document)
        {
            if (document == null) return;
            try
            {
                foreach (Document openDocument in Application.DocumentManager)
                    if (ReferenceEquals(openDocument, document))
                    {
                        Application.DocumentManager.MdiActiveDocument = document;
                        return;
                    }
            }
            catch { }
        }

        private static System.Collections.Generic.IEnumerable<string> OpenDocumentAliases(Document document)
        {
            var aliases = new System.Collections.Generic.List<string>();
            try { if (!string.IsNullOrWhiteSpace(document?.Database?.Filename)) aliases.Add(document.Database.Filename); } catch { }
            try { if (!string.IsNullOrWhiteSpace(document?.Name)) aliases.Add(document.Name); } catch { }
            return aliases.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static string NormalizeCadPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                // 【修复】统一路径规范化，处理相对路径和路径分隔符
                var normalizedPath = System.IO.Path.GetFullPath(path.Trim());
                // 确保使用标准路径分隔符
                return normalizedPath.Replace(System.IO.Path.AltDirectorySeparatorChar, System.IO.Path.DirectorySeparatorChar);
            }
            catch { return path.Trim(); }
        }

        private static string SheetPublishLabel(SheetItem sheet)
        {
            if (sheet == null) return "未知图纸";
            return string.Join(" · ", new[]
            {
                System.IO.Path.GetFileName(sheet.SourceFile), sheet.SheetNumber, sheet.SheetName
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
        }

        private static string DescribeOpenDocuments()
        {
            var names = new System.Collections.Generic.List<string>();
            foreach (Document document in Application.DocumentManager)
            {
                try
                {
                    names.Add("Name=" + document.Name + ", Database=" + document.Database?.Filename);
                }
                catch { }
            }
            return string.Join(" | ", names);
        }

        public int GetProjectAutoSaveMinutes(ProjectProfile project = null)
        {
            var target = project ?? SelectedProject;
            return target != null && target.AutoSaveMinutes.HasValue
                ? target.AutoSaveMinutes.Value
                : ProjectAutoSaveService.CurrentCadMinutes();
        }

        public void SetProjectAutoSaveMinutes(int minutes)
        {
            if (SelectedProject == null) return;
            minutes = Math.Max(0, Math.Min(600, minutes));
            SelectedProject.AutoSaveMinutes = minutes;
            ProjectAutoSaveService.ApplyInterval(minutes);
            SaveCurrentProject();
            Status = minutes == 0
                ? "已关闭 CAD 和当前项目的定时自动保存。"
                : "自动保存间隔已设为 " + minutes + " 分钟，并已同步到 CAD 的 SAVETIME。";
        }

        public string SaveProjectAutoSaveNow()
        {
            if (SelectedProject == null) return "请先选择工程。";
            System.Collections.Generic.List<string> failures;
            var saved = ProjectAutoSaveService.SaveNow(SelectedProject, out failures);
            var message = saved == 0
                ? "当前工程没有正在打开的 CAD 文件可保存。"
                : "已生成 " + saved + " 个可直接打开的自动保存 DWG。";
            if (failures.Count > 0) message += "\r\n失败 " + failures.Count + " 个：\r\n" + string.Join("\r\n", failures);
            Status = message;
            return message;
        }

        /// <summary>Compatibility entry point retained for older UI callers.</summary>
        public int SyncAutoSaveFiles()
        {
            if (SelectedProject == null) return 0;
            System.Collections.Generic.List<string> failures;
            var saved = ProjectAutoSaveService.SaveNow(SelectedProject, out failures);
            Status = failures.Count == 0
                ? "已生成 " + saved + " 个可直接打开的自动保存 DWG。"
                : "自动保存完成 " + saved + " 个，失败 " + failures.Count + " 个。";
            return saved;
        }

        private static string CleanCadDisplayName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var text = value.Trim();
            if (text[0] == '[')
            {
                var end = text.IndexOf(']');
                if (end >= 0 && end + 1 < text.Length) text = text.Substring(end + 1).Trim();
            }
            return text;
        }

        private static bool IsSheetInDocument(SheetItem sheet, Document document, string currentFile)
        {
            if (sheet == null || document == null) return false;
            if (string.IsNullOrWhiteSpace(sheet.SourceFile)) return true;
            if (!string.IsNullOrWhiteSpace(currentFile) && string.Equals(sheet.SourceFile, currentFile, StringComparison.OrdinalIgnoreCase)) return true;
            try { return ReferenceEquals(FindOpenDocument(sheet.SourceFile), document); }
            catch { return false; }
        }

        private static bool IsSheetInCurrentSpace(SheetItem sheet, Document document, string currentFile)
        {
            if (!IsSheetInDocument(sheet, document, currentFile)) return false;
            if (string.IsNullOrWhiteSpace(sheet.SourceLayout)) return true;
            try
            {
                var currentLayout = Autodesk.AutoCAD.DatabaseServices.LayoutManager.Current.CurrentLayout;
                var sheetLayout = sheet.SourceLayout.Trim();
                if (string.Equals(sheetLayout, "模型空间", StringComparison.OrdinalIgnoreCase) || string.Equals(sheetLayout, "Model", StringComparison.OrdinalIgnoreCase))
                    return string.Equals(currentLayout, "Model", StringComparison.OrdinalIgnoreCase);
                return !string.Equals(currentLayout, "Model", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(sheetLayout, currentLayout, StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        private static bool IsSourceAvailable(string sourceFile)
        {
            if (string.IsNullOrWhiteSpace(sourceFile)) return false;
            if (FindOpenDocument(sourceFile) != null) return true;
            try { return System.IO.File.Exists(sourceFile); } catch { return false; }
        }

        private static bool IsSourceInSet(string sourceFile, HashSet<string> fullPaths, HashSet<string> uniqueNames)
        {
            if (string.IsNullOrWhiteSpace(sourceFile)) return false;
            if (fullPaths.Contains(sourceFile)) return true;
            try
            {
                if (fullPaths.Contains(System.IO.Path.GetFullPath(sourceFile))) return true;
                return uniqueNames.Contains(System.IO.Path.GetFileName(sourceFile));
            }
            catch { return false; }
        }

        private static bool IsSameSourcePath(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                if (string.Equals(System.IO.Path.GetFullPath(left), System.IO.Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase)) return true;
                return string.Equals(System.IO.Path.GetFileName(left), System.IO.Path.GetFileName(right), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void WritePublishStage(string message)
        {
            PdfPublisherService.WritePublishDiagnostic(message);
        }

        private bool ConfirmTianzhengPublish(System.Collections.Generic.IEnumerable<SheetItem> sheets)
        {
            if (CadCompatibilityService.IsTianzhengHostLoaded()) return true;
            var sourcePaths = sheets.Select(x => x.SourceFile).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var detected = CadFiles.Where(x => x.IsTianzheng && sourcePaths.Contains(x.Path, StringComparer.OrdinalIgnoreCase)).Select(x => x.DisplayName).ToList();
            if (detected.Count == 0)
            {
                var active = Application.DocumentManager.MdiActiveDocument;
                try
                {
                    if (active != null && CadCompatibilityService.IsTianzhengDrawing(active.Database))
                        detected.Add(System.IO.Path.GetFileName(SafeDocumentPath(active)));
                }
                catch { }
            }
            if (detected.Count == 0) return true;
            var message = "检测到天正图纸，但当前 AutoCAD 进程没有加载天正运行环境：\r\n\r\n"
                + string.Join("\r\n", detected.Take(6))
                + (detected.Count > 6 ? "\r\n…另有 " + (detected.Count - 6) + " 个文件" : string.Empty)
                + "\r\n\r\n直接发布可能缺少天正专业对象。建议取消，改用对应版本天正打开插件后再发布。\r\n仍要继续吗？";
            return System.Windows.Forms.MessageBox.Show(message, "天正图纸兼容性提醒",
                System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Warning,
                System.Windows.Forms.MessageBoxDefaultButton.Button2) == System.Windows.Forms.DialogResult.Yes;
        }

        private static bool ConfirmFilesSavedBeforePublish()
        {
            const string message = "发布过程会依次激活或打开工程 DWG。\r\n\r\n"
                + "请先保存所有正在编辑的 CAD 文件，避免未保存修改影响发布内容。\r\n"
                + "插件只会关闭它为本次发布自动打开的 DWG，不会关闭您原本已打开的文件。\r\n\r\n"
                + "确认已保存并继续发布吗？";
            return System.Windows.Forms.MessageBox.Show(message, "发布前请先保存 CAD",
                System.Windows.Forms.MessageBoxButtons.OKCancel, System.Windows.Forms.MessageBoxIcon.Warning,
                System.Windows.Forms.MessageBoxDefaultButton.Button2) == System.Windows.Forms.DialogResult.OK;
        }

        public void Dispose()
        {
            PublishPlanStore.FramesChanged -= ReloadFrames;
            _preview.Dispose();
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string propertyName = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    }

    public sealed class RelayCommand : ICommand
    {
        private readonly Action _execute; private readonly Func<bool> _canExecute;
        public RelayCommand(Action execute, Func<bool> canExecute = null) { _execute = execute; _canExecute = canExecute; }
        public bool CanExecute(object parameter) => _canExecute == null || _canExecute();
        public void Execute(object parameter) => _execute();
        public event EventHandler CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    }
}
