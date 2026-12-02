using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using BatchPdfPublisher.Models;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace BatchPdfPublisher.Services
{
    internal static class ExternalCadPreview
    {
        private const int DragBudget = 6000;

        internal static IEnumerable<DetailPreviewPrimitive> Asset(ExternalCadAsset asset, Point3d anchor, double x, double y, double factor,
            int turns = 0)
        {
            foreach (var original in asset.Preview)
            {
                Point2d MovePoint(Point2d point)
                {
                    var p = Rotate((point.X - anchor.X) * factor, (point.Y - anchor.Y) * factor, turns);
                    return new Point2d(x + p.X, y + p.Y);
                }
                yield return Transform(original, MovePoint);
            }
        }

        internal static DetailPreviewPrimitive Transform(DetailPreviewPrimitive original, Func<Point2d, Point2d> move)
        {
            var a = move(new Point2d(original.X1, original.Y1));
            var b = move(new Point2d(original.X2, original.Y2));
            var part = ExternalCadSheet.Shape(original.Kind, a.X, a.Y, b.X, b.Y, original.Text);
            part.Rgb = original.Rgb;
            part.FillOpacity = original.FillOpacity;
            part.FillLoops = original.FillLoops?.Select(loop => loop.Select(move).ToArray()).ToArray();
            return part;
        }

        internal static Point2d Rotate(double x, double y, int turns)
        {
            switch (turns % 4)
            {
                case 1: return new Point2d(-y, x);
                case 2: return new Point2d(-x, -y);
                case 3: return new Point2d(y, -x);
                default: return new Point2d(x, y);
            }
        }

        internal static int NextClockwiseTurn(int turns) => (turns + 3) % 4;

        internal static List<DetailPreviewPrimitive> Frame(Document doc, FrameDefinition frame, int scale)
        {
            if (frame == null) return new List<DetailPreviewPrimitive>();
            using (var read = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var blocks = (BlockTable)read.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                var current = FrameTemplateStore.FindCurrentDefinition(blocks, read, frame);
                if (current != null) return ReadFrame(current, read, frame, scale);
            }

            var path = FrameTemplatePaths.ExistingSnapshot(frame);
            if (path == null) throw new InvalidOperationException("此图框缺少可用模板，请先补齐登记图框。");
            return FrameSnapshot(path, frame, scale);
        }

        internal static List<DetailPreviewPrimitive> FrameSnapshot(string path, FrameDefinition frame, int scale)
        {
            using (var snapshot = ExternalCadLibrary.OpenDrawing(path))
            using (var read = snapshot.TransactionManager.StartOpenCloseTransaction())
            {
                var record = (BlockTableRecord)read.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(snapshot), OpenMode.ForRead);
                return ReadFrame(record, read, frame, scale);
            }
        }

        private static List<DetailPreviewPrimitive> ReadFrame(BlockTableRecord definition, Transaction read, FrameDefinition frame, int scale)
        {
            var placement = FrameBlockPlacementService.Measure(definition, read, frame, scale);
            return ExternalCadThumbnail.Capture(definition.Cast<ObjectId>(), read, frame: true)
                .Select(part => Transform(part, p => new Point2d((p.X - placement.DefinitionMinimum.X) * placement.Factor,
                    (p.Y - placement.DefinitionMinimum.Y) * placement.Factor))).ToList();
        }

        internal static IEnumerable<DetailPreviewPrimitive> Page(ExternalCadSheet sheet, int page, IReadOnlyList<DetailPreviewPrimitive> frame)
        {
            foreach (var part in frame) yield return part;
            foreach (var slot in sheet.Slots.Where(slot => slot.Page == page))
            {
                foreach (var part in Asset(slot.Asset, slot.Asset.Bounds.MinPoint, slot.X, slot.Y,
                    ExternalCadLibrary.ToUnits(slot.Asset.Units, UnitsValue.Millimeters))) yield return part;
                foreach (var part in ExternalCadSheet.Label(slot.Title, slot.Number, sheet.Scale, slot.X + slot.Width / 2, slot.Y))
                    yield return part;
                if (slot.OverflowsFrame)
                {
                    var min = new Point2d(slot.CellLeft, slot.CellBottom);
                    var max = new Point2d(slot.CellLeft + slot.CellWidth, slot.CellBottom + slot.CellHeight);
                    foreach (var edge in Outline(min, max))
                    {
                        edge.Rgb = 0xFF766B;
                        yield return edge;
                    }
                }
            }
        }

        internal static IEnumerable<DetailPreviewPrimitive> BatchPlacement(ExternalCadSheet sheet, IReadOnlyList<DetailPreviewPrimitive> frame)
        {
            var detailed = GeometryCost(frame) * sheet.PageCount + sheet.Slots.Sum(slot => GeometryCost(slot.Asset.Preview)) <= DragBudget;
            for (var page = 0; page < sheet.PageCount; page++)
            {
                var offset = page * (sheet.PageWidth + sheet.PageGap);
                var parts = detailed ? Page(sheet, page, frame) : PageOutlines(sheet, page);
                foreach (var part in parts) yield return Transform(part, p => new Point2d(p.X + offset, p.Y));
            }
        }

        private static IEnumerable<DetailPreviewPrimitive> PageOutlines(ExternalCadSheet sheet, int page)
        {
            if (sheet.Frame != null)
                foreach (var line in Outline(Point2d.Origin, new Point2d(sheet.PageWidth, sheet.PageHeight))) yield return line;
            foreach (var slot in sheet.Slots.Where(slot => slot.Page == page))
            {
                var size = slot.Asset.Bounds.MaxPoint - slot.Asset.Bounds.MinPoint;
                var factor = ExternalCadLibrary.ToUnits(slot.Asset.Units, UnitsValue.Millimeters);
                foreach (var line in Outline(new Point2d(slot.X, slot.Y), new Point2d(slot.X + size.X * factor, slot.Y + size.Y * factor)))
                    yield return line;
                foreach (var part in ExternalCadSheet.Label(slot.Title, slot.Number, sheet.Scale, slot.X + slot.Width / 2, slot.Y))
                    yield return part;
            }
        }

        internal static IEnumerable<DetailPreviewPrimitive> Single(ExternalCadSheet sheet, ExternalCadAsset asset, int turns)
            => SinglePlacement(sheet, asset, new ExternalCadPlacementTransform(turns));

        internal static IEnumerable<DetailPreviewPrimitive> SinglePlacement(ExternalCadSheet sheet, ExternalCadAsset asset,
            ExternalCadPlacementTransform placement)
        {
            var factor = ExternalCadLibrary.ToUnits(asset.Units, UnitsValue.Millimeters);
            var matrix = placement.Matrix(Point3d.Origin, placement.Anchor(asset), factor);
            var bounds = asset.Bounds;
            bounds.TransformBy(matrix);
            var a = new Point2d(bounds.MinPoint.X, bounds.MinPoint.Y);
            var b = new Point2d(bounds.MaxPoint.X, bounds.MaxPoint.Y);
            Point2d Project(Point2d source)
            {
                var point = new Point3d(source.X, source.Y, 0).TransformBy(matrix);
                return new Point2d(point.X, point.Y);
            }
            var parts = GeometryCost(asset.Preview) <= DragBudget
                ? asset.Preview.Select(part => Transform(part, Project)) : Outline(a, b);
            foreach (var part in parts) yield return part;
            foreach (var part in ExternalCadSheet.Label(sheet.Title && !asset.HasNativeTitle ? sheet.SingleTitle : null, sheet.Number ? sheet.SingleNumber : null,
                sheet.Scale, (a.X + b.X) / 2, Math.Min(a.Y, b.Y))) yield return part;
        }

        private static long GeometryCost(IEnumerable<DetailPreviewPrimitive> parts) =>
            parts.Sum(part => 1L + (part.FillLoops?.Sum(loop => (long)loop.Length) ?? 0));

        private static IEnumerable<DetailPreviewPrimitive> Outline(Point2d a, Point2d b)
        {
            yield return ExternalCadSheet.Shape(DetailPreviewPrimitiveKind.Line, a.X, a.Y, b.X, a.Y);
            yield return ExternalCadSheet.Shape(DetailPreviewPrimitiveKind.Line, b.X, a.Y, b.X, b.Y);
            yield return ExternalCadSheet.Shape(DetailPreviewPrimitiveKind.Line, b.X, b.Y, a.X, b.Y);
            yield return ExternalCadSheet.Shape(DetailPreviewPrimitiveKind.Line, a.X, b.Y, a.X, a.Y);
        }
    }

    internal sealed class ExternalCadInsertionJig : DrawJig
    {
        private readonly Document _document;
        private readonly bool _single;
        private readonly bool _hasFrame;
        private readonly Func<ExternalCadPlacementTransform, IEnumerable<DetailPreviewPrimitive>> _geometry;
        private readonly double _unit;
        private List<DetailPreviewPrimitive> _preview;
        private bool _changed;
        private bool _hasPoint;
        private Point3d _point;
        private ExternalCadPlacementTransform _placement;
        private ExternalCadPlacementKeyboard _keyboard;
        private IntPtr _viewWindow;

        [DllImport("user32.dll", SetLastError = false)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        internal ExternalCadInsertionJig(Document document, bool single, bool hasFrame,
            Func<ExternalCadPlacementTransform, IEnumerable<DetailPreviewPrimitive>> geometry)
        {
            _document = document;
            _single = single;
            _hasFrame = hasFrame;
            _geometry = geometry;
            _unit = ExternalCadLibrary.ToUnits(UnitsValue.Millimeters, document.Database.Insunits);
            _preview = _geometry(_placement).ToList();
        }

        internal bool Pick(out Point3d point, out ExternalCadPlacementTransform placement)
        {
            if (_single)
            {
                _keyboard = new ExternalCadPlacementKeyboard(AcApp.MainWindow.Handle, ApplyPlacementKey);
                AcApp.PreTranslateMessage += ApplyPlacementInput;
            }
            try
            {
                PromptResult result;
                do { result = _document.Editor.Drag(this); }
                while (_single && result.Status == PromptStatus.Keyword && ApplyPlacementKeyword(result.StringResult));
                point = _point;
                placement = _placement;
                return result.Status == PromptStatus.OK && _hasPoint;
            }
            finally
            {
                if (_single) AcApp.PreTranslateMessage -= ApplyPlacementInput;
                _keyboard?.Dispose();
                _keyboard = null;
                _viewWindow = IntPtr.Zero;
            }
        }

        private void ApplyPlacementInput(object sender, PreTranslateMessageEventArgs args)
        {
            if (_document != AcApp.DocumentManager.MdiActiveDocument) return;
            const int move = 0x200, down = 0x204, up = 0x205, twice = 0x206;
            var message = args.Message;
            if (message.message == move && message.hwnd != IntPtr.Zero) _viewWindow = message.hwnd;
            if (message.message != down && message.message != up && message.message != twice) return;
            args.Handled = true;
            if (message.message != up) return;
            _placement = _placement.RotateClockwise();
            _changed = true;
            if (message.hwnd != IntPtr.Zero)
                PostMessage(message.hwnd, move, IntPtr.Zero, message.lParam);
        }

        private bool ApplyPlacementKeyword(string keyword)
        {
            if (!ChangePlacement(keyword)) return false;
            _preview = _geometry(_placement).ToList();
            _changed = false;
            return true;
        }

        private void ApplyPlacementKey(string command)
        {
            if (ChangePlacement(command)) _keyboard?.RefreshAtCursor(_viewWindow);
        }

        private bool ChangePlacement(string keyword)
        {
            switch (keyword)
            {
                case "Z": _placement = _placement.MirrorLeftRight(); break;
                case "S": _placement = _placement.MirrorUpDown(); break;
                case "A": _placement = _placement.CycleBase(); break;
                default: return false;
            }
            _changed = true;
            return true;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var hint = _single
                ? "\n角度 " + (((4 - _placement.Turns) % 4) * 90) + "° · 左右 " + (_placement.LeftRight ? "镜像" : "正常")
                    + " · 上下 " + (_placement.UpDown ? "镜像" : "正常") + " · 基点 " + _placement.BaseLabel
                    + "\n左键放置，右键顺时针转 90°"
                    + (_keyboard?.IsActive == true ? "，按 Z / S / A 即时调整" : "，点击命令选项调整")
                    + "，Esc 取消"
                : (_hasFrame ? "\n指定第一张图框左下角" : "\n指定整批插入基点") + "，左键放置整批，Esc 取消：";
            var options = new JigPromptPointOptions(hint)
            {
                UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.GovernedByOrthoMode
            };
            if (_single)
            {
                options.Keywords.Add("Z", "Z", "左右镜像(Z)");
                options.Keywords.Add("S", "S", "上下镜像(S)");
                options.Keywords.Add("A", "A", "切换基点(A)");
            }
            var result = prompts.AcquirePoint(options);
            if (result.Status == PromptStatus.Keyword) return SamplerStatus.OK;
            if (result.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            var point = result.Value.TransformBy(_document.Editor.CurrentUserCoordinateSystem);
            if (_hasPoint && _point.IsEqualTo(point) && !_changed) return SamplerStatus.NoChange;
            _point = point;
            _hasPoint = true;
            if (_changed) { _preview = _geometry(_placement).ToList(); _changed = false; }
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            if (draw.Geometry == null) return true;
            foreach (var part in _preview)
            {
                var rgb = part.Rgb.GetValueOrDefault();
                var color = part.Rgb.HasValue ? new EntityColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)
                    : new EntityColor(ColorMethod.ByAci, 7);
                draw.SubEntityTraits.TrueColor = color;
                if (part.Kind == DetailPreviewPrimitiveKind.Fill)
                {
                    foreach (var loop in part.FillLoops)
                    {
                        for (var index = 0; index < loop.Length; index++)
                        {
                            var start = loop[index];
                            var end = loop[(index + 1) % loop.Length];
                            if (start != end && Finite(start.X, start.Y) && Finite(end.X, end.Y))
                                draw.Geometry.WorldLine(_point + new Vector3d(start.X * _unit, start.Y * _unit, 0),
                                    _point + new Vector3d(end.X * _unit, end.Y * _unit, 0));
                        }
                    }
                    continue;
                }
                if (!Finite(part.X1, part.Y1) || !Finite(part.X2, part.Y2)) continue;
                var a = _point + new Vector3d(part.X1 * _unit, part.Y1 * _unit, 0);
                var b = _point + new Vector3d(part.X2 * _unit, part.Y2 * _unit, 0);
                if (part.Kind == DetailPreviewPrimitiveKind.Ellipse)
                {
                    var radius = Math.Abs(b.X - a.X) / 2;
                    if (radius > 1e-7) draw.Geometry.Circle(a + (b - a) / 2, radius, Vector3d.ZAxis);
                }
                else if (part.Kind == DetailPreviewPrimitiveKind.Text)
                {
                    var height = Math.Abs(b.Y - a.Y);
                    if (height > 1e-7 && !string.IsNullOrWhiteSpace(part.Text))
                        draw.Geometry.Text(a, Vector3d.ZAxis, Vector3d.XAxis, height, 1, 0, part.Text);
                }
                else if (!a.IsEqualTo(b)) draw.Geometry.WorldLine(a, b);
            }
            return true;
        }

        private static bool Finite(double x, double y) =>
            !double.IsNaN(x) && !double.IsInfinity(x) && !double.IsNaN(y) && !double.IsInfinity(y);
    }
}
