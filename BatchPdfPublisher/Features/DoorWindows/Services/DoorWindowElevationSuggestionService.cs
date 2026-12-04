using BatchPdfPublisher.Models;
using BatchPdfPublisher.BuildingModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BatchPdfPublisher.Services
{
    internal static class DoorWindowElevationSuggestionService
    {
        public static void Apply(DoorWindowScheduleItem item)
            => ApplyDefaults(item, null);

        internal static void ApplyManualType(DoorWindowScheduleItem item, string type)
            => ApplyDefaults(item, type);

        private static void ApplyDefaults(DoorWindowScheduleItem item, string selectedType)
        {
            if (item == null) return;
            item.DivisionFitNote = null;
            var code = Regex.Replace((item.Code ?? string.Empty).Trim().ToUpperInvariant(), @"\s+", string.Empty);
            var type = selectedType ?? InferTypeFromCode(code, item.ElevationType);
            item.ElevationType = type;
            ApplyConstructionDefaults(item);
            item.Material = IsWindowType(type) ? "玻璃" : "无";
            if (IsWindowType(type) && item.SillHeight <= 0d && !item.SillHeightSuppressed && !item.SillHeightFromCadRegistration) item.SillHeight = 900d;
            if (!IsWindowType(type) && item.SourceNote?.Contains("CAD 楼层登记") != true) { item.SillHeight = 0d; item.SillHeightSuppressed = false; }
            item.AtlasName = item.AtlasNameExplicitlySelected && !string.IsNullOrWhiteSpace(item.AtlasName)
                ? NormalizeAtlasName(item.AtlasName)
                : InferAtlas(code, type, item.SourceNote);
            if (string.IsNullOrWhiteSpace(item.Remarks)) item.Remarks = FireDoorRemark(item.Code);

            if (type == "推拉门")
            {
                ApplyDoorDefaults(item, type);
                return;
            }
            if (type.Contains("门") && type != "门联窗")
            {
                ApplyDoorDefaults(item, type);
                return;
            }
            if (type == "门联窗")
            {
                if (item.Width >= 2000d) ApplyCombinedDefaults(item);
                else { item.DivisionPreset = "门联窗"; item.OpeningMode = "双扇平开"; }
                return;
            }
            if (type == "百叶" || type == "百叶窗" || type == "百叶门")
            {
                item.DivisionPreset = item.Width > 1600d ? "三扇等分" : item.Width > 900d ? "双扇等分" : "单扇";
                item.OpeningMode = "百叶"; return;
            }
            if (type == "凸窗" || selectedType == null && code.StartsWith("TC", StringComparison.OrdinalIgnoreCase))
            {
                ApplyBayWindowDefaults(item); return;
            }
            if (type == "拱形窗" || selectedType == null && (code.StartsWith("GXC", StringComparison.OrdinalIgnoreCase) || code.StartsWith("YX", StringComparison.OrdinalIgnoreCase)))
            {
                item.ElevationType = "拱形窗"; item.DivisionPreset = "拱形亮子"; item.OpeningMode = "固定"; return;
            }
            ApplyWindowDefaults(item, code, type);
        }

        public static string InferTypeFromCode(string code, string fallback)
        {
            var value = CadOpeningDefaults.NormalizeCode(code);
            if (value.StartsWith("RFM")) return "人防门";
            var fireDoorGrade = CadOpeningDefaults.FireDoorGrade(value);
            if (fireDoorGrade != null) return fireDoorGrade + "级防火门";
            if (value.StartsWith("FC") || value.StartsWith("FHC")) return FireType(value, fallback, "防火窗");
            if (value == "洞口" || value.StartsWith("DK")) return "洞口";
            if ((fallback ?? "").Contains("防火窗")) return FireType("", fallback, "防火窗");
            if (value.StartsWith("TLM")) return "推拉门";
            if (value.StartsWith("BM")) return "百叶门";
            if (value.StartsWith("MLC")) return "门联窗";
            if (value.StartsWith("DXC")) return "带形窗";
            if (value.StartsWith("ZJC")) return "转角窗";
            if (value.StartsWith("GXC")) return "拱形窗";
            if (value.StartsWith("TC")) return "凸窗";
            if (value.StartsWith("GC")) return "高窗";
            if (value.StartsWith("BYC") || value.StartsWith("BY")) return "百叶窗";
            if (value.StartsWith("C")) return "普通窗";
            if (value.StartsWith("M") || value.StartsWith("FM") || value.StartsWith("FHM")) return "普通门";
            if (fallback == "门" || IsFireDoorType(fallback)) return "普通门";
            if (fallback == "窗") return "普通窗";
            return string.IsNullOrWhiteSpace(fallback) ? "待确认" : fallback;
        }

        internal static string ResolveSavedType(DoorWindowScheduleItem item, string savedType)
        {
            var sourceType = InferTypeFromCode(item.Code, item.ElevationType);
            if (IsFireDoorType(sourceType)) return sourceType;
            if (sourceType.Contains("防火窗"))
                return sourceType.Contains("等级待确认") && (savedType ?? "").Contains("防火窗")
                    ? FireType("", savedType, "防火窗") : sourceType;
            var preferred = string.IsNullOrWhiteSpace(savedType) ? item.ElevationType : savedType;
            if (IsFireDoorType(preferred))
            {
                var fallback = IsFireDoorType(item.ElevationType) && !string.IsNullOrWhiteSpace(item.SourceCategory)
                    ? item.SourceCategory : item.ElevationType;
                return InferTypeFromCode(item.Code, fallback);
            }
            return string.IsNullOrWhiteSpace(preferred) ? sourceType : preferred;
        }

        internal static bool IsFireDoorType(string type) => (type ?? string.Empty).Contains("防火门");

        public static void ApplyConstructionDefaults(DoorWindowScheduleItem item)
        {
            if (item == null) return;
            var type = (item.ElevationType ?? string.Empty).Trim();
            if (type.Contains("门") && !IsWindowType(type))
            {
                item.HasOuterFrame = true;
                item.HasMullion = true;
                if (item.OuterFrameWidth <= 0d) item.OuterFrameWidth = 50d;
                if (item.MullionWidth <= 0d) item.MullionWidth = 50d;
                item.DoorFrameType = "N型";
                item.DoorFrameWidth = 0d;
            }
            else if (IsWindowType(type))
            {
                item.HasOuterFrame = true;
                item.HasMullion = true;
                if (item.OuterFrameWidth <= 0d) item.OuterFrameWidth = 50d;
                if (item.MullionWidth <= 0d) item.MullionWidth = 50d;
                item.DoorFrameType = "口型";
                item.DoorFrameWidth = 50d;
            }
        }

        /// <summary>
        /// 新建门窗立面统一采用可编辑的实际尺寸分格：亮子和扇宽不会因为洞口加宽而超过做法上限。
        /// 坐标均以扣除安装缝后的框口左下角为原点，和分格编辑器保存的格式完全一致。
        /// </summary>
        private static void ApplyWindowDefaults(DoorWindowScheduleItem item, string code, string type)
        {
            var width = ClearWidth(item); var height = ClearHeight(item);
            var fixedWindow = type == "带形窗" || type == "转角窗" || type == "高窗" || code.StartsWith("GC", StringComparison.OrdinalIgnoreCase) || code.StartsWith("DXC", StringComparison.OrdinalIgnoreCase) || code.StartsWith("ZJC", StringComparison.OrdinalIgnoreCase);
            var hasTopLight = item.Height > 1800d && height > 500d;
            var lowerHeight = hasTopLight ? height - 500d : height;
            var leaves = PanelCount(width, 1000d);
            var cells = new List<DoorWindowLayoutCell>();
            AddRow(cells, width, leaves, 0d, lowerHeight, index => fixedWindow ? "固定" : WindowLeafOpening(index, leaves), "玻璃", false);
            if (hasTopLight)
                AddRow(cells, width, PanelCount(width, 1500d), lowerHeight, height, index => "固定", "玻璃", false);
            ApplyCustomLayout(item, cells, fixedWindow ? "固定" : leaves == 1 ? "左平开" : "双扇平开");
            item.Material = "玻璃";
        }

        /// <summary>凸窗为三面展开：正面三等分，下部均为 500 高亮子，右上扇可开启；两侧转折面均为不竖分的窗面。</summary>
        private static void ApplyBayWindowDefaults(DoorWindowScheduleItem item)
        {
            item.ElevationType = "凸窗";
            item.HasInstallationGap = false;
            item.InstallationGap = 0d;
            item.BayLeftSide = "窗";
            item.BayRightSide = "窗";
            if (item.BayLeftDepth <= 0d) item.BayLeftDepth = 600d;
            if (item.BayRightDepth <= 0d) item.BayRightDepth = 600d;
            // 凸窗默认窗台高为 700；旧版在未识别窗台高时统一套的 900 也一并迁正。
            if (!item.SillHeightFromCadRegistration && !item.SillHeightSuppressed && (item.SillHeight <= 0d || Math.Abs(item.SillHeight - 900d) < .01d))
            {
                item.SillHeight = 700d;
                item.SillHeightSuppressed = false;
            }

            var width = ClearWidth(item); var height = ClearHeight(item); var lowerHeight = height > 500d ? 500d : height;
            var cells = new List<DoorWindowLayoutCell>();
            AddRow(cells, width, 3, 0d, lowerHeight, index => "固定", "玻璃", false);
            if (height > lowerHeight)
                AddRow(cells, width, 3, lowerHeight, height, index => index == 2 ? "右平开" : "固定", "玻璃", false);
            ApplyCustomLayout(item, cells, "自定义");
            item.BayLeftCellLayout = CreateBayReturnLayout(item.BayLeftDepth, height);
            item.BayRightCellLayout = CreateBayReturnLayout(item.BayRightDepth, height);
            item.Material = "玻璃";
        }

        /// <summary>门扇净宽不超过 1200；洞口高于 2400 时保留 2200 高门扇并在顶部设置玻璃亮子。</summary>
        private static void ApplyDoorDefaults(DoorWindowScheduleItem item, string type)
        {
            var width = ClearWidth(item); var height = ClearHeight(item);
            var hasTopLight = item.Height > 2400d && height > 2200d;
            var doorHeight = hasTopLight ? 2200d : height;
            // 无亮子的门不画门扇内边框；带亮子门按窗的做法保留 50 mm 边框。
            item.DoorFrameWidth = hasTopLight ? 50d : 0d;
            var doors = PanelCount(width, 1200d);
            var cells = new List<DoorWindowLayoutCell>();
            AddRow(cells, width, doors, 0d, doorHeight, index => DoorLeafOpening(type, index, doors), hasTopLight ? "玻璃" : "无", true);
            if (hasTopLight)
            {
                AddRow(cells, width, PanelCount(width, 1500d), doorHeight, height, index => "固定", "玻璃", false);
                // 带亮子的门整套按窗的做法表达：门扇和亮子均为玻璃，出图时使用窗图层。
                item.Material = "玻璃";
            }
            else item.Material = "无";
            ApplyCustomLayout(item, cells, type == "推拉门" ? "双向推拉" : doors == 1 ? "左平开" : "双扇平开");
        }

        private static void ApplyCustomLayout(DoorWindowScheduleItem item, IList<DoorWindowLayoutCell> cells, string openingMode)
        {
            if (DoorWindowElevationGeometryBuilder.UsesSashWidthPriority(item))
                DoorWindowElevationGeometryBuilder.AlignTopLights(cells);
            item.DivisionPreset = "自定义";
            item.OpeningMode = openingMode;
            item.CustomCellLayout = DoorWindowElevationGeometryBuilder.SerializeCellLayout(cells);
            item.CellOpeningModes = string.Join("|", cells.Select(x => string.IsNullOrWhiteSpace(x.Opening) ? "固定" : x.Opening));
            item.CustomColumnRatios = item.CustomRowRatios = "1";
            item.CustomColumnWidths = item.CustomRowHeights = null;
        }

        internal static string SashFamilyCode(DoorWindowScheduleItem item)
        {
            var code = item.CadRegistrationCode ?? item.SourceOpeningCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                var match = Regex.Match(item.SourceNote ?? "", @"原编号 (.+?) 存在不同洞口尺寸");
                code = match.Success ? match.Groups[1].Value : item.Code;
            }
            return CadOpeningDefaults.NormalizeCode(code);
        }

        internal static void ApplySashWidthVariants(IEnumerable<DoorWindowScheduleItem> rows, DoorWindowScheduleItem edited,
            Func<DoorWindowScheduleItem, bool> hasSavedDivision)
        {
            var families = rows.Where(DoorWindowElevationGeometryBuilder.UsesSashWidthPriority)
                .GroupBy(SashFamilyCode, StringComparer.OrdinalIgnoreCase);
            foreach (var family in families)
            {
                if (family.Key.Length == 0 || (edited != null && !family.Contains(edited))
                    || family.Select(item => new { item.Width, item.Height }).Distinct().Count() < 2) continue;
                var source = family.Where(item => item.DivisionPreset == "自定义"
                        && DoorWindowElevationGeometryBuilder.ParseCellLayout(item.CustomCellLayout).Count != 0)
                    .OrderByDescending(item => ReferenceEquals(item, edited))
                    .ThenByDescending(item => item.IsSashDivisionReference)
                    .ThenByDescending(hasSavedDivision).ThenBy(item => item.Width).ThenBy(item => item.Height).FirstOrDefault();
                if (source == null) continue;
                foreach (var target in family)
                {
                    target.IsSashDivisionReference = ReferenceEquals(target, source);
                    if (ReferenceEquals(target, source) || target.ElevationType != source.ElevationType
                        || Math.Abs(source.Width - target.Width) < .01 && Math.Abs(source.Height - target.Height) < .01) continue;
                    if (!ApplySashDivision(target, source)) target.DivisionFitNote = "同编号分格无法适配，请检查分格";
                }
            }
        }

        internal static bool ApplySashDivision(DoorWindowScheduleItem target, DoorWindowScheduleItem source)
        {
            if (source.DivisionPreset != "自定义" || !DoorWindowElevationGeometryBuilder.FitSashLayout(target,
                source.CustomCellLayout, out var layout, out var heldWidths)) return false;
            target.DivisionPreset = "自定义";
            target.OpeningMode = source.OpeningMode;
            target.CustomCellLayout = layout;
            target.CellOpeningModes = string.Join("|", DoorWindowElevationGeometryBuilder.ParseCellLayout(layout).Select(cell => cell.Opening));
            target.CustomColumnWidths = target.CustomRowHeights = null;
            target.CustomColumnRatios = target.CustomRowRatios = "1";
            target.DivisionFitNote = heldWidths ? null : "固定分格无法吸收尺寸差，开启扇已调整";
            return true;
        }

        internal static string ReadLegacyGrid(DoorWindowScheduleItem item, double width, double height)
        {
            var columnRatios = DoorWindowElevationGeometryBuilder.ParseRatios(item.CustomColumnRatios);
            var rowRatios = DoorWindowElevationGeometryBuilder.ParseRatios(item.CustomRowRatios);
            var modes = (item.CellOpeningModes ?? "").Split('|');
            var gap = item.HasInstallationGap ? item.InstallationGap : 0d;
            width -= gap * 2d;
            height -= gap * 2d;
            if (columnRatios.Count == 0 || rowRatios.Count == 0 || modes.Length != columnRatios.Count * rowRatios.Count
                || !(width > 0d) || !(height > 0d)) return null;
            try
            {
                var columns = DoorWindowElevationGeometryBuilder.ResolveActualSizes(item.CustomColumnWidths, columnRatios, width, "列宽");
                var rows = DoorWindowElevationGeometryBuilder.ResolveActualSizes(item.CustomRowHeights, rowRatios, height, "行高");
                var layout = new List<DoorWindowLayoutCell>();
                var bottom = 0d;
                foreach (var row in rows)
                {
                    var left = 0d;
                    foreach (var column in columns)
                    {
                        var mode = modes[layout.Count];
                        layout.Add(new DoorWindowLayoutCell { Left = left, Right = left + column, Bottom = bottom,
                            Top = bottom + row, Opening = mode, Material = item.Material,
                            IsDoor = item.ElevationType == "推拉门" && mode.Contains("推拉") });
                        left += column;
                    }
                    bottom += row;
                }
                return DoorWindowElevationGeometryBuilder.SerializeCellLayout(layout);
            }
            catch (InvalidOperationException) { return null; }
        }

        private static void ApplyCombinedDefaults(DoorWindowScheduleItem item)
        {
            var width = ClearWidth(item); var height = ClearHeight(item);
            var doorWidth = Math.Min(1500d, width); var doorHeight = Math.Min(2200d, height);
            var left = (width - doorWidth) / 2d; var middle = width / 2d; var right = left + doorWidth;
            var cells = new List<DoorWindowLayoutCell>();
            FixedSide(0d, left); FixedSide(right, width);
            cells.Add(new DoorWindowLayoutCell { Left = left, Right = middle, Top = doorHeight, Opening = "左平开", Material = "玻璃", IsDoor = true });
            cells.Add(new DoorWindowLayoutCell { Left = middle, Right = right, Top = doorHeight, Opening = "右平开", Material = "玻璃", IsDoor = true });
            if (height > doorHeight)
            {
                cells.Add(new DoorWindowLayoutCell { Left = left, Right = middle, Bottom = doorHeight, Top = height, Opening = "固定", Material = "玻璃" });
                cells.Add(new DoorWindowLayoutCell { Left = middle, Right = right, Bottom = doorHeight, Top = height, Opening = "固定", Material = "玻璃" });
            }
            item.DoorPlacement = "居中"; item.DoorEdgeDistance = 0d;
            ApplyCustomLayout(item, cells, "双扇平开");
            void FixedSide(double start, double end)
            {
                if (end <= start) return;
                var count = PanelCount(end - start, 1000d);
                for (var index = 0; index < count; index++)
                    cells.Add(new DoorWindowLayoutCell { Left = start + (end-start)*index/count, Right = start + (end-start)*(index+1)/count,
                        Top = height, Opening = "固定", Material = "玻璃" });
            }
        }

        private static void AddRow(ICollection<DoorWindowLayoutCell> cells, double width, int count, double bottom, double top, Func<int, string> opening, string material, bool isDoor)
        {
            if (top <= bottom || width <= 0d) return;
            count = Math.Max(1, count);
            for (var index = 0; index < count; index++)
            {
                var left = width * index / count; var right = width * (index + 1) / count;
                cells.Add(new DoorWindowLayoutCell { Left = left, Bottom = bottom, Right = right, Top = top, Opening = opening(index), Material = material, IsDoor = isDoor });
            }
        }

        private static string CreateBayReturnLayout(double width, double height)
        {
            var cells = new List<DoorWindowLayoutCell>(); var lowerHeight = height > 500d ? 500d : height;
            AddRow(cells, Math.Max(1d, width), 1, 0d, lowerHeight, index => "固定", "玻璃", false);
            if (height > lowerHeight) AddRow(cells, Math.Max(1d, width), 1, lowerHeight, height, index => "固定", "玻璃", false);
            return DoorWindowElevationGeometryBuilder.SerializeCellLayout(cells);
        }

        private static int PanelCount(double width, double maximumWidth)
        { return Math.Max(1, (int)Math.Ceiling(Math.Max(1d, width) / maximumWidth)); }

        private static double ClearWidth(DoorWindowScheduleItem item)
        { return Math.Max(1d, item.Width - (item.HasInstallationGap ? Math.Max(0d, item.InstallationGap) * 2d : 0d)); }

        private static double ClearHeight(DoorWindowScheduleItem item)
        { return Math.Max(1d, item.Height - (item.HasInstallationGap ? Math.Max(0d, item.InstallationGap) * 2d : 0d)); }

        private static string WindowLeafOpening(int index, int count)
        {
            if (count <= 1) return "左平开";
            return index % 2 == 0 ? "左平开" : "右平开";
        }

        private static string DoorLeafOpening(string type, int index, int count)
        {
            if (type == "推拉门") return count <= 1 ? "右推拉" : "双向推拉";
            if (count <= 1) return "左平开";
            return index % 2 == 0 ? "左平开" : "右平开";
        }

        public static string InferAtlas(string code, string type, string note)
        {
            var value = ((code ?? string.Empty) + " " + (type ?? string.Empty) + " " + (note ?? string.Empty)).ToUpperInvariant();
            // 普通门没有必须套用的通用图集，默认明确写“无”，同时允许用户在下拉框中另行指定。
            if (string.Equals((type ?? string.Empty).Trim(), "普通门", StringComparison.Ordinal)) return "无";
            if (value.Contains("五金") || value.Contains("附件")) return "《门、窗、幕墙窗用五金附件》（04J631）";
            if (value.Contains("百叶") || value.StartsWith("BY")) return "《百叶窗》（05J624-1）";
            if ((type ?? string.Empty).Contains("防火") || value.StartsWith("FC") || value.StartsWith("FHC")) return "《防火门窗》（12J609）";
            if (value.Contains("不锈钢")) return "《不锈钢门窗》（13J602-3）";
            return "《铝合金门窗》（22J603-1）";
        }

        public static string NormalizeAtlasName(string value)
        {
            var text = (value ?? string.Empty).Trim();
            if (text == "22J603-1") return "《铝合金门窗》（22J603-1）";
            if (text == "12J609") return "《防火门窗》（12J609）";
            if (text == "13J602-3") return "《不锈钢门窗》（13J602-3）";
            if (text == "04J631") return "《门、窗、幕墙窗用五金附件》（04J631）";
            if (text == "05J624-1") return "《百叶窗》（05J624-1）";
            return text;
        }

        /// <summary>图集名称下拉候选：供用户在网格中选用，避免默认判断不准确时无法手动指定。</summary>
        public static string[] AtlasChoices()
        {
            return new[]
            {
                "无",
                "《铝合金门窗》（22J603-1）",
                "《防火门窗》（12J609）",
                "《不锈钢门窗》（13J602-3）",
                "《门、窗、幕墙窗用五金附件》（04J631）",
                "《百叶窗》（05J624-1）"
            };
        }

        private static string FireType(string code, string fallback, string suffix)
        {
            var match = Regex.Match(code + ((fallback ?? "").Contains(suffix) ? fallback : ""), "(甲|乙|丙)");
            return match.Success ? match.Groups[1].Value + "级" + suffix : suffix + "（等级待确认）";
        }

        private static bool IsWindowType(string type)
        { return (type ?? string.Empty).Contains("窗") || type == "凸窗" || type == "高窗" || type == "带形窗" || type == "转角窗" || type == "拱形窗" || type == "百叶窗" || type == "门联窗"; }

        internal static string FireDoorRemark(string code)
        {
            var grade = CadOpeningDefaults.FireDoorGrade(CadOpeningDefaults.NormalizeCode(code));
            return grade != null ? grade + "级防火" : string.Empty;
        }
    }
}
