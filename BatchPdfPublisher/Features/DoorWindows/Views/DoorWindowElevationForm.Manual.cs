using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using OpeningRange = BatchPdfPublisher.Services.DoorWindowElevationInsertionService.OpeningRange;

namespace BatchPdfPublisher.Views
{
    internal sealed partial class DoorWindowElevationForm
    {
        private readonly string _manualRowsPath;
        private readonly List<DoorWindowScheduleItem> _manualRows;
        private readonly Dictionary<DoorWindowScheduleItem, OpeningRange> _openingRanges =
            new Dictionary<DoorWindowScheduleItem, OpeningRange>();
        internal static void CreatePickedElevation(Document document)
        {
            var range = DoorWindowElevationInsertionService.PickOpeningRange(document);
            if (range == null) return;
            var scale = TianzhengScaleService.TryGetCurrentScale(out var current) && current <= 10000 ? current : 50;
            var dialog = new DoorWindowOpeningDialog(null, range, scale);
            while (true)
            {
                var choice = dialog.Show(null, OpeningTypes, false);
                if (choice == DoorWindowOpeningDialog.Result.Cancel) return;
                if (choice == DoorWindowOpeningDialog.Result.Pick)
                {
                    var picked = DoorWindowElevationInsertionService.PickOpeningRange(document);
                    if (picked != null) dialog.SetRange(picked);
                    continue;
                }
                var draft = PrepareManualRow(null, dialog.Code, dialog.Type, dialog.Width, dialog.Height);
                var gap = draft.HasInstallationGap ? draft.InstallationGap : 0;
                if (Math.Min(draft.Width, draft.Height) <= 2 * gap)
                {
                    MessageBox.Show("洞口尺寸小于安装缝，请调整宽高。", "框选新建门窗");
                    continue;
                }
                if (!DoorWindowDivisionWindow.EditForDirectPlacement(draft)) return;
                if (DoorWindowElevationGeometryBuilder.UsesSashWidthPriority(draft))
                    DoorWindowElevationSuggestionService.ApplySashDivision(draft, draft);
                if (!ReferenceEquals(AcApp.DocumentManager.MdiActiveDocument, document))
                    throw new InvalidOperationException("图纸已切换，请重新框选洞口。");
                DoorWindowElevationInsertionService.InsertSingle(document, draft, dialog.DrawingScale, dialog.Range, true);
                document.Editor.WriteMessage("\n已在框选位置生成 " + draft.Code + " 门窗立面。");
                return;
            }
        }

        private async void EditManualOpening(DoorWindowScheduleItem row = null)
        {
            if (row != null && !_manualRows.Contains(row)) return;
            CommitGridEdits();
            var isNew = row == null;
            OpeningRange range = null;
            if (row != null) _openingRanges.TryGetValue(row, out range);
            var dialog = new DoorWindowOpeningDialog(row, range);
            var restoreWindow = false;
            try
            {
                while (!_closed)
                {
                    var choice = dialog.Show(this, OpeningTypes, !isNew);
                    if (choice == DoorWindowOpeningDialog.Result.Cancel) return;
                    if (choice == DoorWindowOpeningDialog.Result.Pick)
                    {
                        try
                        {
                            if (IsVisible) { Hide(); restoreWindow = true; }
                            var picked = await RunOpeningCad(() => DoorWindowElevationInsertionService.PickOpeningRange(_document));
                            if (picked != null) dialog.SetRange(picked);
                        }
                        catch (Exception error) { if (!_closed) ShowOpeningMessage(error.Message, "框选洞口"); }
                        continue;
                    }

                    var draft = PrepareManualRow(row, dialog.Code, dialog.Type, dialog.Width, dialog.Height, _rows);
                    UpdateStatus(draft);
                    if (!CanGenerate(draft))
                    {
                        ShowOpeningMessage("尺寸或分格无法用于当前洞口。请检查宽高及两侧安装缝。", "门窗洞口");
                        continue;
                    }
                    if (_closed) return;
                    if (!DoorWindowDivisionWindow.EditForPlacement(draft, this, out var generate)) return;
                    if (DoorWindowElevationGeometryBuilder.UsesSashWidthPriority(draft))
                        DoorWindowElevationSuggestionService.ApplySashDivision(draft, draft);
                    UpdateStatus(draft);
                    if (isNew)
                    {
                        row = draft;
                        _manualRows.Add(row);
                    }
                    else
                    {
                        row.Code = draft.Code;
                        row.ElevationType = draft.ElevationType;
                        row.Width = draft.Width;
                        row.Height = draft.Height;
                        row.Material = draft.Material;
                        row.AtlasName = draft.AtlasName;
                        row.SillHeight = draft.SillHeight;
                        row.SillHeightSuppressed = draft.SillHeightSuppressed;
                        row.DivisionFitNote = draft.DivisionFitNote;
                        row.ApplyDivisionDraft(draft);
                        UpdateStatus(row);
                    }
                    if (dialog.Range != null) _openingRanges[row] = dialog.Range;
                    // 针对框选原位生成，先提交落图，再统一刷新表格并保存一次。
                    var placementStatus = generate && CanGenerate(row) ? await PlaceManualElevation(row) : null;
                    StoreManualRows();
                    if (_closed) return;
                    if (isNew) _rows.Add(row);
                    _search.Clear();
                    _filterType.SelectedIndex = 0;
                    ResortRows(row);
                    UpdateSummary();
                    if (placementStatus != null) _status.Text = placementStatus;
                    return;
                }
            }
            finally { if (restoreWindow) Resume(); }
        }

        private static DoorWindowScheduleItem PrepareManualRow(DoorWindowScheduleItem row, string code, string type, double width, double height,
            IEnumerable<DoorWindowScheduleItem> references = null)
        {
            var draft = row?.CopyDivisionDraft() ?? new DoorWindowScheduleItem { Quantity = 1, SourceNote = "手动新建" };
            if (string.IsNullOrWhiteSpace(code)) code = CadOpeningDefaults.SizeCode(ManualCodePrefix(type), width, height);
            draft.Code = code;
            draft.Width = width;
            draft.Height = height;
            if (row == null || row.ElevationType != type || draft.DivisionPreset != "自定义")
            {
                if (row == null && Math.Min(width, height) < draft.InstallationGap * 2d + 1d)
                    draft.HasInstallationGap = false;
                draft.CustomCellLayout = null;
                DoorWindowElevationSuggestionService.ApplyManualType(draft, type);
                if (row == null && references != null && DoorWindowElevationGeometryBuilder.UsesSashWidthPriority(draft))
                {
                    var family = DoorWindowElevationSuggestionService.SashFamilyCode(draft);
                    var reference = references.Where(item => item.ElevationType == type && item.DivisionPreset == "自定义"
                            && DoorWindowElevationSuggestionService.SashFamilyCode(item) == family)
                        .OrderByDescending(item => item.IsSashDivisionReference)
                        .ThenBy(item => Math.Abs(item.Width - width)).ThenBy(item => Math.Abs(item.Height - height)).FirstOrDefault();
                    if (reference != null) DoorWindowElevationSuggestionService.ApplySashDivision(draft, reference);
                }
            }
            else if (Math.Abs(row.Width - width) > .000001 || Math.Abs(row.Height - height) > .000001)
                NormalizeActualSizes(draft);
            return draft;
        }

        private static string ManualCodePrefix(string type)
        {
            switch (type)
            {
                case "门联窗": return "MLC";
                case "推拉门": return "TLM";
                case "凸窗": return "TC";
                case "拱形窗": return "GXC";
                case "带形窗": return "DXC";
                case "转角窗": return "ZJC";
                case "高窗": return "GC";
                case "百叶窗": return "BYC";
                case "百叶门": return "BM";
                case "人防门": return "RFM";
                case "甲级防火门": return "FM甲";
                case "乙级防火门": return "FM乙";
                case "丙级防火门": return "FM丙";
                case "防火门（等级待确认）": return "FM";
                case "甲级防火窗": return "FC甲";
                case "乙级防火窗": return "FC乙";
                case "丙级防火窗": return "FC丙";
                case "防火窗（等级待确认）": return "FC";
                default: return type.Contains("门") ? "M" : "C";
            }
        }

        private async void GenerateManualElevation(DoorWindowScheduleItem row)
        {
            var status = await PlaceManualElevation(row);
            StoreManualRows();
            if (_closed) return;
            RefreshRows();
            UpdateSummary();
            _status.Text = status;
        }

        private async Task<string> PlaceManualElevation(DoorWindowScheduleItem row)
        {
            try
            {
                var scale = ParseDrawingScale();
                var nativeTitle = _useTianzhengTitle.IsChecked == true;
                _openingRanges.TryGetValue(row, out var range);
                if (!await RunOpeningCad(() => DoorWindowElevationInsertionService.InsertSingle(_document, row, scale, range, nativeTitle)))
                    return "已取消放置，当前门窗分格已保留。";
                _openingRanges.Remove(row);
                row.Selected = false;
                return "已生成 " + row.Code + " 立面。";
            }
            catch (Exception error)
            {
                if (!_closed) ShowOpeningMessage(error.Message, "生成门窗立面");
                return "落图失败，已保留当前门窗分格。";
            }
        }

        private void ShowOpeningMessage(string message, string title)
        {
            if (IsVisible) MessageBox.Show(this, message, title);
            else MessageBox.Show(message, title);
        }

        private async Task<T> RunOpeningCad<T>(Func<T> operation)
        {
            var restoreWindow = IsVisible;
            if (restoreWindow) Hide();
            try
            {
                var result = default(T);
                if (!ReferenceEquals(AcApp.DocumentManager.MdiActiveDocument, _document))
                    throw new InvalidOperationException("请切回打开门窗立面的图纸后再操作。");
                _document.Window.Focus();
#if ACAD_R19
                using (_document.LockDocument()) result = operation();
                await Task.FromResult(result);
#else
                await CadCommandContext.ExecuteAsync(() =>
                {
                    if (!ReferenceEquals(AcApp.DocumentManager.MdiActiveDocument, _document))
                        throw new InvalidOperationException("当前图纸已切换，请重新操作。");
                    result = operation();
                });
#endif
                return result;
            }
            finally { if (restoreWindow) Resume(); }
        }

        private void StoreManualRows()
        {
            if (_manualRows.Count == 0) return;
            try { DoorWindowElevationStore.SaveManualRows(_manualRowsPath, _manualRows); }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException
                || error is System.Runtime.Serialization.SerializationException)
            {
                _status.Text = "手动门窗行保存失败：" + error.Message;
            }
        }
    }
}
