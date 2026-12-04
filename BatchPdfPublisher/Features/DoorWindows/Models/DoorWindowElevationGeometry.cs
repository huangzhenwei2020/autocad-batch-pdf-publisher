using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BatchPdfPublisher.Models
{
    public enum DoorWindowLineRole { Hole, Frame, Mullion, SashFrame, Opening, Material }

    public sealed class DoorWindowLineSegment
    {
        public DoorWindowLineSegment(double x1, double y1, double x2, double y2, DoorWindowLineRole role)
        { X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; Role = role; }
        public double X1, Y1, X2, Y2;
        public DoorWindowLineRole Role;
        public string OpeningPathId;
    }

    public sealed class DoorWindowCell
    {
        public DoorWindowCell(double left, double bottom, double right, double top)
        { Left = left; Bottom = bottom; Right = right; Top = top; }
        public double Left, Bottom, Right, Top;
        public bool IsDoor;
        public string Opening;
        public string Material = "无";
        public bool IsDeleted;
    }

    public sealed class DoorWindowLayoutCell
    {
        public double Left, Bottom, Right, Top;
        public string Opening;
        public string Material = "无";
        public bool IsDoor;
        public bool IsDeleted;
    }

    public sealed class DoorWindowElevationGeometry
    {
        public readonly List<DoorWindowLineSegment> Lines = new List<DoorWindowLineSegment>();
        public readonly List<DoorWindowCell> Cells = new List<DoorWindowCell>();
        public double HoleWidth, HoleHeight, FrameLeft, FrameBottom, FrameRight, FrameTop;
        /// <summary>凸窗转折面在主立面左右的投影范围；非凸窗均为 0。</summary>
        public double BayLeftExtent, BayRightExtent;
    }

    public static class DoorWindowElevationGeometryBuilder
    {
        public static bool UsesSashWidthPriority(DoorWindowScheduleItem item)
        {
            switch (item.ElevationType)
            {
                case "门联窗": case "门连窗": case "普通窗": case "推拉门": case "凸窗": return true;
                default:
                    var code = (item.Code ?? "").Trim().ToUpperInvariant();
                    return code.StartsWith("MLC", StringComparison.Ordinal) || code.StartsWith("TLM", StringComparison.Ordinal)
                        || code.StartsWith("TC", StringComparison.Ordinal);
            }
        }

        private static bool HasHorizontalOpening(DoorWindowLayoutCell cell)
        {
            var mode = cell.Opening ?? "";
            return !cell.IsDeleted && (mode.Contains("平开") || mode.Contains("推拉"));
        }

        public static bool FitSashLayout(DoorWindowScheduleItem item, string layout, out string fitted, out bool heldWidths)
        {
            fitted = layout;
            heldWidths = true;
            var cells = ParseCellLayout(layout);
            var gap = item.HasInstallationGap ? item.InstallationGap : 0d;
            var width = item.Width - gap * 2d;
            var height = item.Height - gap * 2d;
            if (cells.Count == 0 || !(width > 0d) || !(height > 0d) || double.IsInfinity(width) || double.IsInfinity(height)
                || cells.Any(cell => new[] { cell.Left, cell.Right, cell.Bottom, cell.Top }
                    .Any(value => double.IsNaN(value) || double.IsInfinity(value)))) return false;
            var oldWidth = cells.Max(cell => cell.Right);
            var oldHeight = cells.Max(cell => cell.Top);
            if (oldWidth <= 0d || oldHeight <= 0d) return false;

            var sashes = cells.Where(HasHorizontalOpening).ToList();
            var edges = sashes.SelectMany(cell => new[] { cell.Left, cell.Right })
                .Concat(new[] { 0d, oldWidth }).Distinct().OrderBy(value => value).ToArray();
            var locked = new bool[edges.Length - 1];
            var lockedWidth = 0d;
            for (var index = 0; index < locked.Length; index++)
            {
                locked[index] = sashes.Any(cell => cell.Left <= edges[index] && cell.Right >= edges[index + 1]);
                if (locked[index]) lockedWidth += edges[index + 1] - edges[index];
            }

            var sashScale = width / oldWidth;
            var fixedScale = sashScale;
            var fixedWidth = oldWidth - lockedWidth;
            if (lockedWidth > .001 && fixedWidth > .001)
            {
                // Find the closest feasible total sash width. Each cell must still have at least 1 mm.
                var minimum = 0d;
                var maximum = width;
                foreach (var cell in cells.Where(cell => !cell.IsDeleted))
                {
                    var rigid = LockedLength(cell.Left, cell.Right);
                    var rigidShare = rigid / lockedWidth;
                    var variableShare = (cell.Right - cell.Left - rigid) / fixedWidth;
                    var gradient = rigidShare - variableShare;
                    var required = 1d - variableShare * width;
                    if (gradient > 1e-9) minimum = Math.Max(minimum, required / gradient);
                    else if (gradient < -1e-9) maximum = Math.Min(maximum, required / gradient);
                    else if (required > 1e-6) return false;
                }
                if (minimum > maximum) return false;
                var newLockedWidth = Math.Max(minimum, Math.Min(maximum, lockedWidth));
                sashScale = newLockedWidth / lockedWidth;
                fixedScale = (width - newLockedWidth) / fixedWidth;
            }
            heldWidths = sashes.All(cell => Math.Abs((cell.Right - cell.Left) * (sashScale - 1d)) < .001);
            foreach (var cell in cells)
            {
                cell.Left = Map(cell.Left);
                cell.Right = Map(cell.Right);
                cell.Bottom *= height / oldHeight;
                cell.Top *= height / oldHeight;
            }
            AlignTopLights(cells);
            var serialized = SerializeCellLayout(cells);
            try { ValidateCellLayout(ParseCellLayout(serialized), width, height); }
            catch (InvalidOperationException) { return false; }
            fitted = serialized;
            return true;

            double Map(double coordinate)
            {
                var rigid = LockedLength(0d, coordinate);
                return rigid * sashScale + (coordinate - rigid) * fixedScale;
            }

            double LockedLength(double left, double right)
            {
                var length = 0d;
                for (var index = 0; index < locked.Length; index++)
                    if (locked[index]) length += Math.Max(0d, Math.Min(right, edges[index + 1]) - Math.Max(left, edges[index]));
                return length;
            }
        }

        public static void AlignTopLights(IList<DoorWindowLayoutCell> cells)
        {
            const double tolerance = .001d;
            var sashes = cells.Where(HasHorizontalOpening).ToList();
            var rows = cells.Where(cell => !cell.IsDeleted && !cell.IsDoor && !HasHorizontalOpening(cell))
                .GroupBy(cell => new { cell.Bottom, cell.Top }).ToList();
            foreach (var row in rows)
            {
                var sorted = row.OrderBy(cell => cell.Left).ToList();
                for (var start = 0; start < sorted.Count;)
                {
                    var end = start + 1;
                    while (end < sorted.Count && Math.Abs(sorted[end].Left - sorted[end - 1].Right) <= tolerance) end++;
                    var run = sorted.GetRange(start, end - start);
                    start = end;
                    var left = run[0].Left;
                    var right = run[run.Count - 1].Right;
                    var below = sashes.Where(cell => Math.Abs(cell.Top - row.Key.Bottom) <= tolerance
                        && cell.Left >= left - tolerance && cell.Right <= right + tolerance).ToList();
                    if (below.Count == 0) continue;
                    var original = run.Select(cell => cell.Right).ToList();
                    var boundaries = original.Where(x => !below.Any(cell => x > cell.Left + tolerance && x < cell.Right - tolerance))
                        .Concat(below.SelectMany(cell => new[] { cell.Left, cell.Right })).Concat(new[] { left, right })
                        .Where(x => x >= left && x <= right).Distinct().OrderBy(x => x).ToList();
                    var edges = new List<double>();
                    foreach (var boundary in boundaries)
                        if (edges.Count == 0 || boundary - edges[edges.Count - 1] > tolerance) edges.Add(boundary);
                    if (edges.Count == run.Count + 1 && original.Zip(edges.Skip(1), (old, next) => Math.Abs(old - next) <= tolerance).All(same => same))
                        continue;
                    if (edges.Zip(edges.Skip(1), (a, b) => b - a).Any(value => value < 1d)) continue;
                    foreach (var cell in run) cells.Remove(cell);
                    for (var index = 1; index < edges.Count; index++)
                    {
                        var x1 = edges[index - 1];
                        var x2 = edges[index];
                        var source = run.OrderByDescending(cell => Math.Min(x2, cell.Right) - Math.Max(x1, cell.Left)).First();
                        cells.Add(new DoorWindowLayoutCell { Left = x1, Right = x2, Bottom = row.Key.Bottom,
                            Top = row.Key.Top, Opening = source.Opening, Material = source.Material });
                    }
                }
            }
        }

        private sealed class BoundaryEdge
        {
            public double X1, Y1, X2, Y2, NormalX, NormalY;
            public BoundaryEdge(double x1, double y1, double x2, double y2, double normalX, double normalY) { X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; NormalX = normalX; NormalY = normalY; }
        }

        public static DoorWindowElevationGeometry Build(DoorWindowScheduleItem item)
        {
            if (item == null) throw new ArgumentNullException("item");
            // NaN/Infinity 会让 <=0 判断恒为 false，必须显式拦截，否则几何坐标
            // 携带 NaN 一路传染到 GDI+ 绘制，抛出"参数无效"。
            if (double.IsNaN(item.Width) || double.IsInfinity(item.Width)
                || double.IsNaN(item.Height) || double.IsInfinity(item.Height)
                || item.Width <= 0 || item.Height <= 0) throw new InvalidOperationException("门窗洞口尺寸无效。");
            var gap = item.HasInstallationGap ? (double.IsNaN(item.InstallationGap) || double.IsInfinity(item.InstallationGap) ? 0d : Math.Max(0d, item.InstallationGap)) : 0d;
            var left = gap; var bottom = gap; var right = item.Width - gap; var top = item.Height - gap;
            if (right <= left || top <= bottom) throw new InvalidOperationException("安装缝大于门窗洞口尺寸。");

            var result = new DoorWindowElevationGeometry
            {
                HoleWidth = item.Width, HoleHeight = item.Height,
                FrameLeft = left, FrameBottom = bottom, FrameRight = right, FrameTop = top
            };
            var cells = CreateCells(item, left, bottom, right, top);
            var cellModes=(item.CellOpeningModes ?? string.Empty).Split(new[] {'|'},StringSplitOptions.None);
            for(var index=0;index<cells.Count;index++) {
                var cell=cells[index];
                if(string.IsNullOrWhiteSpace(cell.Opening))cell.Opening=item.DivisionPreset=="自定义"&&cellModes.Length==cells.Count
                    ?cellModes[index]:item.OpeningMode;
                // Resolve paired modes once so elevation, plan, picking and 3D share the same hinges.
                if(cell.Opening=="双扇平开")cell.Opening=cell.Left<(left+right)/2d?"左平开":"右平开";
            }
            MarkDoorCells(item, cells, left, right);
            if (item.UseCombinedOpeningPanelDefaults && item.ElevationType == "门联窗"
                && ((item.DivisionPreset ?? string.Empty).Trim() != "自定义" || string.IsNullOrWhiteSpace(item.CustomCellLayout)))
            {
                foreach (var cell in cells) cell.Material = cell.IsDoor ? "实板" : "玻璃";
            }
            result.Cells.AddRange(cells);
            if (item.HasInstallationGap && gap > 0d) result.Lines.AddRange(BuildInstallationGapOutline(cells, gap));
            AddCellBoundaryLines(result, cells, item);
            AddProfileWidthLines(result, cells, item.HasOuterFrame ? Math.Max(0d, item.OuterFrameWidth) : 0d, item.HasMullion ? Math.Max(0d, item.MullionWidth) : 0d, item);
            AddDoorFrameLines(result, cells, item);
            AddMaterialSymbols(result, cells, item);
            AddOpeningSymbols(result, item);
            AddArchTopLine(result, item);
            AddBayWindowReturnFaces(result, item);
            return result;
        }

        /// <summary>
        /// 凸窗的左右转折面采用三面展开表达：左右面与中间窗面同高、按深度展开为平面宽度，
        /// 仅以竖向分隔线区分三面，不绘制斜线或透视收口。转折面可各自设为墙或窗。
        /// </summary>
        private static void AddBayWindowReturnFaces(DoorWindowElevationGeometry geometry, DoorWindowScheduleItem item)
        {
            if (geometry == null || item == null || !string.Equals(item.ElevationType, "凸窗", StringComparison.Ordinal)) return;
            var leftDepth = NormalizeBayDepth(item.BayLeftDepth);
            var rightDepth = NormalizeBayDepth(item.BayRightDepth);
            var leftIsWindow = string.Equals((item.BayLeftSide ?? "墙").Trim(), "窗", StringComparison.Ordinal);
            var rightIsWindow = string.Equals((item.BayRightSide ?? "墙").Trim(), "窗", StringComparison.Ordinal);
            // 展开面按实际深度 1:1 展开，不做透视压缩。
            geometry.BayLeftExtent = leftDepth;
            geometry.BayRightExtent = rightDepth;
            AddReturn(true, geometry.BayLeftExtent, leftIsWindow);
            AddReturn(false, geometry.BayRightExtent, rightIsWindow);

            void AddReturn(bool onLeft, double depth, bool isWindow)
            {
                if (depth <= .01d) return;
                var x = onLeft ? 0d : geometry.HoleWidth;
                var outerX = onLeft ? x - depth : x + depth;
                var bottom = 0d; var top = geometry.HoleHeight;
                // 三面展开：转折面为完整矩形，x 位置就是与主窗面的分隔线。
                geometry.Lines.Add(new DoorWindowLineSegment(outerX, bottom, outerX, top, DoorWindowLineRole.Frame));
                geometry.Lines.Add(new DoorWindowLineSegment(outerX, bottom, x, bottom, DoorWindowLineRole.Frame));
                geometry.Lines.Add(new DoorWindowLineSegment(outerX, top, x, top, DoorWindowLineRole.Frame));
                if (isWindow)
                {
                    var gap = item.HasInstallationGap ? Math.Max(0d, item.InstallationGap) : 0d;
                    var sideItem = CreateBayReturnItem(item, onLeft);
                    var sideGeometry = Build(sideItem);
                    var offsetX = onLeft ? -depth : geometry.HoleWidth;
                    foreach (var line in sideGeometry.Lines.Where(line => line.Role != DoorWindowLineRole.Hole))
                        geometry.Lines.Add(new DoorWindowLineSegment(line.X1 + offsetX, line.Y1 + gap, line.X2 + offsetX, line.Y2 + gap, line.Role)
                            { OpeningPathId = line.OpeningPathId == null ? null : (onLeft ? "bay-left-" : "bay-right-") + line.OpeningPathId });
                    // 侧窗格也纳入整体门窗的尺寸边界，生成标注时与正面一起连续标注。
                    foreach (var cell in sideGeometry.Cells)
                        geometry.Cells.Add(new DoorWindowCell(cell.Left + offsetX, cell.Bottom + gap, cell.Right + offsetX, cell.Top + gap)
                        { Opening = cell.Opening, Material = cell.Material, IsDoor = cell.IsDoor, IsDeleted = cell.IsDeleted });
                }
                else
                {
                    // 墙面同样是展开面，仅以短横线表示实体墙，不画透视斜线。
                    var y1 = bottom + (top - bottom) * .33d; var y2 = bottom + (top - bottom) * .67d;
                    geometry.Lines.Add(new DoorWindowLineSegment(outerX, y1, x, y1, DoorWindowLineRole.Material));
                    geometry.Lines.Add(new DoorWindowLineSegment(outerX, y2, x, y2, DoorWindowLineRole.Material));
                }
            }
        }

        public static DoorWindowScheduleItem CreateBayReturnItem(DoorWindowScheduleItem item, bool onLeft)
        {
            var depth=NormalizeBayDepth(onLeft ? item.BayLeftDepth : item.BayRightDepth);
            var gap=item.HasInstallationGap ? Math.Max(0d,item.InstallationGap) : 0d;
            var clearHeight = Math.Max(1d, item.Height - gap * 2d);
            var layoutValue = onLeft ? item.BayLeftCellLayout : item.BayRightCellLayout;
            var layout = ParseCellLayout(layoutValue);
            if (layout.Count == 0)
                layout.Add(new DoorWindowLayoutCell { Left = 0d, Bottom = 0d, Right = depth, Top = clearHeight, Opening = "固定", Material = "玻璃" });
            NormalizeBayLayout(layout, depth, clearHeight);
            return new DoorWindowScheduleItem
            {
                Width = depth, Height = clearHeight, ElevationType = "普通窗", DivisionPreset = "自定义", OpeningMode = "自定义",
                HasInstallationGap = false, InstallationGap = 0d, HasOuterFrame = item.HasOuterFrame, OuterFrameWidth = item.OuterFrameWidth,
                HasMullion = item.HasMullion, MullionWidth = item.MullionWidth, Material = "玻璃",
                CustomCellLayout = SerializeCellLayout(layout), CellOpeningModes = string.Join("|", layout.Select(cell => cell.Opening ?? "固定"))
            };
        }

        private static void NormalizeBayLayout(IList<DoorWindowLayoutCell> cells, double width, double height)
        {
            if (cells == null || cells.Count == 0) return;
            var oldWidth = cells.Max(x => x.Right); var oldHeight = cells.Max(x => x.Top);
            if (oldWidth <= 0d || oldHeight <= 0d) return;
            var sx = width / oldWidth; var sy = height / oldHeight;
            foreach (var cell in cells) { cell.Left *= sx; cell.Right *= sx; cell.Bottom *= sy; cell.Top *= sy; }
        }

        public static double NormalizeBayDepth(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0d) return 600d;
            return Math.Min(5000d, value);
        }

        /// <summary>拱形窗：在顶部亮子内画一条圆弧分格线，表示拱形轮廓（折线逼近，便于预览与 CAD 统一绘制）。</summary>
        private static void AddArchTopLine(DoorWindowElevationGeometry geometry, DoorWindowScheduleItem item)
        {
            if (item == null || geometry == null) return;
            var isArch = string.Equals(item.ElevationType, "拱形窗", StringComparison.Ordinal) || (item.DivisionPreset ?? string.Empty) == "拱形亮子";
            if (!isArch) return;
            var topCell = geometry.Cells.OrderByDescending(x => x.Top).FirstOrDefault();
            if (topCell == null) return;
            var left = topCell.Left; var right = topCell.Right; var bottom = topCell.Bottom; var top = topCell.Top;
            var centerX = (left + right) / 2d; var width = right - left;
            var radius = Math.Min(width / 2d, Math.Max(0d, top - bottom));
            if (radius <= 0.5d) return;
            const int segments = 16;
            for (var index = 0; index < segments; index++)
            {
                var angle1 = Math.PI - Math.PI * index / segments; var angle2 = Math.PI - Math.PI * (index + 1) / segments;
                var x1 = centerX + Math.Cos(angle1) * radius; var y1 = bottom + Math.Sin(angle1) * radius;
                var x2 = centerX + Math.Cos(angle2) * radius; var y2 = bottom + Math.Sin(angle2) * radius;
                geometry.Lines.Add(new DoorWindowLineSegment(x1, y1, x2, y2, DoorWindowLineRole.Mullion));
            }
        }

        public static List<DoorWindowLineSegment> BuildInstallationGapOutline(IList<DoorWindowCell> cells, double gap)
        {
            const double tolerance = .001d; var result = new List<DoorWindowLineSegment>();
            if (cells == null || cells.Count == 0 || gap <= 0d) return result;
            var xs = DistinctCoordinates(cells.SelectMany(x => new[] { x.Left, x.Right }));
            var ys = DistinctCoordinates(cells.SelectMany(x => new[] { x.Bottom, x.Top }));
            if (xs.Count < 2 || ys.Count < 2) return result;
            var occupied = new bool[xs.Count - 1, ys.Count - 1];
            for (var x = 0; x < xs.Count - 1; x++)
                for (var y = 0; y < ys.Count - 1; y++)
                {
                    var cx = (xs[x] + xs[x + 1]) / 2d; var cy = (ys[y] + ys[y + 1]) / 2d;
                    occupied[x, y] = cells.Any(cell => cx > cell.Left - tolerance && cx < cell.Right + tolerance && cy > cell.Bottom - tolerance && cy < cell.Top + tolerance);
                }
            var edges = new List<BoundaryEdge>();
            for (var x = 0; x < xs.Count - 1; x++)
                for (var y = 0; y < ys.Count - 1; y++)
                {
                    if (!occupied[x, y]) continue;
                    if (y == 0 || !occupied[x, y - 1]) edges.Add(new BoundaryEdge(xs[x], ys[y], xs[x + 1], ys[y], 0, -1));
                    if (x == xs.Count - 2 || !occupied[x + 1, y]) edges.Add(new BoundaryEdge(xs[x + 1], ys[y], xs[x + 1], ys[y + 1], 1, 0));
                    if (y == ys.Count - 2 || !occupied[x, y + 1]) edges.Add(new BoundaryEdge(xs[x + 1], ys[y + 1], xs[x], ys[y + 1], 0, 1));
                    if (x == 0 || !occupied[x - 1, y]) edges.Add(new BoundaryEdge(xs[x], ys[y + 1], xs[x], ys[y], -1, 0));
                }
            while (edges.Count > 0)
            {
                var loop = new List<BoundaryEdge> { edges[0] }; edges.RemoveAt(0);
                while (!Near(loop[loop.Count - 1].X2, loop[loop.Count - 1].Y2, loop[0].X1, loop[0].Y1) && edges.Count > 0)
                {
                    var next = edges.FindIndex(edge => Near(loop[loop.Count - 1].X2, loop[loop.Count - 1].Y2, edge.X1, edge.Y1));
                    if (next < 0) break; loop.Add(edges[next]); edges.RemoveAt(next);
                }
                if (loop.Count == 0) continue;
                var vertices = new List<double[]>();
                for (var index = 0; index < loop.Count; index++)
                {
                    var current = loop[index]; var previous = loop[(index + loop.Count - 1) % loop.Count];
                    var sameNormal = Math.Abs(previous.NormalX - current.NormalX) < tolerance && Math.Abs(previous.NormalY - current.NormalY) < tolerance;
                    var offsetX = sameNormal ? current.NormalX * gap : (previous.NormalX + current.NormalX) * gap;
                    var offsetY = sameNormal ? current.NormalY * gap : (previous.NormalY + current.NormalY) * gap;
                    vertices.Add(new[] { current.X1 + offsetX, current.Y1 + offsetY });
                }
                for (var index = 0; index < vertices.Count; index++)
                {
                    var next = vertices[(index + 1) % vertices.Count]; var current = vertices[index];
                    if (!Near(current[0], current[1], next[0], next[1])) result.Add(new DoorWindowLineSegment(current[0], current[1], next[0], next[1], DoorWindowLineRole.Hole));
                }
            }
            return result;

            List<double> DistinctCoordinates(IEnumerable<double> values)
            {
                var ordered = values.OrderBy(x => x).ToList(); var distinct = new List<double>();
                foreach (var value in ordered) if (distinct.Count == 0 || Math.Abs(value - distinct[distinct.Count - 1]) > tolerance) distinct.Add(value);
                return distinct;
            }
            bool Near(double x1, double y1, double x2, double y2) { return Math.Abs(x1 - x2) <= tolerance && Math.Abs(y1 - y2) <= tolerance; }
        }

        private static List<DoorWindowCell> CreateCells(DoorWindowScheduleItem item, double left, double bottom, double right, double top)
        {
            var cells = new List<DoorWindowCell>();
            var width = right - left; var height = top - bottom;
            var preset = (item.DivisionPreset ?? string.Empty).Trim();
            if (preset == "自定义")
            {
                var layout = ParseCellLayout(item.CustomCellLayout);
                if (layout.Count > 0)
                {
                    ValidateCellLayout(layout, width, height);
                    foreach (var cell in layout.Where(x => !x.IsDeleted))
                        cells.Add(new DoorWindowCell(left + cell.Left, bottom + cell.Bottom, left + cell.Right, bottom + cell.Top) { Opening = cell.Opening, Material = string.IsNullOrWhiteSpace(cell.Material) ? (string.IsNullOrWhiteSpace(item.Material) ? "无" : item.Material) : cell.Material, IsDoor = cell.IsDoor, IsDeleted = false });
                    if (cells.Count == 0) throw new InvalidOperationException("至少要保留一个门窗面板。");
                    return cells;
                }
                var columns = ParseRatios(item.CustomColumnRatios); var rows = ParseRatios(item.CustomRowRatios);
                if (columns.Count == 0 || rows.Count == 0) throw new InvalidOperationException("自定义分格比例无效。");
                var columnSizes = ResolveActualSizes(item.CustomColumnWidths, columns, width, "列宽");
                var rowSizes = ResolveActualSizes(item.CustomRowHeights, rows, height, "行高");
                var y = bottom;
                foreach (var rowSize in rowSizes)
                {
                    var nextY = y + rowSize; var x = left;
                    foreach (var columnSize in columnSizes)
                    {
                        var nextX = x + columnSize; cells.Add(new DoorWindowCell(x, y, nextX, nextY)); x = nextX;
                    }
                    y = nextY;
                }
                foreach (var cell in cells) cell.Material = string.IsNullOrWhiteSpace(item.Material) ? "无" : item.Material;
                return cells;
            }
            switch (preset)
            {
                case "双扇等分":
                    cells.Add(new DoorWindowCell(left, bottom, left + width / 2d, top));
                    cells.Add(new DoorWindowCell(left + width / 2d, bottom, right, top));
                    break;
                case "三扇等分":
                    for (var index = 0; index < 3; index++) cells.Add(new DoorWindowCell(left + width * index / 3d, bottom, left + width * (index + 1) / 3d, top));
                    break;
                case "四扇等分":
                    for (var index = 0; index < 4; index++) cells.Add(new DoorWindowCell(left + width * index / 4d, bottom, left + width * (index + 1) / 4d, top));
                    break;
                case "五扇等分":
                    for (var index = 0; index < 5; index++) cells.Add(new DoorWindowCell(left + width * index / 5d, bottom, left + width * (index + 1) / 5d, top));
                    break;
                case "拱形亮子":
                    // 下方矩形分格 + 顶部拱形亮子（亮子内横向一至两扇）。
                    var archBottom = bottom + height * .68d;
                    if (width > 1500d)
                    {
                        cells.Add(new DoorWindowCell(left, bottom, left + width / 2d, archBottom));
                        cells.Add(new DoorWindowCell(left + width / 2d, bottom, right, archBottom));
                        cells.Add(new DoorWindowCell(left, archBottom, right, top));
                    }
                    else
                    {
                        cells.Add(new DoorWindowCell(left, bottom, right, archBottom));
                        cells.Add(new DoorWindowCell(left, archBottom, right, top));
                    }
                    break;
                case "上亮":
                    cells.Add(new DoorWindowCell(left, bottom, right, bottom + height * .72d));
                    cells.Add(new DoorWindowCell(left, bottom + height * .72d, right, top));
                    break;
                case "侧亮":
                    cells.Add(new DoorWindowCell(left, bottom, left + width * .68d, top));
                    cells.Add(new DoorWindowCell(left + width * .68d, bottom, right, top));
                    break;
                case "上亮+侧亮":
                    var splitX = left + width * .68d; var splitY = bottom + height * .72d;
                    cells.Add(new DoorWindowCell(left, bottom, splitX, splitY));
                    cells.Add(new DoorWindowCell(splitX, bottom, right, splitY));
                    cells.Add(new DoorWindowCell(left, splitY, right, top));
                    break;
                case "门联窗":
                    var doorX = left + width * .58d;
                    cells.Add(new DoorWindowCell(left, bottom, doorX, top));
                    cells.Add(new DoorWindowCell(doorX, bottom, right, top));
                    break;
                default:
                    cells.Add(new DoorWindowCell(left, bottom, right, top));
                    break;
            }
            foreach (var cell in cells) cell.Material = string.IsNullOrWhiteSpace(item.Material) ? "无" : item.Material;
            return cells;
        }

        private static void AddDividerLines(DoorWindowElevationGeometry geometry, IList<DoorWindowCell> cells, double left, double bottom, double right, double top)
        {
            var vertical = new HashSet<string>(); var horizontal = new HashSet<string>();
            foreach (var cell in cells)
            {
                AddVertical(cell.Left, cell.Bottom, cell.Top); AddVertical(cell.Right, cell.Bottom, cell.Top);
                AddHorizontal(cell.Bottom, cell.Left, cell.Right); AddHorizontal(cell.Top, cell.Left, cell.Right);
            }

            void AddVertical(double x, double start, double end)
            {
                if (x <= left + .001 || x >= right - .001) return;
                var key = x.ToString("0.###") + ":" + start.ToString("0.###") + ":" + end.ToString("0.###");
                if (vertical.Add(key)) geometry.Lines.Add(new DoorWindowLineSegment(x, start, x, end, DoorWindowLineRole.Mullion));
            }
            void AddHorizontal(double y, double start, double end)
            {
                if (y <= bottom + .001 || y >= top - .001) return;
                var key = y.ToString("0.###") + ":" + start.ToString("0.###") + ":" + end.ToString("0.###");
                if (horizontal.Add(key)) geometry.Lines.Add(new DoorWindowLineSegment(start, y, end, y, DoorWindowLineRole.Mullion));
            }
        }

        private static void AddCellBoundaryLines(DoorWindowElevationGeometry geometry, IList<DoorWindowCell> cells, DoorWindowScheduleItem item)
        {
            const double tolerance = .05d; var keys = new HashSet<string>();
            for (var index = 0; index < cells.Count; index++)
            {
                var cell = cells[index];
                Add(cell.Left, cell.Bottom, cell.Left, cell.Top, SharedNeighbor(index, true, cell.Left, cell.Bottom, cell.Top), true, cell, index);
                Add(cell.Right, cell.Bottom, cell.Right, cell.Top, SharedNeighbor(index, true, cell.Right, cell.Bottom, cell.Top), true, cell, index);
                Add(cell.Left, cell.Bottom, cell.Right, cell.Bottom, SharedNeighbor(index, false, cell.Bottom, cell.Left, cell.Right), false, cell, index);
                Add(cell.Left, cell.Top, cell.Right, cell.Top, SharedNeighbor(index, false, cell.Top, cell.Left, cell.Right), false, cell, index);
            }

            DoorWindowCell SharedNeighbor(int owner, bool vertical, double coordinate, double start, double end)
            {
                for (var otherIndex = 0; otherIndex < cells.Count; otherIndex++)
                {
                    if (otherIndex == owner) continue; var other = cells[otherIndex];
                    var adjacent = vertical
                        ? (Math.Abs(other.Left - coordinate) < tolerance || Math.Abs(other.Right - coordinate) < tolerance) && Math.Min(end, other.Top) - Math.Max(start, other.Bottom) > tolerance
                        : (Math.Abs(other.Bottom - coordinate) < tolerance || Math.Abs(other.Top - coordinate) < tolerance) && Math.Min(end, other.Right) - Math.Max(start, other.Left) > tolerance;
                    if (adjacent) return other;
                }
                return null;
            }
            void Add(double x1, double y1, double x2, double y2, DoorWindowCell neighbor, bool vertical, DoorWindowCell owner, int ownerIndex)
            {
                if (neighbor != null)
                {
                    // 相邻门扇或可开启窗扇取消实体分隔框，仅保留一根中心实线；上悬、下悬仍按普通分隔框处理。
                    if (!item.HasMullion || vertical && MergeDoorDivider(owner, neighbor))
                    {
                        if (item.HasMullion && vertical) TrimMergedDivider(ownerIndex, owner, ref y1, ref y2);
                        if (vertical ? y2 <= y1 + tolerance : x2 <= x1 + tolerance) return;
                        var divider = x1.ToString("0.###") + ":" + y1.ToString("0.###") + ":" + x2.ToString("0.###") + ":" + y2.ToString("0.###") + ":D";
                        if (keys.Add(divider)) geometry.Lines.Add(new DoorWindowLineSegment(x1, y1, x2, y2, DoorWindowLineRole.Frame));
                    }
                    return;
                }
                var forward = x1.ToString("0.###") + ":" + y1.ToString("0.###") + ":" + x2.ToString("0.###") + ":" + y2.ToString("0.###");
                var reverse = x2.ToString("0.###") + ":" + y2.ToString("0.###") + ":" + x1.ToString("0.###") + ":" + y1.ToString("0.###");
                if (keys.Contains(forward) || keys.Contains(reverse)) return; keys.Add(forward);
                geometry.Lines.Add(new DoorWindowLineSegment(x1, y1, x2, y2, DoorWindowLineRole.Frame));
            }
            void TrimMergedDivider(int ownerIndex, DoorWindowCell owner, ref double start, ref double end)
            {
                var mullion = Math.Max(0d, item.MullionWidth);
                var outer = item.HasOuterFrame ? Math.Max(0d, item.OuterFrameWidth) : 0d;
                var bottomNeighbor = SharedNeighbor(ownerIndex, false, owner.Bottom, owner.Left, owner.Right);
                var topNeighbor = SharedNeighbor(ownerIndex, false, owner.Top, owner.Left, owner.Right);
                start += bottomNeighbor != null ? mullion / 2d : IsNShapedDoor(item, owner) ? 0d : outer;
                end -= topNeighbor != null ? mullion / 2d : outer;
            }
        }

        public static double[] PanelBounds(DoorWindowCell cell, IList<DoorWindowCell> cells, DoorWindowScheduleItem item)
        {
            var outer=item.HasOuterFrame ? Math.Max(0,item.OuterFrameWidth) : 0;
            var mullion=item.HasMullion ? Math.Max(0,item.MullionWidth) : 0;
            DoorWindowCell Neighbor(bool vertical,double coordinate) => cells.FirstOrDefault(other=> !ReferenceEquals(other,cell)
                && (vertical ? (Math.Abs(other.Left-coordinate)<.05 || Math.Abs(other.Right-coordinate)<.05) && Math.Min(cell.Top,other.Top)-Math.Max(cell.Bottom,other.Bottom)>.05
                : (Math.Abs(other.Bottom-coordinate)<.05 || Math.Abs(other.Top-coordinate)<.05) && Math.Min(cell.Right,other.Right)-Math.Max(cell.Left,other.Left)>.05));
            double Inset(bool vertical,double coordinate) { var other=Neighbor(vertical,coordinate); return other==null ? outer : vertical && MergeDoorDivider(cell,other) ? 0 : mullion/2; }
            var w=(cell.Right-cell.Left)*.45;var h=(cell.Top-cell.Bottom)*.45;
            return new[] {cell.Left+Math.Min(w,Inset(true,cell.Left)),cell.Bottom+(Neighbor(false,cell.Bottom)==null && IsNShapedDoor(item,cell) ? 0 : Math.Min(h,Inset(false,cell.Bottom))),
                cell.Right-Math.Min(w,Inset(true,cell.Right)),cell.Top-Math.Min(h,Inset(false,cell.Top))};
        }

        private static void AddProfileWidthLines(DoorWindowElevationGeometry geometry, IList<DoorWindowCell> cells, double outerWidth, double mullionWidth, DoorWindowScheduleItem item)
        {
            const double tolerance = .05d; var keys = new HashSet<string>();
            foreach (var cell in cells)
            {
                var width = cell.Right - cell.Left; var height = cell.Top - cell.Bottom;
                var leftNeighbor = Neighbor(cell, true, cell.Left); var rightNeighbor = Neighbor(cell, true, cell.Right);
                var bottomNeighbor = Neighbor(cell, false, cell.Bottom); var topNeighbor = Neighbor(cell, false, cell.Top);
                var nShapedBottom = bottomNeighbor == null && IsNShapedDoor(item, cell);
                var leftInset = leftNeighbor == null ? outerWidth : SharedInset(cell, leftNeighbor, mullionWidth, true);
                var rightInset = rightNeighbor == null ? outerWidth : SharedInset(cell, rightNeighbor, mullionWidth, true);
                var bottomInset = nShapedBottom ? 0d : bottomNeighbor == null ? outerWidth : SharedInset(cell, bottomNeighbor, mullionWidth);
                var topInset = topNeighbor == null ? outerWidth : SharedInset(cell, topNeighbor, mullionWidth);
                leftInset = Math.Min(Math.Max(0d, leftInset), width * .45d); rightInset = Math.Min(Math.Max(0d, rightInset), width * .45d);
                bottomInset = Math.Min(Math.Max(0d, bottomInset), height * .45d); topInset = Math.Min(Math.Max(0d, topInset), height * .45d);
                var bounds=PanelBounds(cell,cells,item);
                var l=bounds[0];var b=bounds[1];var r=bounds[2];var t=bounds[3];
                if (!nShapedBottom && (bottomNeighbor != null && mullionWidth > 0d || bottomNeighbor == null && outerWidth > 0d))
                    Add(l, b, r, b);
                if (rightNeighbor != null && mullionWidth > 0d && !MergeDoorDivider(cell, rightNeighbor) || rightNeighbor == null && outerWidth > 0d) Add(r, b, r, t);
                if (topNeighbor != null && mullionWidth > 0d || topNeighbor == null && outerWidth > 0d) Add(r, t, l, t);
                if (leftNeighbor != null && mullionWidth > 0d && !MergeDoorDivider(cell, leftNeighbor) || leftNeighbor == null && outerWidth > 0d) Add(l, t, l, b);
            }
            DoorWindowCell Neighbor(DoorWindowCell owner, bool vertical, double coordinate)
            {
                foreach (var other in cells.Where(x => !ReferenceEquals(x, owner)))
                {
                    if (vertical && (Math.Abs(other.Left - coordinate) < tolerance || Math.Abs(other.Right - coordinate) < tolerance) && Math.Min(owner.Top, other.Top) - Math.Max(owner.Bottom, other.Bottom) > tolerance) return other;
                    if (!vertical && (Math.Abs(other.Bottom - coordinate) < tolerance || Math.Abs(other.Top - coordinate) < tolerance) && Math.Min(owner.Right, other.Right) - Math.Max(owner.Left, other.Left) > tolerance) return other;
                }
                return null;
            }
            // 先按固定框计算每格净空；开启扇的独立边框在固定框内部另行扣减。
            double SharedInset(DoorWindowCell owner, DoorWindowCell neighbor, double normalWidth, bool vertical = false) { return vertical && MergeDoorDivider(owner, neighbor) ? 0d : normalWidth / 2d; }
            void Add(double x1, double y1, double x2, double y2)
            {
                var key = x1.ToString("0.###") + ":" + y1.ToString("0.###") + ":" + x2.ToString("0.###") + ":" + y2.ToString("0.###");
                if (keys.Add(key)) geometry.Lines.Add(new DoorWindowLineSegment(x1, y1, x2, y2, DoorWindowLineRole.Mullion));
            }
        }

        private static void AddDoorFrameLines(DoorWindowElevationGeometry geometry, IList<DoorWindowCell> cells, DoorWindowScheduleItem item)
        {
            var width = Math.Max(0d, item == null ? 0d : item.DoorFrameWidth);
            if (width <= 0d) return;
            foreach (var cell in cells.Where(x => IsOperable(x.Opening) && !x.IsDeleted))
            {
                var frame = FixedFrameArea(geometry, item, cell);
                var left = frame.Left + width; var right = frame.Right - width;
                var bottom = frame.Bottom + width; var top = frame.Top - width;
                if (right <= left || top <= bottom) continue;
                geometry.Lines.Add(new DoorWindowLineSegment(left, bottom, right, bottom, DoorWindowLineRole.SashFrame));
                geometry.Lines.Add(new DoorWindowLineSegment(right, bottom, right, top, DoorWindowLineRole.SashFrame));
                geometry.Lines.Add(new DoorWindowLineSegment(right, top, left, top, DoorWindowLineRole.SashFrame));
                geometry.Lines.Add(new DoorWindowLineSegment(left, top, left, bottom, DoorWindowLineRole.SashFrame));
            }
        }

        private static void AddMaterialSymbols(DoorWindowElevationGeometry geometry, IList<DoorWindowCell> cells, DoorWindowScheduleItem item)
        {
            const double tolerance = .05d; var outerWidth = item.HasOuterFrame ? Math.Max(0d, item.OuterFrameWidth) : 0d; var mullionWidth = item.HasMullion ? Math.Max(0d, item.MullionWidth) : 0d;
            foreach (var cell in cells)
            {
                var material = string.IsNullOrWhiteSpace(cell.Material) ? "无" : cell.Material;
                if (material == "无") continue;
                var extra = Math.Min(12d, Math.Min(cell.Right - cell.Left, cell.Top - cell.Bottom) * .04d);
                var leftNeighbor = Neighbor(cell, true, cell.Left); var rightNeighbor = Neighbor(cell, true, cell.Right); var bottomNeighbor = Neighbor(cell, false, cell.Bottom); var topNeighbor = Neighbor(cell, false, cell.Top);
                var l = cell.Left + (leftNeighbor == null ? outerWidth : Shared(cell, leftNeighbor, true)) + extra;
                var r = cell.Right - (rightNeighbor == null ? outerWidth : Shared(cell, rightNeighbor, true)) - extra;
                var b = cell.Bottom + (bottomNeighbor == null ? outerWidth : Shared(cell, bottomNeighbor, false)) + extra;
                var t = cell.Top - (topNeighbor == null ? outerWidth : Shared(cell, topNeighbor, false)) - extra;
                if (r <= l || t <= b) continue;
                if (material == "玻璃")
                {
                    var cx = (l + r) / 2d; var cy = (b + t) / 2d; var mark = Math.Min(r - l, t - b) * .09d;
                    for (var index = -1; index <= 1; index++) geometry.Lines.Add(new DoorWindowLineSegment(cx - mark, cy - mark * .45d + index * mark * .55d, cx + mark, cy + mark * .45d + index * mark * .55d, DoorWindowLineRole.Material));
                }
                else if (material == "百叶")
                    for (var index = 1; index < 8; index++) { var y = b + (t - b) * index / 8d; geometry.Lines.Add(new DoorWindowLineSegment(l, y, r, y, DoorWindowLineRole.Material)); }
                else if (material == "实板")
                { geometry.Lines.Add(new DoorWindowLineSegment(l, b, r, t, DoorWindowLineRole.Material)); geometry.Lines.Add(new DoorWindowLineSegment(l, t, r, b, DoorWindowLineRole.Material)); }
            }
            DoorWindowCell Neighbor(DoorWindowCell owner, bool vertical, double coordinate)
            {
                foreach (var other in cells.Where(x => !ReferenceEquals(x, owner)))
                {
                    if (vertical && (Math.Abs(other.Left - coordinate) < tolerance || Math.Abs(other.Right - coordinate) < tolerance) && Math.Min(owner.Top, other.Top) - Math.Max(owner.Bottom, other.Bottom) > tolerance) return other;
                    if (!vertical && (Math.Abs(other.Bottom - coordinate) < tolerance || Math.Abs(other.Top - coordinate) < tolerance) && Math.Min(owner.Right, other.Right) - Math.Max(owner.Left, other.Left) > tolerance) return other;
                }
                return null;
            }
            double Shared(DoorWindowCell owner, DoorWindowCell neighbor, bool vertical)
            {
                return vertical && MergeDoorDivider(owner, neighbor) ? 0d : mullionWidth / 2d;
            }
        }

        public static bool IsOperable(string opening)
        {
            var value = (opening ?? string.Empty).Trim();
            return value != "" && value != "固定" && value != "未设置" && value != "百叶";
        }

        private static void AddOpeningSymbols(DoorWindowElevationGeometry geometry, DoorWindowScheduleItem item)
        {
            var modes = (item.CellOpeningModes ?? string.Empty).Split(new[] { '|' }, StringSplitOptions.None);
            if (item.DivisionPreset == "自定义" && geometry.Cells.Any(x => !string.IsNullOrWhiteSpace(x.Opening)))
            {
                foreach (var cell in geometry.Cells) ApplyOpeningMode(geometry, OpeningArea(geometry, item, cell), cell.Opening);
                return;
            }
            if (item.DivisionPreset == "自定义" && modes.Length == geometry.Cells.Count)
            {
                for (var index = 0; index < geometry.Cells.Count; index++) ApplyOpeningMode(geometry, OpeningArea(geometry, item, geometry.Cells[index]), modes[index]);
                return;
            }
            var mode = (item.OpeningMode ?? string.Empty).Trim();
            if (mode == "" || mode == "未设置" || mode == "固定") return;
            if (mode == "百叶")
            {
                foreach (var source in geometry.Cells)
                {
                    var cell = OpeningArea(geometry, item, source);
                    for (var index = 1; index < 7; index++)
                    {
                        var y = cell.Bottom + (cell.Top - cell.Bottom) * index / 7d;
                        geometry.Lines.Add(new DoorWindowLineSegment(cell.Left, y, cell.Right, y, DoorWindowLineRole.Opening));
                    }
                }
                return;
            }
            if (mode == "双扇平开")
            {
                foreach (var source in geometry.Cells)
                {
                    var cell = OpeningArea(geometry, item, source);
                    ApplyOpeningMode(geometry,cell,source.Opening);
                }
                return;
            }
            foreach (var cell in geometry.Cells)
                ApplyOpeningMode(geometry, OpeningArea(geometry, item, cell), mode);
        }

        private static DoorWindowCell OpeningArea(DoorWindowElevationGeometry geometry, DoorWindowScheduleItem item, DoorWindowCell cell)
        {
            // 开启线取门扇边框的外轮廓：先扣除固定外框/分隔框，再不扣 50 mm 门扇内框。
            // 因而两条开启线只连接可动门扇的上点、下点与对侧中点，不会落到固定框或内框上。
            var sashOuter = FixedFrameArea(geometry, item, cell);
            // 没有外框、没有分隔框、也没有门扇内框时，"门扇外轮廓"恰好等于本格边界，
            // 开启线会与框线完全重合（在 CAD 里表现为一条多余的重复线）。
            // 这种情形按最小内缩收一点：最多 6 mm，且不超过本格短边的 1%。
            if (Math.Abs(sashOuter.Left - cell.Left) < .05d && Math.Abs(sashOuter.Right - cell.Right) < .05d
                && Math.Abs(sashOuter.Bottom - cell.Bottom) < .05d && Math.Abs(sashOuter.Top - cell.Top) < .05d)
            {
                var clearance = Math.Min(6d, Math.Min(cell.Right - cell.Left, cell.Top - cell.Bottom) * .01d);
                if (clearance > 0d && cell.Right - cell.Left > clearance * 2d && cell.Top - cell.Bottom > clearance * 2d)
                    sashOuter = new DoorWindowCell(cell.Left + clearance, cell.Bottom + clearance, cell.Right - clearance, cell.Top - clearance)
                    {
                        Opening = cell.Opening,
                        Material = cell.Material,
                        IsDoor = cell.IsDoor
                    };
            }
            return new DoorWindowCell(sashOuter.Left, sashOuter.Bottom, sashOuter.Right, sashOuter.Top)
            {
                Opening = cell.Opening,
                Material = cell.Material,
                IsDoor = cell.IsDoor
            };
        }

        private static DoorWindowCell FixedFrameArea(DoorWindowElevationGeometry geometry, DoorWindowScheduleItem item, DoorWindowCell cell)
        {
            var bounds=PanelBounds(cell,geometry.Cells,item);
            return new DoorWindowCell(bounds[0],bounds[1],bounds[2],bounds[3]) {Opening=cell.Opening,IsDoor=cell.IsDoor};
        }

        private static bool IsNShapedDoor(DoorWindowScheduleItem item, DoorWindowCell cell)
        {
            return item != null && cell != null && cell.IsDoor && string.Equals(item.DoorFrameType, "N型", StringComparison.Ordinal);
        }

        private static bool MergeDoorDivider(DoorWindowCell first, DoorWindowCell second)
        {
            return first != null && second != null
                && (first.IsDoor && second.IsDoor || IsOperable(first.Opening) && IsOperable(second.Opening))
                && !IsSuspended(first.Opening) && !IsSuspended(second.Opening);
        }

        private static bool IsSuspended(string opening)
        {
            var value = (opening ?? string.Empty).Trim();
            return value == "上悬" || value == "下悬";
        }

        private static void ApplyOpeningMode(DoorWindowElevationGeometry geometry, DoorWindowCell cell, string value)
        {
            var mode = (value ?? string.Empty).Trim();
            if (mode == "" || mode == "未设置" || mode == "固定") return;
            if (mode == "左平开") AddSideHung(geometry.Lines, cell, true);
            else if (mode == "右平开") AddSideHung(geometry.Lines, cell, false);
            else if (mode == "上悬") AddHung(geometry.Lines, cell, true);
            else if (mode == "下悬") AddHung(geometry.Lines, cell, false);
            else if (mode == "中悬")
            {
                // Both triangles point to the horizontal pivot axis.
                var middleY = (cell.Bottom + cell.Top) / 2d;
                var middleX = (cell.Left + cell.Right) / 2d;
                geometry.Lines.Add(new DoorWindowLineSegment(cell.Left, middleY, cell.Right, middleY, DoorWindowLineRole.Opening));
                geometry.Lines.Add(new DoorWindowLineSegment(cell.Left, cell.Top, middleX, middleY, DoorWindowLineRole.Opening));
                geometry.Lines.Add(new DoorWindowLineSegment(cell.Right, cell.Top, middleX, middleY, DoorWindowLineRole.Opening));
                geometry.Lines.Add(new DoorWindowLineSegment(cell.Left, cell.Bottom, middleX, middleY, DoorWindowLineRole.Opening));
                geometry.Lines.Add(new DoorWindowLineSegment(cell.Right, cell.Bottom, middleX, middleY, DoorWindowLineRole.Opening));
            }
            else if (mode == "百叶")
                for (var index = 1; index < 7; index++) { var y = cell.Bottom + (cell.Top - cell.Bottom) * index / 7d; geometry.Lines.Add(new DoorWindowLineSegment(cell.Left, y, cell.Right, y, DoorWindowLineRole.Opening)); }
            else if (mode == "推拉" || mode == "右推拉")
            {
                AddSlidingArrow(geometry.Lines, cell, true);
            }
            else if (mode == "左推拉") AddSlidingArrow(geometry.Lines, cell, false);
            else if (mode == "双向推拉") AddSlidingArrow(geometry.Lines, cell, (cell.Left + cell.Right) / 2d <= (geometry.FrameLeft + geometry.FrameRight) / 2d);
        }

        public static List<double> ParseRatios(string value)
        {
            var result = new List<double>();
            foreach (var token in (value ?? string.Empty).Split(new[] { ',', '，', ';', '；', ':', '：', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            { double number; if (!double.TryParse(token.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) || number <= 0) return new List<double>(); result.Add(number); }
            return result;
        }

        public static List<double> ResolveActualSizes(string actualValue, IList<double> ratios, double total, string label)
        {
            var actual = ParseRatios(actualValue);
            if (!string.IsNullOrWhiteSpace(actualValue) && actual.Count == 0)
                throw new InvalidOperationException((label ?? "尺寸") + "只能填写大于 0 的毫米数值，并用逗号分隔。");
            if (actual.Count > 0)
            {
                if (actual.Count != ratios.Count) throw new InvalidOperationException((label ?? "尺寸") + "数量与分格数量不一致。");
                var difference = Math.Abs(actual.Sum() - total);
                if (difference > Math.Max(0.5d, total * 0.0001d))
                    throw new InvalidOperationException((label ?? "尺寸") + "合计应为 " + total.ToString("0.##") + " mm，当前为 " + actual.Sum().ToString("0.##") + " mm。");
                return actual;
            }
            var ratioTotal = ratios.Sum();
            if (ratioTotal <= 0) throw new InvalidOperationException((label ?? "尺寸") + "比例无效。");
            var result = ratios.Select(x => total * x / ratioTotal).ToList();
            if (result.Count > 0) result[result.Count - 1] += total - result.Sum();
            return result;
        }

        public static List<DoorWindowLayoutCell> ParseCellLayout(string value)
        {
            var result = new List<DoorWindowLayoutCell>();
            foreach (var record in (value ?? string.Empty).Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = record.Split(','); if (parts.Length < 6) return new List<DoorWindowLayoutCell>();
                double left, bottom, right, top;
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out left) || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out bottom) ||
                    !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out right) || !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out top)) return new List<DoorWindowLayoutCell>();
                result.Add(new DoorWindowLayoutCell { Left = left, Bottom = bottom, Right = right, Top = top, Opening = parts[4], IsDoor = parts[5] == "1", IsDeleted = parts.Length > 6 && parts[6] == "1", Material = parts.Length > 7 && !string.IsNullOrWhiteSpace(parts[7]) ? parts[7] : "无" });
            }
            return result;
        }

        public static string SerializeCellLayout(IEnumerable<DoorWindowLayoutCell> cells)
        {
            return string.Join("|", (cells ?? Enumerable.Empty<DoorWindowLayoutCell>()).Select(x =>
                x.Left.ToString("0.###", CultureInfo.InvariantCulture) + "," + x.Bottom.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                x.Right.ToString("0.###", CultureInfo.InvariantCulture) + "," + x.Top.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                (string.IsNullOrWhiteSpace(x.Opening) ? "固定" : x.Opening.Replace(",", string.Empty).Replace("|", string.Empty)) + "," + (x.IsDoor ? "1" : "0") + "," + (x.IsDeleted ? "1" : "0") + "," + (string.IsNullOrWhiteSpace(x.Material) ? "无" : x.Material.Replace(",", string.Empty).Replace("|", string.Empty))));
        }

        public static void ValidateCellLayout(IList<DoorWindowLayoutCell> cells, double width, double height)
        {
            if (cells == null || cells.Count == 0 || cells.All(x => x.IsDeleted)) throw new InvalidOperationException("至少要保留一个门窗面板。");
            const double tolerance = 0.05d;
            var active = cells.Where(x => !x.IsDeleted).ToList();
            foreach (var cell in active)
            {
                if (cell.Left < -tolerance || cell.Bottom < -tolerance || cell.Right > width + tolerance || cell.Top > height + tolerance || cell.Right - cell.Left < 1d || cell.Top - cell.Bottom < 1d)
                    throw new InvalidOperationException("存在超出窗框或尺寸过小的分格。");
            }
            for (var first = 0; first < active.Count; first++) for (var second = first + 1; second < active.Count; second++)
            {
                var overlapWidth = Math.Min(active[first].Right, active[second].Right) - Math.Max(active[first].Left, active[second].Left);
                var overlapHeight = Math.Min(active[first].Top, active[second].Top) - Math.Max(active[first].Bottom, active[second].Bottom);
                if (overlapWidth > tolerance && overlapHeight > tolerance) throw new InvalidOperationException("分格之间存在重叠。");
            }
        }

        private static void MarkDoorCells(DoorWindowScheduleItem item, IList<DoorWindowCell> cells, double left, double right)
        {
            if (item == null || cells == null || cells.Count == 0 || cells.Any(x => x.IsDoor)) return;
            if ((item.ElevationType ?? string.Empty).Contains("门") && !string.Equals(item.ElevationType, "门联窗", StringComparison.Ordinal)) { foreach (var cell in cells) cell.IsDoor = true; return; }
            if (!string.Equals(item.ElevationType, "门联窗", StringComparison.Ordinal)) return;
            var columns = cells.Select(x => new { x.Left, x.Right }).Distinct().OrderBy(x => x.Left).ToList();
            if (columns.Count == 0) return;
            var placement = string.IsNullOrWhiteSpace(item.DoorPlacement) ? "靠左" : item.DoorPlacement;
            var distance = Math.Max(0d, item.DoorEdgeDistance);
            var target = placement == "靠右" ? right - distance : placement == "居中" ? (left + right) / 2d : left + distance;
            var selected = placement == "靠右"
                ? columns.OrderBy(x => Math.Abs(x.Right - target)).First()
                : placement == "居中" ? columns.OrderBy(x => Math.Abs((x.Left + x.Right) / 2d - target)).First()
                : columns.OrderBy(x => Math.Abs(x.Left - target)).First();
            foreach (var cell in cells) if (Math.Abs(cell.Left - selected.Left) < 0.01d && Math.Abs(cell.Right - selected.Right) < 0.01d) cell.IsDoor = true;
        }

        private static void AddSideHung(ICollection<DoorWindowLineSegment> lines, DoorWindowCell cell, bool hingeLeft)
        {
            var hingeX = hingeLeft ? cell.Left : cell.Right; var freeX = hingeLeft ? cell.Right : cell.Left; var middleY = (cell.Bottom + cell.Top) / 2d;
            // Elevation tips point to the physical hinge, not the handle.
            var path = OpeningPath(cell);
            lines.Add(new DoorWindowLineSegment(freeX, cell.Bottom, hingeX, middleY, DoorWindowLineRole.Opening) { OpeningPathId = path });
            lines.Add(new DoorWindowLineSegment(hingeX, middleY, freeX, cell.Top, DoorWindowLineRole.Opening) { OpeningPathId = path });
        }

        private static void AddHung(ICollection<DoorWindowLineSegment> lines, DoorWindowCell cell, bool hingeTop)
        {
            var hingeY = hingeTop ? cell.Top : cell.Bottom; var freeY = hingeTop ? cell.Bottom : cell.Top; var middleX = (cell.Left + cell.Right) / 2d;
            var path = OpeningPath(cell);
            lines.Add(new DoorWindowLineSegment(cell.Left, freeY, middleX, hingeY, DoorWindowLineRole.Opening) { OpeningPathId = path });
            lines.Add(new DoorWindowLineSegment(middleX, hingeY, cell.Right, freeY, DoorWindowLineRole.Opening) { OpeningPathId = path });
        }

        private static string OpeningPath(DoorWindowCell cell) => string.Join(":", new[] { cell.Left, cell.Bottom, cell.Right, cell.Top }
            .Select(value => value.ToString("R", CultureInfo.InvariantCulture)));


        private static void AddSlidingArrow(ICollection<DoorWindowLineSegment> lines, DoorWindowCell cell, bool pointsRight, double verticalOffsetFactor = 0d)
        {
            var width = cell.Right - cell.Left; var height = cell.Top - cell.Bottom; var y = (cell.Bottom + cell.Top) / 2d + height * verticalOffsetFactor;
            var start = pointsRight ? cell.Left + width * .18d : cell.Right - width * .18d; var end = pointsRight ? cell.Right - width * .18d : cell.Left + width * .18d;
            var head = Math.Min(width, height) * .10d; var sign = pointsRight ? -1d : 1d;
            lines.Add(new DoorWindowLineSegment(start, y, end, y, DoorWindowLineRole.Opening));
            lines.Add(new DoorWindowLineSegment(end + sign * head, y + head * .45d, end, y, DoorWindowLineRole.Opening));
            lines.Add(new DoorWindowLineSegment(end + sign * head, y - head * .45d, end, y, DoorWindowLineRole.Opening));
        }

        private static void AddRectangle(ICollection<DoorWindowLineSegment> lines, double left, double bottom, double right, double top, DoorWindowLineRole role)
        {
            lines.Add(new DoorWindowLineSegment(left, bottom, right, bottom, role));
            lines.Add(new DoorWindowLineSegment(right, bottom, right, top, role));
            lines.Add(new DoorWindowLineSegment(right, top, left, top, role));
            lines.Add(new DoorWindowLineSegment(left, top, left, bottom, role));
        }
    }
}
