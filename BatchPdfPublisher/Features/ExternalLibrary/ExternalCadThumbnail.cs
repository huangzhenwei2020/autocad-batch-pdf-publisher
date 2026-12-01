using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.Services
{
    internal sealed class ExternalCadThumbnail
    {
        private const int HatchLineLimit = 120;
        private const int BrowseTextLimit = 64;
        private const int BrowseNativeTextLimit = 12;
        private readonly bool _compact;
        private readonly bool _browse;
        private readonly double _unitsPerPixel;
        private int _nativeTextsRead;
        private readonly Transaction _transaction;
        private readonly Dictionary<ObjectId, LayerTableRecord> _layers = new Dictionary<ObjectId, LayerTableRecord>();
        private readonly List<DetailPreviewPrimitive> _fills = new List<DetailPreviewPrimitive>();
        private readonly List<DetailPreviewPrimitive> _lines = new List<DetailPreviewPrimitive>();
        private readonly List<DetailPreviewPrimitive> _labels = new List<DetailPreviewPrimitive>();
        private readonly List<DetailPreviewPrimitive> _tinyLabels = new List<DetailPreviewPrimitive>();

        private ExternalCadThumbnail(Transaction transaction, bool compact, bool browse = false, double unitsPerPixel = 0)
        {
            _transaction = transaction;
            _compact = compact;
            _browse = browse;
            _unitsPerPixel = unitsPerPixel;
        }

        internal static List<DetailPreviewPrimitive> Capture(IEnumerable<ObjectId> ids, Transaction transaction, bool frame = false, bool compact = false)
            => new ExternalCadThumbnail(transaction, compact).ReadAll(ids, frame);

        internal static List<DetailPreviewPrimitive> CaptureBrowse(IEnumerable<ObjectId> ids, Transaction transaction,
            Point3d minimum, Point3d maximum)
        {
            var units = FitUnitsPerPixel(minimum, maximum);
            if (units <= 0)
            {
                // Some collected DWGs have not saved updated model-space extents. Estimate the fit
                // from positions and curves, without measuring every font or expanding block contents.
                Extents3d? extents = null;
                void Include(Point3d point)
                {
                    if (double.IsNaN(point.X) || double.IsInfinity(point.X) ||
                        double.IsNaN(point.Y) || double.IsInfinity(point.Y)) return;
                    var bounds = extents ?? new Extents3d(point, point);
                    bounds.AddPoint(point);
                    extents = bounds;
                }
                foreach (var id in ids)
                {
                    try
                    {
                        if (!(transaction.GetObject(id, OpenMode.ForRead) is Entity entity) || !entity.Visible) continue;
                        if (entity is DBText text) Include(text.Position);
                        else if (entity is MText mtext) Include(mtext.Location);
                        else if (entity is BlockReference block) Include(block.Position);
                        else if (entity is Curve curve && !(curve is Xline) && !(curve is Ray))
                        {
                            var bounds = curve.GeometricExtents;
                            Include(bounds.MinPoint);
                            Include(bounds.MaxPoint);
                        }
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { }
                }
                if (extents.HasValue) units = FitUnitsPerPixel(extents.Value.MinPoint, extents.Value.MaxPoint);
            }
            return new ExternalCadThumbnail(transaction, compact: true, browse: true, unitsPerPixel: units).ReadAll(ids, false);
        }

        private static double FitUnitsPerPixel(Point3d min, Point3d max)
        {
            var width = max.X - min.X;
            var height = max.Y - min.Y;
            if (!(width >= 0) || !(height >= 0) || double.IsInfinity(width) || double.IsInfinity(height)) return 0;
            return Math.Max(width / 536, height / 324);
        }

        private List<DetailPreviewPrimitive> ReadAll(IEnumerable<ObjectId> ids, bool frame)
        {
            foreach (var id in ids)
                Read(id, Matrix3d.Identity, ObjectId.Null, null, 0, 0, frame);
            if (_fills.Count == 0 && _lines.Count == 0 && _labels.Count == 0) _lines.AddRange(_tinyLabels);
            _fills.AddRange(_lines);
            _fills.AddRange(_labels);
            return _fills;
        }

        private void Read(ObjectId id, Matrix3d transform, ObjectId blockLayer, int? blockColor, int blockDepth, int explodeDepth, bool frame = false)
        {
            try { Read(_transaction.GetObject(id, OpenMode.ForRead) as Entity, transform, blockLayer, blockColor, blockDepth, explodeDepth, frame); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { }
        }

        private void Read(Entity entity, Matrix3d transform, ObjectId blockLayer, int? blockColor, int blockDepth, int explodeDepth, bool frame = false)
        {
            if (entity == null || blockDepth > 32 || !entity.Visible) return;
            if (entity is AttributeReference attribute && attribute.Invisible) return;
            if (entity is AttributeDefinition definition && (definition.Invisible || (!frame && !definition.Constant))) return;
            var layer = entity.LayerId;
            if (!blockLayer.IsNull && (layer.IsNull || entity.Layer == "0")) layer = blockLayer;
            if (!layer.IsNull && !_layers.TryGetValue(layer, out _))
                _layers[layer] = _transaction.GetObject(layer, OpenMode.ForRead) as LayerTableRecord;
            _layers.TryGetValue(layer, out var record);
            if (record != null && (record.IsOff || record.IsFrozen)) return;
            var ownColor = entity.EntityColor;
            var rgb = ownColor.IsByBlock ? blockColor
                : ownColor.IsByLayer && record != null ? Rgb(record.EntityColor)
                : Rgb(ownColor);

            if (entity is BlockReference block)
            {
                var content = (BlockTableRecord)_transaction.GetObject(block.BlockTableRecord, OpenMode.ForRead);
                var nested = transform * block.BlockTransform;
                foreach (ObjectId child in content) Read(child, nested, layer, rgb, blockDepth + 1, explodeDepth);
                foreach (ObjectId id in block.AttributeCollection) Read(id, transform, layer, rgb, blockDepth + 1, explodeDepth);
            }
            else if (entity is Hatch hatch) ReadHatch(hatch, transform, rgb);
            else if (entity is Solid solid)
                AddFill(new[] { new[] { 0, 1, 3, 2 }.Select(i => XY(solid.GetPointAt((short)i), transform)).ToArray() }, rgb, 1);
            else if (entity is DBText text)
            {
                if (_browse && SkipText(text.Height, text.Position, transform)) return;
                var value = text.TextString;
                if (frame && text is AttributeDefinition tag && (string.IsNullOrWhiteSpace(value) || value.StartsWith("<", StringComparison.Ordinal)))
                    value = tag.Tag;
                AddText(text.GeometricExtents, value, transform, rgb);
            }
            else if (entity is MText mtext)
            {
                if (_browse && SkipText(mtext.TextHeight, mtext.Location, transform)) return;
                AddText(mtext.GeometricExtents, mtext.Text, transform, rgb);
            }
            else if (entity is Line line) AddLine(_lines, line.StartPoint, line.EndPoint, transform, rgb);
            else if (entity is Curve curve && !(curve is Xline) && !(curve is Ray))
                AddPath(CurvePoints(curve).Select(point => XY(point, transform)), _lines, rgb);
            else if (explodeDepth < 4)
            {
                if (_browse && IsNativeText(entity) && _nativeTextsRead++ >= BrowseNativeTextLimit) return;
                using (var children = new DBObjectCollection())
                {
                    try
                    {
                        entity.Explode(children);
                        foreach (DBObject item in children)
                        {
                            try { Read(item as Entity, transform, layer, rgb, blockDepth, explodeDepth + 1); }
                            catch (Autodesk.AutoCAD.Runtime.Exception) { }
                        }
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { }
                    finally { foreach (DBObject item in children) item.Dispose(); }
                }
            }
        }

        private static bool IsNativeText(Entity entity)
        {
            var name = entity is ProxyEntity proxy ? proxy.OriginalDxfName : entity.GetRXClass()?.DxfName;
            return string.Equals(name, "TCH_TEXT", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase);
        }

        private bool SkipText(double height, Point3d position, Matrix3d transform)
        {
            if (_labels.Count >= BrowseTextLimit) return true;
            var scale = Math.Max(Vector3d.XAxis.TransformBy(transform).Length, Vector3d.YAxis.TransformBy(transform).Length);
            if (height * scale >= 5 * _unitsPerPixel) return false;
            // Text-only files still show a few strokes at the actual label positions.
            if (_tinyLabels.Count < BrowseTextLimit && height > 0 && _lines.Count == 0 && _fills.Count == 0)
            {
                var start = XY(position, transform);
                var end = XY(position + new Vector3d(height * 8, 0, 0), transform);
                _tinyLabels.Add(Shape(DetailPreviewPrimitiveKind.Line, start, end, 0x435B6C));
            }
            return true;
        }

        private static int? Rgb(EntityColor color)
        {
            if (color.IsByColor) return (color.Red << 16) | (color.Green << 8) | color.Blue;
            if (color.IsByAci && color.ColorIndex > 0 && color.ColorIndex <= 255 && color.ColorIndex != 7)
                return EntityColor.LookUpRgb((byte)color.ColorIndex) & 0xFFFFFF;
            return null;
        }

        private void ReadHatch(Hatch hatch, Matrix3d transform, int? rgb)
        {
            var ocs = transform * Matrix3d.PlaneToWorld(hatch.Normal);
            Point2d Project(Point2d p) => XY(new Point3d(p.X, p.Y, hatch.Elevation), ocs);
            var loops = new List<Point2d[]>();
            for (var index = 0; index < hatch.NumberOfLoops; index++)
            {
                var loop = hatch.GetLoopAt(index);
                Point2d[] boundary;
                if (loop.IsPolyline)
                {
                    using (var polyline = new Polyline())
                    {
                        foreach (BulgeVertex vertex in loop.Polyline)
                            polyline.AddVertexAt(polyline.NumberOfVertices, vertex.Vertex, vertex.Bulge, 0, 0);
                        if (polyline.NumberOfVertices < 2) continue;
                        polyline.Closed = true;
                        boundary = CurvePoints(polyline).Select(p => Project(new Point2d(p.X, p.Y))).ToArray();
                    }
                }
                else
                {
                    boundary = loop.Curves.Cast<Curve2d>().SelectMany(curve =>
                        curve.GetSamplePoints(curve is LineSegment2d ? 2 : _compact ? 10 : 24)).Select(Project).ToArray();
                }
                if (boundary.Length >= 3) loops.Add(boundary);
            }
            if (hatch.IsSolidFill)
            {
                AddFill(loops.ToArray(), rgb, 1);
                return;
            }
            if (hatch.NumberOfHatchLines > (_compact ? 15 : HatchLineLimit))
            {
                AddFill(loops.ToArray(), rgb, .3);
                foreach (var loop in loops) AddPath(loop.Concat(loop.Take(1)), _lines, rgb);
                return;
            }

            // Keep light hatch patterns. Store them separately so they never consume the outline or text budget.
            var start = _fills.Count;
            using (var parts = new DBObjectCollection())
            {
                try
                {
                    hatch.Explode(parts);
                    foreach (var line in parts.Cast<DBObject>().OfType<Line>())
                        AddLine(_fills, line.StartPoint, line.EndPoint, transform, rgb);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
                finally { foreach (DBObject item in parts) item.Dispose(); }
            }
            if (_fills.Count == start) AddFill(loops.ToArray(), rgb, .3);
        }

        private IEnumerable<Point3d> CurvePoints(Curve curve)
        {
            yield return curve.StartPoint;
            if (curve is Polyline polyline)
            {
                var count = polyline.NumberOfVertices - (polyline.Closed ? 0 : 1);
                for (var segment = 0; segment < count; segment++)
                {
                    var bulge = Math.Abs(polyline.GetBulgeAt(segment));
                    var steps = Math.Max(1, (int)Math.Ceiling(4 * Math.Atan(bulge) * 12));
                    if (_compact) steps = Math.Min(steps, 12);
                    for (var step = 1; step <= steps; step++)
                        yield return polyline.GetPointAtParameter(segment + (double)step / steps);
                }
            }
            else
            {
                var steps = _compact ? (curve is Circle || curve is Ellipse ? 20 : 12) : 48;
                var start = curve.StartParam;
                var span = curve.EndParam - start;
                for (var step = 1; step < steps; step++)
                    yield return curve.GetPointAtParameter(start + span * step / steps);
                yield return curve.EndPoint;
            }
        }

        private static Point2d XY(Point3d point, Matrix3d transform)
        {
            var p = point.TransformBy(transform);
            return new Point2d(p.X, p.Y);
        }

        private void AddPath(IEnumerable<Point2d> points, List<DetailPreviewPrimitive> parts, int? rgb)
        {
            Point2d? previous = null, last = null;
            var minimum = Math.Max(1e-9, _unitsPerPixel * .55);
            foreach (var point in points)
            {
                last = point;
                if (previous.HasValue)
                {
                    if (previous.Value.GetDistanceTo(point) > minimum)
                        parts.Add(Shape(DetailPreviewPrimitiveKind.Line, previous.Value, point, rgb));
                    else if (_browse) continue;
                }
                previous = point;
            }
            if (previous.HasValue && last.HasValue && previous.Value.GetDistanceTo(last.Value) > 1e-9)
                parts.Add(Shape(DetailPreviewPrimitiveKind.Line, previous.Value, last.Value, rgb));
        }

        private static void AddLine(List<DetailPreviewPrimitive> parts, Point3d a, Point3d b, Matrix3d matrix, int? rgb)
        {
            var start = XY(a, matrix);
            var end = XY(b, matrix);
            if (start.GetDistanceTo(end) > 1e-9)
                parts.Add(Shape(DetailPreviewPrimitiveKind.Line, start, end, rgb));
        }

        private void AddFill(Point2d[][] loops, int? rgb, double opacity)
        {
            if (loops.Length == 0) return;
            var points = loops.SelectMany(loop => loop).ToList();
            var fill = Shape(DetailPreviewPrimitiveKind.Fill,
                new Point2d(points.Min(p => p.X), points.Min(p => p.Y)),
                new Point2d(points.Max(p => p.X), points.Max(p => p.Y)), rgb);
            fill.FillLoops = loops;
            fill.FillOpacity = opacity;
            _fills.Add(fill);
        }

        private void AddText(Extents3d bounds, string text, Matrix3d matrix, int? rgb)
        {
            if (_browse && text?.Length > 120) text = text.Substring(0, 120) + "…";
            text = ExternalCadLibrary.DecodeCadTextSymbols(text);
            if (string.IsNullOrWhiteSpace(text)) return;
            bounds.TransformBy(matrix);
            var part = Shape(DetailPreviewPrimitiveKind.Text, XY(bounds.MinPoint, Matrix3d.Identity),
                XY(bounds.MaxPoint, Matrix3d.Identity), rgb);
            part.Text = text;
            _labels.Add(part);
        }

        private static DetailPreviewPrimitive Shape(DetailPreviewPrimitiveKind kind, Point2d a, Point2d b, int? rgb)
        {
            var part = ExternalCadSheet.Shape(kind, a.X, a.Y, b.X, b.Y);
            part.Rgb = rgb;
            return part;
        }
    }
}
