using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static BatchPdfPublisher.Views.DoorWindowWpfUi;

namespace BatchPdfPublisher.Views
{
    internal sealed partial class DoorWindowElevationForm : Window
    {
        private readonly Document _document;
        private DoorWindowScheduleReadResult _source;
        private DoorWindowScheduleReadResult _baseSource;
        private DoorWindowScheduleReadResult _registeredSource;
        private readonly BindingList<DoorWindowScheduleItem> _rows = new BindingList<DoorWindowScheduleItem>();
        private readonly HashSet<string> _removedRows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly DataGrid _grid = new DataGrid();
        private readonly DoorWindowElevationPreviewControl _preview = new DoorWindowElevationPreviewControl();
        private readonly TextBlock _sourceLabel = Text("", 12, true);
        private readonly TextBlock _status = Text("", 12, true);
        private static readonly string[] DoorWindowTypes = { "普通窗", "高窗", "带形窗", "转角窗", "拱形窗", "凸窗", "百叶窗", "甲级防火窗", "乙级防火窗", "丙级防火窗", "防火窗（等级待确认）", "普通门", "推拉门", "甲级防火门", "乙级防火门", "丙级防火门", "防火门（等级待确认）", "人防门", "百叶门", "门联窗", "洞口", "待确认" };
        private static readonly string[] OpeningTypes = DoorWindowTypes.Where(type => type != "待确认" && type != "洞口").ToArray();
        private readonly ComboBox _batchType = Combo(new[] { "不修改" }.Concat(DoorWindowTypes).ToArray());
        private readonly ComboBox _filterType = Combo(new[] { "全部类型" }.Concat(DoorWindowTypes).ToArray());
        private readonly ComboBox _batchDivision = Combo(new[] { "不修改", "未设置", "单扇", "双扇等分", "三扇等分", "四扇等分", "五扇等分", "拱形亮子", "上亮", "侧亮", "上亮+侧亮", "门联窗", "自定义" });
        private readonly ComboBox _batchOpening = Combo(new[] { "不修改", "未设置", "固定", "左平开", "右平开", "双扇平开", "左推拉", "右推拉", "双向推拉", "上悬", "下悬", "中悬", "百叶", "自定义" });
        private readonly ComboBox _drawingScale = new ComboBox
        {
            IsEditable = true, Text = "1:50", ItemsSource = new[] { "1:20", "1:25", "1:30", "1:50", "1:100" }
        };
        private readonly CheckBox _insertFrame = new CheckBox { Content = "插入图框排版", Margin = new Thickness(0, 8, 0, 6) };
        private readonly CheckBox _useTianzhengTitle = new CheckBox { Content = "使用天正图名标注", IsChecked = true, Margin = new Thickness(0, 8, 0, 6) };
        private bool _showFloorStatistics;
        private bool _floorSourcesCleared;
        private bool _baseSourceWasLayered;
        private readonly List<FloorScheduleSource> _floorSources = new List<FloorScheduleSource>();
        private readonly ComboBox _templateChoice = new ComboBox { MinHeight = 30 };
        private readonly DoorWindowElevationStore _store;
        private readonly DoorWindowElevationTemplateStore _templateStore = new DoorWindowElevationTemplateStore();
        private bool _propagatingGridEdit;

        private sealed class FloorScheduleSource
        {
            public string FloorName;
            public int FloorCount;
            public string SourceHandle;
            public string SourceColumnName;
            public string SourceLabel;
            public string CadRegistrationStoreyId;
            public string[] CadRegistrationFloorNames;
            public int CadRegistrationFloorCount;
            public List<DoorWindowScheduleItem> Items = new List<DoorWindowScheduleItem>();
        }

        public DoorWindowElevationForm(Document document, DoorWindowScheduleReadResult source)
        {
            _document = document;
            _source = _baseSource = source ?? throw new ArgumentNullException(nameof(source));
            var project = new PublishPlanStore().GetActiveProject();
            _store = new DoorWindowElevationStore(project);
            _manualRowsPath = DoorWindowElevationStore.ManualRowsPath(project);
            _manualRows = DoorWindowElevationStore.LoadManualRows(_manualRowsPath);
            Setup(this, "批量门窗立面", 1380, 790, 870, 535);
            BppDialog.ConfigureWindow(this);
            Content = Build();
            LoadSource(source);
            EventHandler load = null;
            load = (sender, args) =>
            {
                ContentRendered -= load;
                if (!RestoreSavedSession()) LoadRegisteredFloors();
                SelectFirstRow();
            };
            ContentRendered += load;
            Closing += (sender, args) => SavePreferences(false);
            Closed += (sender, args) => _closed = true;
        }

        private void LoadSource(DoorWindowScheduleReadResult source)
        {
            if (source != null && source.HasFloorStatistics && LoadFloorStatisticsSource(source)) return;
            _source = source; _rows.RaiseListChangedEvents = false; _rows.Clear();
            var prepared = new List<DoorWindowScheduleItem>();
            var preferences = _store.LoadForActiveProject();
            var savedScale = preferences.Select(x => x.DrawingScale).FirstOrDefault(x => x > 0); if (savedScale > 0) _drawingScale.Text = "1:" + savedScale;
            foreach (var original in source.Items)
            {
                var item = CloneScheduleItem(original);
                ApplyPreferences(item, preferences);
                prepared.Add(item);
            }
            ApplySashWidthVariants(prepared, preferences);
            prepared.RemoveAll(IsRemovedFromTable);
            prepared.AddRange(_manualRows);
            foreach (var item in prepared) UpdateStatus(item);
            foreach (var item in DoorWindowTypeOrdering.Sort(prepared)) _rows.Add(item);
            DoorWindowTypeOrdering.Renumber(_rows);
            _rows.RaiseListChangedEvents = true; _rows.ResetBindings();
            _sourceLabel.Text = source.SourceDxfName + " · Handle " + source.SourceHandle + " · " + source.Adapter + " · " + CadCompatibilityService.DescribeTianzhengHost();
            RefreshFloorView(); UpdateSummary(); UpdatePreview();
            Dispatcher.BeginInvoke(new Action(SelectFirstRow));
        }

        private bool LoadFloorStatisticsSource(DoorWindowScheduleReadResult source)
        {
            if (source == null || !source.HasFloorStatistics) return false;
            _floorSourcesCleared = false;
            _baseSourceWasLayered = true;
            _baseSource = source; _floorSources.Clear();
            _registeredSource = null;
            var preferences = _store.LoadForActiveProject();
            _floorSources.AddRange(source.FloorColumns.Select(column => ReadFloorSource(source, column, preferences)));
            _showFloorStatistics = true;
            RebuildFloorStatistics();
            _status.Text = "已识别该表包含分层统计，已自动开启每层单独统计。";
            return true;
        }

        private static void ApplyPreferences(DoorWindowScheduleItem item, IEnumerable<DoorWindowElevationPreference> preferences)
        {
            var exact = ExactPreference(item, preferences);
            var preference = exact
                ?? FindSashFamilyPreference(item, preferences)
                ?? preferences.FirstOrDefault(x => string.Equals(x.Code, item.Code, StringComparison.OrdinalIgnoreCase));
            item.ElevationType = DoorWindowElevationSuggestionService.ResolveSavedType(item, preference?.ElevationType);
            if (item.ElevationType == "门") item.ElevationType = "普通门";
            else if (item.ElevationType == "窗") item.ElevationType = "普通窗";
            else if (item.ElevationType == "防火窗") item.ElevationType = "防火窗（等级待确认）";
            if (preference == null) return;
            item.IsSashDivisionReference = exact?.IsSashDivisionReference == true;
            item.DivisionPreset = preference.DivisionPreset;
            item.OpeningMode = preference.OpeningMode == "推拉" ? "右推拉" : preference.OpeningMode;
            item.HasInstallationGap = preference.HasInstallationGap; item.InstallationGap = preference.InstallationGap > 0 ? preference.InstallationGap : 20d;
            item.HasOuterFrame = preference.HasOuterFrame; item.OuterFrameWidth = preference.OuterFrameWidth > 0 ? preference.OuterFrameWidth : 50d;
            item.HasMullion = preference.HasMullion; item.MullionWidth = preference.MullionWidth > 0 ? preference.MullionWidth : 50d; item.DoorFrameType = string.IsNullOrWhiteSpace(preference.DoorFrameType) ? "N型" : preference.DoorFrameType; item.DoorFrameWidth = Math.Max(0d, preference.DoorFrameWidth);
            item.CustomColumnRatios = preference.CustomColumnRatios; item.CustomRowRatios = preference.CustomRowRatios; item.CustomColumnWidths = preference.CustomColumnWidths; item.CustomRowHeights = preference.CustomRowHeights;
            item.CellOpeningModes = preference.CellOpeningModes; item.CustomCellLayout = preference.CustomCellLayout; item.DoorPlacement = preference.DoorPlacement; item.DoorEdgeDistance = preference.DoorEdgeDistance;
            item.BayLeftSide = string.IsNullOrWhiteSpace(preference.BayLeftSide) ? "墙" : preference.BayLeftSide; item.BayRightSide = string.IsNullOrWhiteSpace(preference.BayRightSide) ? "墙" : preference.BayRightSide;
            item.BayLeftDepth = preference.BayLeftDepth > 0d ? preference.BayLeftDepth : 600d; item.BayRightDepth = preference.BayRightDepth > 0d ? preference.BayRightDepth : 600d;
            item.BayLeftCellLayout = preference.BayLeftCellLayout; item.BayRightCellLayout = preference.BayRightCellLayout;
            item.Material = string.IsNullOrWhiteSpace(preference.Material) ? item.Material : preference.Material; ApplySavedAtlas(item, preference); item.Remarks = preference.Remarks;
            if (DoorWindowElevationSuggestionService.IsFireDoorType(preference.ElevationType)
                && (string.IsNullOrWhiteSpace(item.Remarks) || item.Remarks == "甲级防火" || item.Remarks == "乙级防火" || item.Remarks == "丙级防火"))
                item.Remarks = DoorWindowElevationSuggestionService.FireDoorRemark(item.Code);
            if (preference.HasSillHeight && !item.SillHeightFromCadRegistration) { item.SillHeight = preference.SillHeight; item.SillHeightSuppressed = preference.SillHeightSuppressed; }
            item.GenerateFireRescueElevation = preference.GenerateFireRescueElevation;
            if (DoorWindowElevationGeometryBuilder.UsesSashWidthPriority(item) && item.DivisionPreset == "自定义")
            {
                if (string.IsNullOrWhiteSpace(item.CustomCellLayout))
                    item.CustomCellLayout = DoorWindowElevationSuggestionService.ReadLegacyGrid(item, preference.Width, preference.Height);
                DoorWindowElevationSuggestionService.ApplySashDivision(item, item);
            }
        }

        private static DoorWindowElevationPreference ExactPreference(DoorWindowScheduleItem item,
            IEnumerable<DoorWindowElevationPreference> preferences) => preferences.FirstOrDefault(x =>
                string.Equals(x.Code, item.Code, StringComparison.OrdinalIgnoreCase)
                && Math.Abs(x.Width - item.Width) < .01 && Math.Abs(x.Height - item.Height) < .01);

        private static DoorWindowElevationPreference FindSashFamilyPreference(DoorWindowScheduleItem item,
            IEnumerable<DoorWindowElevationPreference> preferences)
        {
            if (!DoorWindowElevationGeometryBuilder.UsesSashWidthPriority(item)) return null;
            var code = DoorWindowElevationSuggestionService.SashFamilyCode(item);
            if (code.Length == 0) return null;
            return preferences.Where(x => string.Equals(x.SourceOpeningCode ?? x.Code, code, StringComparison.OrdinalIgnoreCase)
                    && x.DivisionPreset == "自定义" && !string.IsNullOrWhiteSpace(x.CustomCellLayout))
                .OrderByDescending(x => x.IsSashDivisionReference)
                .ThenBy(x => Math.Abs(x.Width - item.Width)).ThenBy(x => Math.Abs(x.Height - item.Height)).FirstOrDefault();
        }

        private static void ApplySashWidthVariants(IEnumerable<DoorWindowScheduleItem> items,
            IEnumerable<DoorWindowElevationPreference> preferences, DoorWindowScheduleItem edited = null)
        {
            DoorWindowElevationSuggestionService.ApplySashWidthVariants(items, edited,
                item => !string.IsNullOrWhiteSpace(ExactPreference(item, preferences)?.CustomCellLayout));
        }

        private static void ApplySavedAtlas(DoorWindowScheduleItem item, DoorWindowElevationPreference preference)
        {
            var saved = DoorWindowElevationSuggestionService.NormalizeAtlasName(preference == null ? null : preference.AtlasName);
            // 旧版本没有记录“是否手动选择”。其中“无”只能由新版用户主动选出，需按明确选择保留；
            // 其余旧值重新按当前门窗类型推断，使普通门从旧的铝合金默认值迁正为“无”。
            var explicitChoice = preference != null && (preference.AtlasNameExplicitlySelected || string.Equals(saved, "无", StringComparison.Ordinal));
            item.AtlasNameExplicitlySelected = explicitChoice;
            item.AtlasName = explicitChoice
                ? saved
                : DoorWindowElevationSuggestionService.InferAtlas(item.Code, item.ElevationType, item.SourceNote);
        }

        private FloorScheduleSource ReadFloorSource(DoorWindowScheduleReadResult source, DoorWindowFloorColumn column = null,
            IEnumerable<DoorWindowElevationPreference> preferences = null)
        {
            var floor = new FloorScheduleSource
            {
                FloorName = column?.FloorName,
                FloorCount = column?.FloorCount ?? 1,
                SourceHandle = source.SourceHandle,
                SourceColumnName = column?.FloorName,
                CadRegistrationStoreyId = column?.CadRegistrationStoreyId,
                CadRegistrationFloorNames = column?.CadRegistrationFloorNames,
                CadRegistrationFloorCount = column?.FloorCount ?? 1,
                SourceLabel = source.SourceDxfName == "CAD 楼层登记门窗表" ? "楼层登记" : "CAD 门窗表"
            };
            if (column != null && preferences == null) preferences = _store.LoadForActiveProject();
            foreach (var original in source.Items)
            {
                var item = CloneScheduleItem(original);
                if (column != null) item.Quantity = original.FloorQuantities.FirstOrDefault(value =>
                    column.CadRegistrationStoreyId == null ? SameFloor(value.FloorName, column.FloorName)
                        : string.Equals(value.CadRegistrationStoreyId, column.CadRegistrationStoreyId, StringComparison.OrdinalIgnoreCase))?.PerFloorQuantity ?? 0;
                item.FloorQuantities.Clear();
                if (column != null) ApplyPreferences(item, preferences);
                else item.ElevationType = DoorWindowElevationSuggestionService.ResolveSavedType(item, null);
                floor.Items.Add(item);
            }
            return floor;
        }

        private void ChangeFloorStatisticsMode(bool showFloors)
        {
            if (_showFloorStatistics == showFloors) return;
            CommitGridEdits();
            _showFloorStatistics = showFloors;
            RefreshFloorView(); UpdatePreview(); SaveSession();
        }

        private void RebuildFloorStatistics(bool preserveRows = false)
        {
            if (_floorSources.Count == 0) return;
            var registered = _floorSources.Count(IsRegisteredSource);
            var merged = new DoorWindowScheduleReadResult
            {
                SourceDxfName = "分层门窗统计", SourceHandle = string.Join(",", _floorSources.Select(x => x.SourceHandle).Where(x => !string.IsNullOrWhiteSpace(x))),
                Adapter = _floorSources.Count + " 个楼层表"
            };
            var preferences = _store.LoadForActiveProject();
            foreach (var codeGroup in _floorSources.SelectMany(floor => floor.Items.Select(item => new { floor, item }))
                .GroupBy(x => (x.item.Code ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase))
            {
                var variants = codeGroup.GroupBy(x => x.item.Width.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "×" + x.item.Height.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "|" + (x.item.ElevationType ?? string.Empty)
                    + (registered > 0 ? "|" + x.item.SillHeightSuppressed + "|" + x.item.SillHeight.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "")).ToList();
                foreach (var variant in variants)
                {
                    var first = (variant.FirstOrDefault(x => IsRegisteredSource(x.floor) && x.item.Quantity > 0) ?? variant.First()).item;
                    var combined = CloneScheduleItem(first);
                    combined.FloorQuantities.Clear();
                    foreach (var floor in _floorSources)
                    {
                        var quantity = floor.Items.Where(x => string.Equals(x.Code, first.Code, StringComparison.OrdinalIgnoreCase) && Math.Abs(x.Width - first.Width) < .01d && Math.Abs(x.Height - first.Height) < .01d && string.Equals(x.ElevationType, first.ElevationType, StringComparison.Ordinal)
                            && (registered == 0 || (x.SillHeightSuppressed == first.SillHeightSuppressed && x.SillHeight == first.SillHeight))).Sum(x => Math.Max(0, x.Quantity));
                        combined.FloorQuantities.Add(new DoorWindowFloorQuantity { FloorName = floor.FloorName, PerFloorQuantity = quantity,
                            FloorCount = floor.FloorCount, CadRegistrationStoreyId = floor.CadRegistrationStoreyId });
                    }
                    combined.Quantity = combined.FloorQuantities.Sum(x => x.TotalQuantity);
                    merged.Items.Add(combined);
                }
            }
            // 保持原门窗表规则：同一原编号出现不同尺寸/类型时分行，并自动追加 A、B…后缀。
            // 分层统计只负责汇总各层数量，不能把这一可生成场景重新判定为冲突。
            if (registered != _floorSources.Count) TianzhengDoorWindowService.AssignSizeSuffixes(merged.Items);
            if (registered > 0)
            {
                if (registered == _floorSources.Count) merged.SourceDxfName = "CAD 楼层登记门窗表";
                merged.Adapter = registered + " 个登记来源" + (registered == _floorSources.Count
                    ? "" : " · " + (_floorSources.Count - registered) + " 个门窗表来源");
            }
            foreach (var item in merged.Items) ApplyPreferences(item, preferences);
            var current = preserveRows ? CurrentItem : null;
            var selection = preserveRows ? _grid.SelectedItems.OfType<DoorWindowScheduleItem>().ToArray() : Array.Empty<DoorWindowScheduleItem>();
            if (preserveRows)
            {
                for (var index = 0; index < merged.Items.Count; index++)
                {
                    var row = merged.Items[index];
                    var matches = _rows.Where(old => !_manualRows.Contains(old) && string.Equals(old.Code, row.Code, StringComparison.OrdinalIgnoreCase)
                        && Math.Abs(old.Width - row.Width) < .01 && Math.Abs(old.Height - row.Height) < .01
                        && string.Equals(old.CadRegistrationCode, row.CadRegistrationCode, StringComparison.OrdinalIgnoreCase)
                        && old.CadRegistrationSill.Equals(row.CadRegistrationSill)).Take(2).ToList();
                    if (matches.Count != 1) continue;
                    var prior = matches[0];
                    prior.Quantity = row.Quantity;
                    prior.FloorQuantities.Clear(); prior.FloorQuantities.AddRange(row.FloorQuantities);
                    merged.Items[index] = prior;
                }
            }
            ApplySashWidthVariants(merged.Items, preferences);
            foreach (var item in merged.Items) UpdateStatus(item);
            // 分层汇总行直接作为当前网格数据载入，不能再次按普通门窗表流程重建并覆盖楼层明细。
            _source = merged; _rows.RaiseListChangedEvents = false; _rows.Clear();
            foreach (var item in DoorWindowTypeOrdering.Sort(merged.Items.Where(item => !IsRemovedFromTable(item)).Concat(_manualRows))) _rows.Add(item);
            DoorWindowTypeOrdering.Renumber(_rows); _rows.RaiseListChangedEvents = true; _rows.ResetBindings();
            _sourceLabel.Text = merged.SourceDxfName + " · " + merged.Adapter + " · 分层统计";
            RefreshFloorView(); RefreshRows();
            if (current != null && _visibleRows.Contains(current)) _grid.SelectedItem = current;
            foreach (var row in selection)
                if (_visibleRows.Contains(row) && !_grid.SelectedItems.Contains(row)) _grid.SelectedItems.Add(row);
            SelectFirstRow(); UpdateSummary();
            _status.Text = registered > 0 && _registeredSource?.UsedCadRegistrationReference == true
                ? "已用原图门窗表补齐登记编号，登记总数保持一致。"
                : "已统计 " + _floorSources.Count + " 个楼层表；总数量已按普通层直接相加、标准层按单层数量×层数计算。";
        }

        private static DoorWindowScheduleItem CloneScheduleItem(DoorWindowScheduleItem x)
        {
            var clone = new DoorWindowScheduleItem
            {
                Selected = x.Selected, GenerateFireRescueElevation = x.GenerateFireRescueElevation, Sequence = x.Sequence, Code = x.Code, SourceOpeningCode = x.SourceOpeningCode, CadRegistrationCode = x.CadRegistrationCode, CadRegistrationSill = x.CadRegistrationSill, SourceCategory = x.SourceCategory, Width = x.Width, Height = x.Height, Quantity = x.Quantity,
                SourceNote = x.SourceNote, Material = x.Material, AtlasName = x.AtlasName, AtlasNameExplicitlySelected = x.AtlasNameExplicitlySelected, Remarks = x.Remarks, SillHeight = x.SillHeight, SillHeightSuppressed = x.SillHeightSuppressed, SillHeightFromCadRegistration = x.SillHeightFromCadRegistration,
                ElevationType = x.ElevationType,
                DivisionPreset = x.DivisionPreset, OpeningMode = x.OpeningMode, HasInstallationGap = x.HasInstallationGap, InstallationGap = x.InstallationGap,
                HasOuterFrame = x.HasOuterFrame, OuterFrameWidth = x.OuterFrameWidth, HasMullion = x.HasMullion, MullionWidth = x.MullionWidth, DoorFrameType = x.DoorFrameType, DoorFrameWidth = x.DoorFrameWidth,
                DrawingScale = x.DrawingScale, CustomColumnRatios = x.CustomColumnRatios, CustomRowRatios = x.CustomRowRatios, CustomColumnWidths = x.CustomColumnWidths,
                CustomRowHeights = x.CustomRowHeights, CustomCellLayout = x.CustomCellLayout, CellOpeningModes = x.CellOpeningModes, DoorPlacement = x.DoorPlacement, DoorEdgeDistance = x.DoorEdgeDistance,
                BayLeftSide = x.BayLeftSide, BayRightSide = x.BayRightSide, BayLeftDepth = x.BayLeftDepth, BayRightDepth = x.BayRightDepth, BayLeftCellLayout = x.BayLeftCellLayout,
                BayRightCellLayout = x.BayRightCellLayout, Status = x.Status, DivisionFitNote = x.DivisionFitNote,
                IsSashDivisionReference = x.IsSashDivisionReference, SourceRow = x.SourceRow, LockedPage = x.LockedPage
            };
            foreach (var quantity in x.FloorQuantities)
                clone.FloorQuantities.Add(new DoorWindowFloorQuantity { FloorName = quantity.FloorName, PerFloorQuantity = quantity.PerFloorQuantity,
                    FloorCount = quantity.FloorCount, CadRegistrationStoreyId = quantity.CadRegistrationStoreyId });
            return clone;
        }

        private void ApplyBatch()
        {
            var targets = OperationTargets();
            foreach (var item in targets)
            {
                if (Convert.ToString(_batchType.SelectedItem) != "不修改")
                {
                    item.ElevationType = Convert.ToString(_batchType.SelectedItem);
                    DoorWindowElevationSuggestionService.ApplyConstructionDefaults(item);
                    if (!item.AtlasNameExplicitlySelected) item.AtlasName = DoorWindowElevationSuggestionService.InferAtlas(item.Code, item.ElevationType, item.SourceNote);
                }
                if (Convert.ToString(_batchDivision.SelectedItem) != "不修改") item.DivisionPreset = Convert.ToString(_batchDivision.SelectedItem);
                if (Convert.ToString(_batchOpening.SelectedItem) != "不修改") item.OpeningMode = Convert.ToString(_batchOpening.SelectedItem);
                if ((item.ElevationType ?? string.Empty).Contains("窗") && item.SillHeight <= 0d && !item.SillHeightSuppressed && !item.SillHeightFromCadRegistration) item.SillHeight = 900d; NormalizeSillHeight(item);
                UpdateStatus(item);
            }
            RefreshRows(); UpdateSummary(); UpdatePreview(); _status.Text = "已批量修改 " + targets.Count + " 项（蓝色多选行优先，否则使用勾选项）。";
        }

        private void ApplyBatchConstruction()
        {
            CommitGridEdits(); var targets = OperationTargets();
            if (targets.Count == 0) { MessageBox.Show(this, "请先多选或勾选需要修改的门窗。", Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            var dialog = new DoorWindowBatchConstructionForm();
            if (BppDialog.Show(dialog, this) != true) return;
            foreach (var item in targets)
            {
                var normalize = false;
                if (dialog.ApplyGap) { item.HasInstallationGap = dialog.GapEnabled; item.InstallationGap = dialog.Gap; normalize = true; }
                if (dialog.ApplyOuter) { item.HasOuterFrame = dialog.OuterEnabled; item.OuterFrameWidth = dialog.Outer; }
                if (dialog.ApplyMullion) { item.HasMullion = dialog.MullionEnabled; item.MullionWidth = dialog.Mullion; }
                if (dialog.ApplyDoorType) item.DoorFrameType = dialog.DoorType;
                if (normalize) NormalizeActualSizes(item);
                UpdateStatus(item);
            }
            RefreshRows(); UpdateSummary(); UpdatePreview(); _status.Text = "已批量更新 " + targets.Count + " 项门窗的安装缝、外框或分隔框设置。";
        }

        private void ApplyAutomaticSuggestions()
        {
            var targets = OperationTargets();
            foreach (var item in targets) { DoorWindowElevationSuggestionService.Apply(item); UpdateStatus(item); }
            RefreshRows(); UpdateSummary(); UpdatePreview();
        }

        /// <summary>
        /// 明确的回退入口：仅重置可编辑的立面做法，不改变编号、洞口尺寸、数量、来源、图集名称和备注。
        /// 蓝色多选行优先；未多选时按“生成”勾选项处理，避免误把整张表恢复默认。
        /// </summary>
        private void RestoreDefaultStyles()
        {
            CommitGridEdits();
            var targets = OperationTargets();
            if (targets.Count == 0)
            {
                MessageBox.Show(this, "请先多选或勾选需要恢复默认样式的门窗。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var message = "将按当前系统默认重新生成所选 " + targets.Count + " 项的外框、分隔、安装缝、材质和分格。\r\n"
                + "编号、洞口尺寸、数量、来源、图集名称和备注不会改变。\r\n\r\n是否继续？";
            if (MessageBox.Show(this, message, "恢复默认样式", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            foreach (var item in targets)
            {
                DoorWindowElevationSuggestionService.Apply(item);
                UpdateStatus(item);
            }
            RefreshRows(); UpdateSummary(); UpdatePreview();
            _status.Text = "已将 " + targets.Count + " 项门窗恢复为当前默认样式；可继续双击编辑分格。";
        }

        private void LoadTemplateChoices(string selectedId = null)
        {
            _templateChoice.Items.Clear();
            foreach (var template in _templateStore.Load()) _templateChoice.Items.Add(template);
            if (_templateChoice.Items.Count == 0) return;
            var selected = _templateChoice.Items.Cast<DoorWindowElevationTemplate>().ToList().FindIndex(x => string.Equals(x.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            _templateChoice.SelectedIndex = selected >= 0 ? selected : 0;
        }

        private void ApplySelectedTemplate()
        {
            CommitGridEdits();
            var template = _templateChoice.SelectedItem as DoorWindowElevationTemplate;
            if (template == null) { MessageBox.Show(this, "请选择参数模板。", Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            var targets = OperationTargets();
            if (targets.Count == 0) { MessageBox.Show(this, "请先勾选要应用模板的门窗。", Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            foreach (var item in targets) { template.ApplyTo(item); UpdateStatus(item); }
            RefreshRows(); UpdateSummary(); UpdatePreview();
            _status.Text = "已把模板“" + template.Name + "”应用到 " + targets.Count + " 项门窗。";
        }

        private void SaveCurrentAsTemplate()
        {
            CommitGridEdits();
            var item = CurrentItem;
            if (item == null) return;
            UpdateStatus(item);
            if (item.Status != "参数完整，可生成") { MessageBox.Show(this, "当前门窗参数尚未完整，不能保存为模板。", Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            var defaultName = (item.ElevationType ?? "门窗") + "-" + (item.DivisionPreset ?? "分格") + "-" + (item.OpeningMode ?? "开启");
            var name = Prompt(this, "当前门窗保存为方案", "方案名称", defaultName);
            if (string.IsNullOrWhiteSpace(name)) return;
            var existing = _templateStore.Load().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null && MessageBox.Show(this, "模板“" + name + "”已经存在，是否覆盖？", Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var template = DoorWindowElevationTemplate.FromItem(name, item);
            if (existing != null) template.Id = existing.Id;
            _templateStore.Upsert(template); LoadTemplateChoices(template.Id);
            _status.Text = "已保存参数模板“" + name + "”。";
        }

        private void DeleteSelectedTemplate()
        {
            var template = _templateChoice.SelectedItem as DoorWindowElevationTemplate;
            if (template == null) return;
            if (MessageBox.Show(this, "确定删除参数模板“" + template.Name + "”？", Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            _templateStore.Delete(template.Id); LoadTemplateChoices();
            _status.Text = "已删除参数模板“" + template.Name + "”。";
        }

        private void EditCurrentDivision() => EditCurrentDivision(CurrentItem);

        private void EditCurrentDivision(DoorWindowScheduleItem item)
        {
            CommitGridEdits();
            if (item == null) return;
            if (item.Width <= 0 || item.Height <= 0)
            {
                _status.Text = "请先补齐门窗洞口尺寸。";
                return;
            }
            var isManual = _manualRows.Contains(item);
            var generate = false;
            var applied = isManual ? DoorWindowDivisionWindow.EditForPlacement(item, this, out generate)
                : DoorWindowDivisionWindow.Edit(item, this);
            if (!applied) return;
            if (DoorWindowElevationGeometryBuilder.UsesSashWidthPriority(item))
            {
                DoorWindowElevationSuggestionService.ApplySashDivision(item, item);
                if (!isManual)
                    ApplySashWidthVariants(_rows.Where(row => !_manualRows.Contains(row)), _store.LoadForActiveProject(), item);
            }
            foreach (var row in _rows) UpdateStatus(row);
            RefreshRows(); UpdateSummary(); UpdatePreview();
            if (isManual) StoreManualRows();
            if (generate && CanGenerate(item)) GenerateManualElevation(item);
        }

        private void UpdateStatus(DoorWindowScheduleItem item)
        {
            if ((item.Status ?? string.Empty).Contains("同编号")) { item.Selected = false; return; }
            if (double.IsNaN(item.Width) || double.IsInfinity(item.Width) || double.IsNaN(item.Height) || double.IsInfinity(item.Height) || item.Width <= 0 || item.Height <= 0) { item.Status = "缺少洞口尺寸"; item.Selected = false; return; }
            var effectiveGap = item.HasInstallationGap ? item.InstallationGap : 0d;
            if (double.IsNaN(effectiveGap) || double.IsInfinity(effectiveGap) || effectiveGap < 0 || item.Width <= effectiveGap * 2 || item.Height <= effectiveGap * 2) { item.Status = "尺寸小于安装缝"; item.Selected = false; return; }
            if (string.IsNullOrWhiteSpace(item.ElevationType) || item.ElevationType == "待确认") item.Status = "待确认门窗类型";
            else if (string.IsNullOrWhiteSpace(item.DivisionPreset) || item.DivisionPreset == "未设置") item.Status = "待设置分格";
            else if (item.DivisionPreset == "自定义")
            {
                if (DoorWindowElevationGeometryBuilder.ParseCellLayout(item.CustomCellLayout).Count > 0)
                {
                    try { DoorWindowElevationGeometryBuilder.Build(item); item.Status = "参数完整，可生成"; } catch { item.Status = "自定义分格参数无效"; }
                    if (!CanGenerate(item)) item.Selected = false;
                    return;
                }
                var columns = DoorWindowElevationGeometryBuilder.ParseRatios(item.CustomColumnRatios); var rows = DoorWindowElevationGeometryBuilder.ParseRatios(item.CustomRowRatios);
                var openings = (item.CellOpeningModes ?? string.Empty).Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                if (columns.Count == 0 || rows.Count == 0 || openings.Length != columns.Count * rows.Count) item.Status = "待编辑自定义分格";
                else { try { DoorWindowElevationGeometryBuilder.Build(item); item.Status = "参数完整，可生成"; } catch { item.Status = "自定义分格参数无效"; } }
                if (!CanGenerate(item)) item.Selected = false;
                return;
            }
            else if (string.IsNullOrWhiteSpace(item.OpeningMode) || item.OpeningMode == "未设置") item.Status = "待设置开启";
            else if (item.OpeningMode == "自定义") item.Status = "自定义开启将在下一版开放";
            else item.Status = "参数完整，可生成";
            if (!CanGenerate(item)) item.Selected = false;
        }

        private void UpdateSummary()
        {
            var conflicts = _rows.Count(x => (x.Status ?? string.Empty).Contains("同编号") || (x.Status ?? string.Empty).Contains("缺少") || (x.Status ?? string.Empty).Contains("小于"));
            var ready = _rows.Count(x => x.Status == "参数完整，可生成");
            var selected = _rows.Count(x => x.Selected);
            _checkedSummary.Text = "已勾选 " + selected + " 项";
            _insertButton.IsEnabled = selected > 0;
            _clearTableButton.IsEnabled = _rows.Count > 0 || _floorSources.Count > 0 || _baseSource?.Items.Count > 0;
            _emptyTable.Text = _rows.Count > 0 ? "没有匹配的门窗" : "暂无门窗，可拾取门窗表或新建门窗。";
            _headerSummary.Text = "共 " + _rows.Count + " 种门窗";
            _headerSummary.ToolTip = _sourceLabel.Text;
            _status.Text = "参数完整 " + ready + " 项" + (conflicts > 0 ? " · 待检查 " + conflicts + " 项" : string.Empty);
        }

        private static string RemovedRowKey(DoorWindowScheduleItem item) => FormattableString.Invariant(
            $"{(item.SourceOpeningCode ?? item.Code ?? string.Empty).Trim()}\t{item.Width:0.###}\t{item.Height:0.###}\t{item.SourceCategory}\t{item.CadRegistrationCode}\t{item.CadRegistrationSill:R}");

        private bool IsRemovedFromTable(DoorWindowScheduleItem item) => _removedRows.Contains(RemovedRowKey(item));

        private void DeleteTableRow(DoorWindowScheduleItem item)
        {
            if (!_rows.Contains(item) || MessageBox.Show(this, $"从当前门窗统计表删除「{item.Code}」（{item.SizeText}）？",
                "删除门窗", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            CommitGridEdits();
            try
            {
                if (_manualRows.Contains(item))
                {
                    DoorWindowElevationStore.SaveManualRows(_manualRowsPath, _manualRows.Where(row => row != item).ToList());
                    _manualRows.Remove(item);
                    _openingRanges.Remove(item);
                }
                else
                {
                    var key = RemovedRowKey(item);
                    _removedRows.Add(key);
                    try { SaveSession(); }
                    catch { _removedRows.Remove(key); throw; }
                }
                _rows.Remove(item);
                DoorWindowTypeOrdering.Renumber(_rows);
                RefreshRows();
                UpdateSummary();
                UpdatePreview();
                _status.Text = "已删除门窗「" + item.Code + "」。";
            }
            catch (Exception error) { _status.Text = "删除门窗失败：" + error.Message; }
        }

        private void ClearDoorWindowTable()
        {
            if (!_clearTableButton.IsEnabled || MessageBox.Show(this,
                $"清空当前门窗表中的 {_rows.Count} 项门窗以及本表选用的楼层来源？届时可重新拾取门窗表或加载楼层登记。",
                "清空门窗表", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            CommitGridEdits();
            try
            {
                var hadManualRows = _manualRows.Count > 0;
                if (hadManualRows) DoorWindowElevationStore.SaveManualRows(_manualRowsPath, new List<DoorWindowScheduleItem>());
                try { _store.SaveSession(_showFloorStatistics, null, null, null, true, false); }
                catch
                {
                    if (hadManualRows) DoorWindowElevationStore.SaveManualRows(_manualRowsPath, _manualRows);
                    throw;
                }
                _manualRows.Clear();
                _openingRanges.Clear();
                _removedRows.Clear();
                _floorSources.Clear();
                _registeredSource = null;
                _floorSourcesCleared = true;
                _baseSourceWasLayered = false;
                _baseSource = new DoorWindowScheduleReadResult { SourceDxfName = "门窗表", Adapter = "未添加来源" };
                _search.Clear();
                _filterType.SelectedIndex = 0;
                LoadSource(_baseSource);
                _status.Text = "门窗表已清空。可拾取门窗表、新建门窗或重新加载楼层登记。";
            }
            catch (Exception error) { _status.Text = "清空门窗表失败：" + error.Message; }
        }

        private void SavePreferences(bool notify)
        {
            try
            {
                CommitGridEdits();
                if (_manualRows.Count > 0) DoorWindowElevationStore.SaveManualRows(_manualRowsPath, _manualRows);
                var imported = _rows.Where(row => !_manualRows.Contains(row)).ToList();
                if (_registeredSource != null && _floorSources.Any(IsRegisteredSource))
                    _registeredSource.CadRegistrationVersion = BatchPdfPublisher.Features.BuildingModel.Services.CadRegisteredDoorWindowSchedule.SaveSills(
                        _registeredSource.Diagnostic, _registeredSource.CadRegistrationVersion, imported, _registeredSource.CadRegistrationLabels);
                _store.SaveForActiveProject(imported, ParseDrawingScale());
                SaveSession();
                if (notify) MessageBox.Show(this, "门窗类型、分格、开启、安装缝和出图比例已保存到当前项目。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception exception) { if (notify) MessageBox.Show(this, "保存失败：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        private void SaveSession()
        {
            var baseItems = _baseSource?.Items ?? new List<DoorWindowScheduleItem>();
            _store.SaveSession(_showFloorStatistics, _baseSource == null ? null : _baseSource.SourceHandle,
                baseItems.Select(CloneScheduleItem),
                _floorSources.Select(x => new DoorWindowFloorSourcePreference
                {
                    FloorName = x.FloorName,
                    FloorCount = x.FloorCount,
                    SourceHandle = x.SourceHandle,
                    SourceColumnName = x.SourceColumnName,
                    SourceLabel = x.SourceLabel,
                    CadRegistrationStoreyId = x.CadRegistrationStoreyId,
                    CadRegistrationFloorNames = x.CadRegistrationFloorNames,
                    CadRegistrationNameOverride = x.CadRegistrationStoreyId != null && !SameFloor(x.FloorName, x.SourceColumnName) ? x.FloorName : null,
                    CadRegistrationCountOverride = x.CadRegistrationStoreyId != null && x.FloorCount != x.CadRegistrationFloorCount ? (int?)x.FloorCount : null,
                    Items = x.Items.Select(CloneScheduleItem).ToList()
                }), _floorSourcesCleared, _baseSourceWasLayered, _removedRows);
        }

        private bool RestoreSavedSession()
        {
            var session = _store.LoadSession();
            if (session == null) return false;
            try
            {
                _removedRows.UnionWith(session.RemovedRows ?? Enumerable.Empty<string>());
                _floorSourcesCleared = session.FloorSourcesCleared;
                DoorWindowScheduleReadResult baseSource;
                if (!TryReadSourceByHandle(session.BaseSourceHandle, out baseSource) && session.BaseItems?.Count > 0)
                {
                    baseSource = new DoorWindowScheduleReadResult { SourceHandle = session.BaseSourceHandle, SourceDxfName = "已保存门窗表", Adapter = "项目快照" };
                    baseSource.Items.AddRange(session.BaseItems.Select(CloneScheduleItem));
                }
                if (session.FloorSources?.Count > 0)
                {
                    var restored = new List<FloorScheduleSource>();
                    var registration = session.FloorSources.Any(IsRegisteredFloor)
                        ? BatchPdfPublisher.Features.BuildingModel.Services.CadRegisteredDoorWindowSchedule.Load() : null;
                    var restoredRegistrations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var source in session.FloorSources)
                    {
                        var fromRegistration = IsRegisteredFloor(source);
                        var result = fromRegistration ? registration : null;
                        if (!fromRegistration) TryReadSourceByHandle(source.SourceHandle, out result);
                        var columnName = source.SourceColumnName ?? source.FloorName;
                        if (fromRegistration && result != null)
                        {
                            var registeredColumn = result.FloorColumns.FirstOrDefault(value => source.CadRegistrationStoreyId != null
                                ? string.Equals(value.CadRegistrationStoreyId, source.CadRegistrationStoreyId, StringComparison.OrdinalIgnoreCase)
                                : SameFloor(value.FloorName, columnName) || value.CadRegistrationFloorNames?.Any(name => SameFloor(name, columnName)) == true);
                            if (registeredColumn == null || !restoredRegistrations.Add(registeredColumn.CadRegistrationStoreyId)) continue;
                            var registeredFloor = ReadFloorSource(result, registeredColumn);
                            if (source.CadRegistrationStoreyId != null)
                            {
                                registeredFloor.FloorName = source.CadRegistrationNameOverride ?? registeredFloor.FloorName;
                                registeredFloor.FloorCount = source.CadRegistrationCountOverride ?? registeredFloor.FloorCount;
                            }
                            else if (registeredColumn.FloorCount == 1)
                            {
                                registeredFloor.FloorName = source.FloorName;
                                registeredFloor.FloorCount = Math.Max(1, source.FloorCount);
                            }
                            restored.Add(registeredFloor);
                            continue;
                        }
                        var column = result?.FloorColumns.FirstOrDefault(value => SameFloor(value.FloorName, columnName));
                        var floor = result != null && (!result.HasFloorStatistics || column != null) ? ReadFloorSource(result, column)
                            : new FloorScheduleSource { SourceHandle = source.SourceHandle, SourceColumnName = source.SourceColumnName,
                                SourceLabel = source.SourceLabel ?? (fromRegistration ? "楼层登记" : "CAD 门窗表"),
                                CadRegistrationStoreyId = source.CadRegistrationStoreyId,
                                CadRegistrationFloorNames = source.CadRegistrationFloorNames,
                                CadRegistrationFloorCount = source.CadRegistrationCountOverride == null ? source.FloorCount : 0,
                                Items = (source.Items ?? new List<DoorWindowScheduleItem>()).Select(CloneScheduleItem).ToList() };
                        if (floor.Items.Count == 0) continue;
                        foreach (var item in floor.Items)
                            item.ElevationType = DoorWindowElevationSuggestionService.ResolveSavedType(item, null);
                        floor.FloorName = source.FloorName;
                        floor.FloorCount = Math.Max(1, source.FloorCount);
                        restored.Add(floor);
                    }
                    if (restored.Count > 0)
                    {
                        var manual = restored.Where(floor => !IsRegisteredSource(floor)).ToList();
                        restored.RemoveAll(floor => IsRegisteredSource(floor) && manual.Any(other => FloorsOverlap(other, floor)));
                        _baseSource = baseSource ?? _baseSource;
                        _registeredSource = registration;
                        _baseSourceWasLayered = _baseSource.HasFloorStatistics || session.BaseSourceWasLayered;
                        _floorSources.Clear(); _floorSources.AddRange(restored);
                        _showFloorStatistics = session.FloorStatistics;
                        RebuildFloorStatistics();
                        return true;
                    }
                }
                if (baseSource?.Items.Count > 0)
                {
                    _baseSource = baseSource; _showFloorStatistics = session.FloorStatistics;
                    _baseSourceWasLayered = baseSource.HasFloorStatistics || session.BaseSourceWasLayered;
                    LoadSource(baseSource);
                    return true;
                }
                if (session.FloorSourcesCleared)
                {
                    _floorSourcesCleared = true;
                    _baseSourceWasLayered = false;
                    _baseSource = new DoorWindowScheduleReadResult { SourceDxfName = "门窗表", Adapter = "未添加楼层来源" };
                    _showFloorStatistics = session.FloorStatistics;
                    LoadSource(_baseSource);
                    return true;
                }
            }
            catch (Exception exception) { try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "door-window-elevation.log"), DateTime.Now.ToString("O") + " restore session: " + exception + Environment.NewLine); } catch { } }
            return false;
        }

        private static bool IsRegisteredFloor(DoorWindowFloorSourcePreference floor) =>
            floor.CadRegistrationStoreyId != null || floor.SourceLabel == "楼层登记"
            || (string.IsNullOrEmpty(floor.SourceLabel) && string.IsNullOrEmpty(floor.SourceHandle)
                && floor.Items?.Any(item => !string.IsNullOrWhiteSpace(item.CadRegistrationCode)) == true);

        private bool LoadRegisteredFloors(bool returningFromWorkspace = false)
        {
            try
            {
                var source = BatchPdfPublisher.Features.BuildingModel.Services.CadRegisteredDoorWindowSchedule.Load();
                if (source == null) return false;
                MergeRegisteredSources(source, returningFromWorkspace);
                return true;
            }
            catch (Exception ex)
            {
                _status.Text = "加载楼层登记门窗表失败：" + ex.Message;
                return true;
            }
        }

        private bool TryReadSourceByHandle(string text, out DoorWindowScheduleReadResult result)
        {
            result = null; if (string.IsNullOrWhiteSpace(text)) return false;
            long value; if (!long.TryParse(text, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out value)) return false;
            try
            {
                var id = _document.Database.GetObjectId(false, new Handle(value), 0);
                if (id.IsNull || !id.IsValid) return false;
                using (_document.LockDocument()) using (var transaction = _document.Database.TransactionManager.StartTransaction()) result = TianzhengDoorWindowService.Read(transaction.GetObject(id, OpenMode.ForRead, false));
                return result != null;
            }
            catch { return false; }
        }

#if ACAD_R19
        private void Repick()
#else
        private async void Repick()
#endif
        {
            Hide();
            try
            {
                _document.Window.Focus(); ObjectId id = ObjectId.Null;
#if ACAD_R19
                id = PromptForTable();
#else
                await CadCommandContext.ExecuteAsync(() => id = PromptForTable());
#endif
                if (id.IsNull) return;
                DoorWindowScheduleReadResult result;
                using (_document.LockDocument()) using (var transaction = _document.Database.TransactionManager.StartTransaction())
                    result = TianzhengDoorWindowService.Read(transaction.GetObject(id, OpenMode.ForRead, false));
                _baseSource = result; _floorSources.Clear(); _removedRows.Clear();
                _registeredSource = null;
                _floorSourcesCleared = _baseSourceWasLayered = false;
                if (!LoadFloorStatisticsSource(result))
                {
                    _showFloorStatistics = false;
                    LoadSource(result);
                }
            }
            catch (Exception exception) { MessageBox.Show(this, "读取门窗表失败：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { Resume(); }
        }

        private ObjectId PromptForTable()
        {
            var prompt = new PromptEntityOptions("\n请选择天正门窗表：");
            var result = _document.Editor.GetEntity(prompt);
            return result.Status == PromptStatus.OK ? result.ObjectId : ObjectId.Null;
        }

        /// <summary>从 CSV/TSV/Excel 文件导入门窗表数据（无需天正），解析后刷新列表。</summary>
        private void ImportFromFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "门窗表文件 (*.csv;*.tsv;*.txt;*.xlsx)|*.csv;*.tsv;*.txt;*.xlsx|CSV 文件 (*.csv)|*.csv|Excel 文件 (*.xlsx)|*.xlsx",
                Title = "选择门窗表文件"
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                var result = Services.CsvDoorWindowImportService.Read(dialog.FileName);
                _baseSource = result; _floorSources.Clear(); _removedRows.Clear();
                _registeredSource = null;
                _floorSourcesCleared = _baseSourceWasLayered = false;
                _showFloorStatistics = false;
                LoadSource(result);
                _status.Text = "已从文件导入 " + result.Items.Count + " 个门窗。";
            }
            catch (Exception exception) { MessageBox.Show(this, "导入失败：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        private void LocateSource()
        {
            if (_source == null || _source.SourceId.IsNull || !_source.SourceId.IsValid) return;
            try
            {
                using (_document.LockDocument())
                {
                    _document.Editor.SetImpliedSelection(new[] { _source.SourceId });
                    if (_source.HasExtents)
                    {
                        using (var view = _document.Editor.GetCurrentView())
                        {
                            var transform = Matrix3d.PlaneToWorld(view.ViewDirection);
                            transform = Matrix3d.Displacement(view.Target - Point3d.Origin) * transform;
                            transform = Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target) * transform;
                            transform = transform.Inverse();
                            var min = _source.MinPoint.TransformBy(transform); var max = _source.MaxPoint.TransformBy(transform);
                            var width = Math.Max(Math.Abs(max.X - min.X), 1d); var height = Math.Max(Math.Abs(max.Y - min.Y), 1d);
                            var ratio = view.Height <= 1e-9 ? 1d : view.Width / view.Height;
                            if (width / height > ratio) height = width / ratio; else width = height * ratio;
                            view.CenterPoint = new Point2d((min.X + max.X) / 2d, (min.Y + max.Y) / 2d); view.Width = width * 1.25d; view.Height = height * 1.25d;
                            _document.Editor.SetCurrentView(view);
                        }
                    }
                    _document.Window.Focus();
                }
            }
            catch (Exception exception) { MessageBox.Show(this, "定位来源表失败：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        private void OpenLog()
        {
            var path = Path.Combine(UserDataPaths.LogsDirectory, "door-window-elevation.log");
            try { if (!File.Exists(path)) File.WriteAllText(path, "尚无门窗表诊断记录。"); Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception exception) { MessageBox.Show(this, "无法打开日志：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        private void UpdatePreview()
        {
            if (_editButton == null) return;
            var item = CurrentItem;
            _preview.ShowItem(item);
            UpdateInspector(item);
        }

        private void SelectFirstRow()
        {
            if (_grid.SelectedItem == null) _grid.SelectedItem = _visibleRows.Cast<DoorWindowScheduleItem>().FirstOrDefault();
            UpdatePreview();
        }

        private void Resume()
        {
            if (_closed) return;
            Show(); Activate();
        }

#if ACAD_R19
        private void InsertElevations()
#else
        private async void InsertElevations()
#endif
        {
            CommitGridEdits();
            var checkedItems = _rows.Where(x => x.Selected).ToList();
            if (checkedItems.Count == 0) { MessageBox.Show(this, "请先勾选需要生成的门窗。", Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }

            // Revalidate at the point of insertion so a just-edited checkbox or
            // parameter cell cannot leave the row with a stale generation status.
            foreach (var item in checkedItems) UpdateStatus(item);
            RefreshRows(); UpdateSummary();
            var ready = PrepareOutputRows(checkedItems.Where(CanGenerate));
            if (ready.Count == 0)
            {
                var details = checkedItems
                    .GroupBy(x => string.IsNullOrWhiteSpace(x.Status) ? "参数未完整" : x.Status)
                    .Select(x => x.Key + "：" + string.Join("、", x.Select(y => string.IsNullOrWhiteSpace(y.Code) ? "未编号" : y.Code).Take(8)) + (x.Count() > 8 ? " 等" : string.Empty));
                MessageBox.Show(this, "已勾选的门窗均未通过生成校验：\r\n\r\n" + string.Join("\r\n", details) + "\r\n\r\n请补齐上述参数后再插入。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var scale = ParseDrawingScale(); FrameDefinition frame = null; SavePreferences(false);
            // 勾选“插入图框排版”时先弹排版预览：可调排版范围、拖拽门窗顺序，
            // 确认后按调整后的顺序与参数插入。
            DoorWindowElevationInsertionService.DoorWindowLayoutOptions layoutOptions = null;
            if ((_insertFrame.IsChecked == true))
            {
                var saved = DoorWindowLayoutPreviewForm.LoadSavedMargins();
                var title = _useTianzhengTitle.IsChecked == true;
                var scheduleRows = PrepareOutputRows(_rows);
                string rangeStatus = null;
                while (true)
                {
                    var preview = new DoorWindowLayoutPreviewForm(ready, scale, frame, saved.IncludeSchedule,
                        saved.IncludeScheduleNotes, title, scheduleRows, rangeStatus, _document);
                    var insert = BppDialog.Show(preview, this) == true;
                    if (!insert && !preview.RangeRequested) return;
                    ready = preview.OrderedItems.ToList();
                    layoutOptions = preview.Options;
                    frame = preview.SelectedLayoutFrame;
                    if (insert) break;

                    saved = layoutOptions;
                    title = saved.UseTianzhengTitle;
                    var rangeSaved = false;
                    Hide();
                    try
                    {
                        if (!ReferenceEquals(Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument, _document))
                            throw new InvalidOperationException("请切换回打开门窗立面的图纸后重新登记排版范围。");
                        _document.Window.Focus();
#if ACAD_R19
                        using (_document.LockDocument())
                            rangeSaved = FrameLayoutRangeService.PromptAndSaveRange(_document, frame, confirmCompanyUpdate: false);
#else
                        await CadCommandContext.ExecuteAsync(() =>
                            rangeSaved = FrameLayoutRangeService.PromptAndSaveRange(_document, frame, confirmCompanyUpdate: false));
#endif
                        rangeStatus = rangeSaved ? "排版范围已保存。" : "已取消框选，排版范围保留。";
                    }
                    catch (Exception error) { rangeStatus = "登记排版范围失败：" + error.Message; }
                    finally { Resume(); }
                    if (_closed) return;
                }
            }
            else
            {
                // 无图框连续插入：直接构造选项传递图名样式选择。
                layoutOptions = new DoorWindowElevationInsertionService.DoorWindowLayoutOptions { UseTianzhengTitle = (_useTianzhengTitle.IsChecked == true) };
            }
            Hide();
            var progress = new DoorWindowElevationProgressForm(ready.Count);
            try
            {
                var inserted = 0;
                BppDialog.ConfigureWindow(progress);
                Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessWindow(progress);
                _document.Window.Focus();
#if ACAD_R19
                using (_document.LockDocument()) inserted = DoorWindowElevationInsertionService.Insert(_document, ready, scale, frame, progress.Report, layoutOptions);
#else
                await CadCommandContext.ExecuteAsync(() => inserted = DoorWindowElevationInsertionService.Insert(_document, ready, scale, frame, progress.Report, layoutOptions));
#endif
                if (inserted > 0) _status.Text = "已生成 " + inserted + " 个可独立编辑的门窗立面。";
            }
            catch (Exception exception) { MessageBox.Show(this, "插入门窗立面失败：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { if (progress.IsVisible) progress.Close(); Resume(); }
        }

        private int ParseDrawingScale()
        {
            if (!DoorWindowOpeningDialog.TryDrawingScale(_drawingScale.Text, out var value))
                throw new InvalidOperationException("出图比例应填写为 1:50 或正整数。");
            return value;
        }

        private List<DoorWindowScheduleItem> PrepareOutputRows(IEnumerable<DoorWindowScheduleItem> rows)
        {
            if (_showFloorStatistics) return rows.ToList();
            return rows.Select(row =>
            {
                var copy = CloneScheduleItem(row);
                copy.FloorQuantities.Clear();
                return copy;
            }).ToList();
        }

#if ACAD_R19
        private void InsertDoorWindowSchedule()
#else
        private async void InsertDoorWindowSchedule()
#endif
        {
            CommitGridEdits(); SavePreferences(false); Hide();
            try
            {
                _document.Window.Focus(); var inserted = 0;
#if ACAD_R19
                using (_document.LockDocument()) inserted = DoorWindowElevationInsertionService.InsertSchedule(_document, PrepareOutputRows(_rows), ParseDrawingScale());
#else
                await CadCommandContext.ExecuteAsync(() => inserted = DoorWindowElevationInsertionService.InsertSchedule(_document, PrepareOutputRows(_rows), ParseDrawingScale()));
#endif
                if (inserted > 0) MessageBox.Show(this, "已插入 " + inserted + " 行门窗表数据。图集名称和备注可在表格中预先修改。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception exception) { MessageBox.Show(this, "插入门窗表失败：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { Resume(); }
        }

#if ACAD_R19
        private void UpdateGeneratedElevation()
#else
        private async void UpdateGeneratedElevation()
#endif
        {
            CommitGridEdits(); SavePreferences(false); Hide();
            try
            {
                _document.Window.Focus();
                DoorWindowElevationMetadata metadata = null; var count = 0;
#if ACAD_R19
                metadata = DoorWindowElevationMetadataService.PromptForGeneratedElevation(_document, out count);
#else
                await CadCommandContext.ExecuteAsync(() => metadata = DoorWindowElevationMetadataService.PromptForGeneratedElevation(_document, out count));
#endif
                if (metadata == null) return;
                Resume();
                var answer = MessageBox.Show(this,
                    "将原位重新生成门窗“" + (metadata.Code ?? "未编号") + "”，并替换该组 " + count + " 个插件生成对象。\n\n这些对象上的手工修改会被覆盖，是否继续？",
                    "更新已生成立面", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return;
                Hide(); _document.Window.Focus(); var replaced = 0;
#if ACAD_R19
                using (_document.LockDocument()) replaced = DoorWindowElevationInsertionService.Update(_document, metadata, _rows.ToList(), ParseDrawingScale());
#else
                await CadCommandContext.ExecuteAsync(() => replaced = DoorWindowElevationInsertionService.Update(_document, metadata, _rows.ToList(), ParseDrawingScale()));
#endif
                if (replaced > 0) MessageBox.Show(this, "立面已按当前门窗参数和出图比例原位更新。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception exception) { MessageBox.Show(this, "更新门窗立面失败：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { Resume(); }
        }

        private List<DoorWindowScheduleItem> OperationTargets()
        {
            var highlighted = _grid.SelectedItems.OfType<DoorWindowScheduleItem>().ToList();
            return highlighted.Count > 1 ? highlighted : _rows.Where(x => x.Selected).ToList();
        }

        private void OnGridCellValueChanged(DoorWindowScheduleItem source, string property)
        {
            if (_propagatingGridEdit) return;
            var editableBatchProperty = property == "GenerateFireRescueElevation" || property == "ElevationType" || property == "DivisionPreset" || property == "OpeningMode" || property == "HasInstallationGap" || property == "InstallationGap" || property == "HasOuterFrame" || property == "OuterFrameWidth" || property == "HasMullion" || property == "MullionWidth" || property == "DoorFrameType" || property == "DoorFrameWidthDisplay" || property == "Material" || property == "SillHeightDisplay" || property == "AtlasName" || property == "Remarks";
            if (editableBatchProperty && _grid.SelectedItems.Count > 1)
            {
                _propagatingGridEdit = true;
                try
                {
                    foreach (var target in _grid.SelectedItems.OfType<DoorWindowScheduleItem>().Where(row => row != source).ToList())
                    {
                        if (property == "GenerateFireRescueElevation") target.GenerateFireRescueElevation = source.GenerateFireRescueElevation;
                        else if (property == "ElevationType") { target.ElevationType = source.ElevationType; DoorWindowElevationSuggestionService.ApplyConstructionDefaults(target); }
                        else if (property == "DivisionPreset") target.DivisionPreset = source.DivisionPreset;
                        else if (property == "OpeningMode") target.OpeningMode = source.OpeningMode;
                        else if (property == "HasInstallationGap") target.HasInstallationGap = source.HasInstallationGap;
                        else if (property == "InstallationGap") target.InstallationGap = source.InstallationGap;
                        else if (property == "HasOuterFrame") target.HasOuterFrame = source.HasOuterFrame;
                        else if (property == "OuterFrameWidth") target.OuterFrameWidth = source.OuterFrameWidth;
                        else if (property == "HasMullion") target.HasMullion = source.HasMullion;
                        else if (property == "MullionWidth") target.MullionWidth = source.MullionWidth;
                        else if (property == "DoorFrameType") target.DoorFrameType = source.DoorFrameType;
                        else if (property == "DoorFrameWidthDisplay") target.DoorFrameWidth = source.DoorFrameWidth;
                        else if (property == "Material") target.Material = source.Material;
                        else if (property == "SillHeightDisplay") { target.SillHeight = source.SillHeight; target.SillHeightSuppressed = source.SillHeightSuppressed; }
                        else if (property == "AtlasName") { target.AtlasName = source.AtlasName; target.AtlasNameExplicitlySelected = true; }
                        else if (property == "Remarks") target.Remarks = source.Remarks;
                        if (property == "ElevationType" && (target.ElevationType ?? string.Empty).Contains("窗") && target.SillHeight <= 0d && !target.SillHeightSuppressed && !target.SillHeightFromCadRegistration) target.SillHeight = 900d;
                        if (property == "ElevationType" && !target.AtlasNameExplicitlySelected) target.AtlasName = DoorWindowElevationSuggestionService.InferAtlas(target.Code, target.ElevationType, target.SourceNote);
                        NormalizeSillHeight(target);
                        if (property == "InstallationGap" || property == "HasInstallationGap") NormalizeActualSizes(target);
                        UpdateStatus(target);
                    }
                }
                finally { _propagatingGridEdit = false; }
            }
            if (property == "InstallationGap" || property == "HasInstallationGap") NormalizeActualSizes(source);
            if (property == "ElevationType") DoorWindowElevationSuggestionService.ApplyConstructionDefaults(source);
            if (property == "AtlasName") source.AtlasNameExplicitlySelected = true;
            if (property == "ElevationType" && !source.AtlasNameExplicitlySelected)
                source.AtlasName = DoorWindowElevationSuggestionService.InferAtlas(source.Code, source.ElevationType, source.SourceNote);
            if (property == "ElevationType" && (source.ElevationType ?? string.Empty).Contains("窗") && source.SillHeight <= 0d && !source.SillHeightSuppressed && !source.SillHeightFromCadRegistration) source.SillHeight = 900d;
            NormalizeSillHeight(source);
            var typeChanged = property == "ElevationType";
            UpdateStatus(source);
            if (typeChanged) ResortRows(source);
            RefreshRows(); UpdateSummary(); UpdatePreview();
        }

        /// <summary>类型一旦变更即重新归组，保证防火门、防火窗等不会散落在表中。</summary>
        private void ResortRows(DoorWindowScheduleItem current = null)
        {
            _rows.RaiseListChangedEvents = false;
            var ordered = DoorWindowTypeOrdering.Sort(_rows).ToList();
            _rows.Clear(); foreach (var item in ordered) _rows.Add(item);
            DoorWindowTypeOrdering.Renumber(_rows);
            _rows.RaiseListChangedEvents = true; _rows.ResetBindings();
            if (current != null && _visibleRows.Contains(current))
            {
                _grid.SelectedItem = current;
                _grid.ScrollIntoView(current);
            }
        }

        private static void NormalizeSillHeight(DoorWindowScheduleItem item)
        {
            if (item == null) return;
            if (item.SourceNote?.Contains("CAD 楼层登记") == true) return;
            if ((item.ElevationType ?? string.Empty).Contains("窗"))
            {
                if (item.SillHeight < 0d) item.SillHeight = 0d;
            }
            else { item.SillHeight = 0d; item.SillHeightSuppressed = false; }
        }

        private static void NormalizeActualSizes(DoorWindowScheduleItem item)
        {
            if (item == null || item.DivisionPreset != "自定义") return;
            if (DoorWindowElevationGeometryBuilder.UsesSashWidthPriority(item)
                && DoorWindowElevationSuggestionService.ApplySashDivision(item, item)) return;
            var layout = DoorWindowElevationGeometryBuilder.ParseCellLayout(item.CustomCellLayout);
            if (layout.Count > 0)
            {
                var oldWidth = layout.Max(x => x.Right); var oldHeight = layout.Max(x => x.Top);
                var gap = item.HasInstallationGap ? item.InstallationGap : 0d; var nextWidth = item.Width - gap * 2d; var nextHeight = item.Height - gap * 2d;
                if (oldWidth > 0 && oldHeight > 0 && nextWidth > 0 && nextHeight > 0)
                {
                    foreach (var cell in layout) { cell.Left *= nextWidth / oldWidth; cell.Right *= nextWidth / oldWidth; cell.Bottom *= nextHeight / oldHeight; cell.Top *= nextHeight / oldHeight; }
                    item.CustomCellLayout = DoorWindowElevationGeometryBuilder.SerializeCellLayout(layout);
                }
                return;
            }
            var columns = DoorWindowElevationGeometryBuilder.ParseRatios(item.CustomColumnWidths);
            if (columns.Count == 0) columns = DoorWindowElevationGeometryBuilder.ParseRatios(item.CustomColumnRatios);
            var rows = DoorWindowElevationGeometryBuilder.ParseRatios(item.CustomRowHeights);
            if (rows.Count == 0) rows = DoorWindowElevationGeometryBuilder.ParseRatios(item.CustomRowRatios);
            var effectiveGap = item.HasInstallationGap ? item.InstallationGap : 0d; var clearWidth = item.Width - effectiveGap * 2d; var clearHeight = item.Height - effectiveGap * 2d;
            if (columns.Count > 0 && clearWidth > 0) item.CustomColumnWidths = string.Join(",", DoorWindowElevationGeometryBuilder.ResolveActualSizes(null, columns, clearWidth, "列宽").Select(x => x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
            if (rows.Count > 0 && clearHeight > 0) item.CustomRowHeights = string.Join(",", DoorWindowElevationGeometryBuilder.ResolveActualSizes(null, rows, clearHeight, "行高").Select(x => x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
        }

        private void CommitGridEdits()
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
        }

        private void RefreshRows()
        {
            var selected = _grid.SelectedItems.OfType<DoorWindowScheduleItem>().ToArray();
            _rows.ResetBindings();
            foreach (var row in selected)
                if (_visibleRows.Contains(row) && !_grid.SelectedItems.Contains(row)) _grid.SelectedItems.Add(row);
            SelectFirstRow();
        }

        private static bool CanGenerate(DoorWindowScheduleItem item) { return item != null && item.Status == "参数完整，可生成"; }
        // 勾选同时承担批量编辑范围的作用，不能要求参数已经完整；
        // 是否允许实际生成统一在插入前由 CanGenerate 再校验。
        private static bool IsSelectable(DoorWindowScheduleItem item) { return item != null; }

        private void SelectAll(bool selected)
        {
            CommitGridEdits();
            foreach (var item in _rows) item.Selected = selected && IsSelectable(item);
            RefreshSelectionBindings();
        }

        private void RefreshSelectionBindings()
        {
            RefreshRows();
            UpdateSummary();
        }
    }
}
