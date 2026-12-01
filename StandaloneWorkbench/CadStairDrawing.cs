using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using WL.Stair.Core.Calculation;
using WL.Stair.Core.Domain;
using WL.Stair.Core.Geometry;
using StairDrawingLine = WL.Stair.Core.Geometry.DrawingLine;

namespace Wanluo.StandaloneWorkbench
{
    internal sealed class CadStairDrawing
    {
        private readonly StairProjectGeometryBuilder _builder = new StairProjectGeometryBuilder();
        internal readonly StairProjectDefinition Project;
        internal readonly DrawingView Section;
        internal readonly IReadOnlyList<StairPlan> Plans;

        internal CadStairDrawing(StairProjectDefinition project, StairProjectCalculationResult calculation)
        {
            Project = project;
            Section = _builder.BuildSection(project, calculation);
            var plans = Enumerable.Range(0, project.Storeys.Count).Select(index =>
            {
                var storey = project.Storeys[index];
                var floor = project.Floors.FirstOrDefault(item => item.Id == storey.LowerFloorId);
                var label = string.IsNullOrWhiteSpace(floor?.PlanFloorLabel) ? storey.Name : floor.PlanFloorLabel;
                return new StairPlan(floor?.Id, label, BuildPlan(project, calculation, index, label));
            }).ToList();
            var last = project.Storeys.Count - 1;
            var roof = project.Floors.FirstOrDefault(item => item.Id == project.Storeys[last].UpperFloorId);
            if (roof != null && plans.All(plan => plan.FloorId != roof.Id))
            {
                var label = string.IsNullOrWhiteSpace(roof.PlanFloorLabel) ? "顶层" : roof.PlanFloorLabel;
                plans.Add(new StairPlan(roof.Id, label, BuildPlan(project, calculation, last, label)));
            }
            Plans = plans;
        }

        private DrawingView BuildPlan(StairProjectDefinition project, StairProjectCalculationResult calculation, int index, string label)
        {
            // The shared parameter plan lays out each flight and platform in stair order.
            var plan = _builder.BuildPlan(project, calculation, index);
            var lines = plan.Lines.ToList();
            var dimensions = new List<DrawingDimension>();
            foreach (var flight in project.Storeys[index].Flights)
            {
                var points = plan.Lines.Where(line => line.ComponentId == flight.Id).Select(line => line.Start).ToArray();
                if (points.Length == 0) continue;
                var left = points.Min(point => point.X);
                var right = points.Max(point => point.X);
                var top = points.Max(point => point.Y);
                for (var tread = 1; tread < flight.RiserCount - 1; tread++)
                {
                    var x = left + tread * flight.TreadDepth;
                    lines.Add(new StairDrawingLine(new Point2D(x, 0), new Point2D(x, top), StairLineRole.Tread, false, flight.Id));
                }
                dimensions.Add(new DrawingDimension(new Point2D(left, top), new Point2D(right, top),
                    new Point2D((left + right) / 2, top + 5 * project.DrawingScale), (right - left).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    flight.Id, DrawingDimensionOrientation.Horizontal));
            }
            var title = new DrawingTitle(new Point2D(lines.Max(line => Math.Max(line.Start.X, line.End.X)) / 2,
                -10 * project.DrawingScale), label + "楼梯平面示意", project.DrawingScale, 32 * project.DrawingScale);
            return new DrawingView(plan.Name, lines, plan.Texts, dimensions, plan.Tables, project.DrawingScale, title: title);
        }

        internal IReadOnlyList<StairViewPlacement> Arrange(bool combined)
        {
            var result = new List<StairViewPlacement>();
            var gap = 20 * Project.DrawingScale;
            double columnRight = 0, top = 0;
            if (combined)
                foreach (var plan in Plans)
                {
                    var bounds = Bounds(plan.View);
                    result.Add(new StairViewPlacement(plan.View, -bounds.X, top - bounds.Top));
                    top -= bounds.Height + gap;
                    columnRight = Math.Max(columnRight, bounds.Width);
                }
            var section = Bounds(Section);
            result.Add(new StairViewPlacement(Section, (combined ? columnRight + gap : 0) - section.X, -section.Top));
            var bottom = result.Min(item => Bounds(item.View).Y + item.Y);
            return result.Select(item => item with { Y = item.Y - bottom }).ToArray();
        }

        internal static StairBounds Bounds(DrawingView view)
        {
            var points = view.Lines.SelectMany(line => new[] { line.Start, line.End })
                .Concat(view.HatchRegions.SelectMany(region => region.Boundary))
                .Concat(view.Dimensions.SelectMany(dim => new[] { dim.FirstExtensionOrigin, dim.SecondExtensionOrigin,
                    new Point2D(dim.DimensionLinePoint.X - view.Scale * 4, dim.DimensionLinePoint.Y - view.Scale * 4),
                    new Point2D(dim.DimensionLinePoint.X + view.Scale * 4, dim.DimensionLinePoint.Y + view.Scale * 4) }))
                .Concat(view.Texts.SelectMany(text => new[] { new Point2D(text.Position.X - text.Height * text.Content.Length / 2, text.Position.Y),
                    new Point2D(text.Position.X + text.Height * text.Content.Length / 2, text.Position.Y + text.Height) }))
                .Concat(view.Tables.SelectMany(table => new[] { table.Position,
                    new Point2D(table.Position.X + table.ColumnWidths.Sum(), table.Position.Y - table.RowHeight * table.Rows.Count) }))
                .Concat(view.Leaders.SelectMany(leader => leader.Vertices)).ToList();
            if (view.Title is { } title)
            {
                var half = Math.Max(title.TargetWidth / 2, title.Text.Length * title.Scale * 1.75);
                points.Add(new Point2D(title.Position.X - half, title.Position.Y - title.Scale * 2));
                points.Add(new Point2D(title.Position.X + half, title.Position.Y + title.Scale * 4));
            }
            return new StairBounds(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
        }
    }

    internal sealed record StairPlan(string FloorId, string Label, DrawingView View);
    internal sealed record StairViewPlacement(DrawingView View, double X, double Y);
    internal readonly record struct StairBounds(double X, double Y, double Right, double Top)
    {
        internal double Width => Right - X;
        internal double Height => Top - Y;
    }

    internal sealed class CadStairPrimitives
    {
        private enum Kind { Line, Path, Text, Dimension, Hatch, Outline }
        private enum Role { General, Tread, Section, Hidden, Wall, Handrail, Text, Measure, Fill, Break, Axis }

        internal readonly List<CadStairPrimitive> Items = new List<CadStairPrimitive>();
        internal readonly List<CadCorrectionVertex> Points = new List<CadCorrectionVertex>();
        internal readonly List<byte> Strings = new List<byte> { 0 };

        internal CadStairPrimitives(IEnumerable<StairViewPlacement> views)
        {
            foreach (var position in views) Append(position);
        }

        private void Append(StairViewPlacement position)
        {
            var view = position.View;
            var width = view.Scale * .4;
            foreach (var region in view.HatchRegions)
            {
                if (view.ShowFill) Add(Kind.Hatch, Role.Fill, region.Boundary, region.PatternScale, text: region.PatternName);
                if (!view.ShowBold || !region.Bold || region.ComponentId == "BASE-WALL") continue;
                if (region.IsWall)
                {
                    var left = region.Boundary.Min(point => point.X);
                    var right = region.Boundary.Max(point => point.X);
                    var bottom = region.Boundary.Min(point => point.Y);
                    var top = region.Boundary.Max(point => point.Y);
                    foreach (var x in new[] { left + width / 2, right - width / 2 })
                        Add(Kind.Path, Role.Wall, new[] { new Point2D(x, bottom), new Point2D(x, top) }, width);
                }
                else Add(Kind.Outline, Role.Section, region.Boundary.Concat(region.OpenEdges.SelectMany(line => new[] { line.Start, line.End })),
                    width, option: region.Boundary.Count);
            }
            var baseLines = view.Lines.Where(line => line.ComponentId == "BASE-WALL-VISIBLE").ToArray();
            var baseTop = baseLines.Select(line => line.Start.Y).DefaultIfEmpty(0).Max();
            foreach (var line in view.Lines.Where(line => line.Role is not StairLineRole.HatchBoundary and not StairLineRole.BreakLine))
            {
                var role = Layer(line);
                Add(Kind.Line, role, new[] { line.Start, line.End }, option: line.IsHidden ? 1 : 0);
                if (!view.ShowBold) continue;
                var direction = line.Role switch
                {
                    StairLineRole.WallOpeningLowerEdge => -1,
                    StairLineRole.WallOpeningUpperEdge => 1,
                    _ when line.ComponentId == "BASE-WALL-VISIBLE" => line.Start.Y >= baseTop - .001 ? -1 : 1,
                    _ => 0
                };
                if (direction != 0)
                    Add(Kind.Path, role, new[] { new Point2D(line.Start.X, line.Start.Y + direction * width / 2),
                        new Point2D(line.End.X, line.End.Y + direction * width / 2) }, width);
            }
            foreach (var group in view.Lines.Where(line => line.Role == StairLineRole.BreakLine).GroupBy(line => line.ComponentId))
            {
                var run = new List<Point2D>();
                foreach (var line in group)
                {
                    if (run.Count > 0 && !run[^1].Equals(line.Start)) { Add(Kind.Path, Role.Break, run); run.Clear(); }
                    if (run.Count == 0) run.Add(line.Start);
                    run.Add(line.End);
                }
                if (run.Count > 1) Add(Kind.Path, Role.Break, run);
            }
            foreach (var text in view.Texts) Text(text.Position, text.Content, text.Height);
            foreach (var dimension in view.Dimensions)
                Add(Kind.Dimension, Role.Measure, new[] { dimension.FirstExtensionOrigin, dimension.SecondExtensionOrigin, dimension.DimensionLinePoint },
                    view.Scale, dimension.Orientation == DrawingDimensionOrientation.Horizontal ? 0 : Math.PI / 2, text: dimension.TextOverride);
            foreach (var leader in view.Leaders)
            {
                Add(Kind.Path, Role.Text, leader.Vertices);
                Text(leader.Vertices[^1], leader.Text, leader.TextHeight, 2);
            }
            if (view.Title is { } title)
            {
                Text(title.Position, title.Text + "  1:" + title.Scale, title.Scale * 3.5);
                var half = Math.Max(title.TargetWidth / 2, title.Text.Length * title.Scale * 1.75);
                var y = title.Position.Y - .9 * title.Scale;
                Add(Kind.Path, Role.Text, new[] { new Point2D(title.Position.X - half, y), new Point2D(title.Position.X + half, y) }, title.Scale * .5);
            }
            foreach (var table in view.Tables)
            {
                var x = table.Position.X;
                var y = table.Position.Y;
                var columns = table.ColumnWidths;
                var total = columns.Sum();
                var bottom = y - table.Rows.Count * table.RowHeight;
                for (var row = 0; row <= table.Rows.Count; row++)
                    Add(Kind.Line, Role.Text, new[] { new Point2D(x, y - row * table.RowHeight), new Point2D(x + total, y - row * table.RowHeight) });
                Add(Kind.Line, Role.Text, new[] { new Point2D(x, y), new Point2D(x, bottom) });
                for (var col = 0; col < columns.Count; col++)
                {
                    for (var row = 0; row < table.Rows.Count; row++)
                        if (col < table.Rows[row].Count)
                            Text(new Point2D(x + columns[col] / 2, y - (row + .65) * table.RowHeight), table.Rows[row][col], 2.5 * view.Scale);
                    x += columns[col];
                    Add(Kind.Line, Role.Text, new[] { new Point2D(x, y), new Point2D(x, bottom) });
                }
            }

            void Text(Point2D point, string value, double height, int align = 1) =>
                Add(Kind.Text, Role.Text, new[] { point }, height, option: align, text: value);

            void Add(Kind kind, Role role, IEnumerable<Point2D> coordinates, double size = 0, double angle = 0, int option = 0, string text = null)
            {
                var first = Points.Count;
                Points.AddRange(coordinates.Select(point => new CadCorrectionVertex { X = point.X + position.X, Y = point.Y + position.Y }));
                var offset = 0;
                if (!string.IsNullOrEmpty(text))
                {
                    offset = Strings.Count;
                    Strings.AddRange(Encoding.UTF8.GetBytes(text.Replace('\0', ' ')));
                    Strings.Add(0);
                }
                Items.Add(new CadStairPrimitive { Kind = (int)kind, Role = (int)role, Start = first, Count = Points.Count - first,
                    Size = size, Angle = angle, Option = option, Text = offset });
            }
        }

        private static Role Layer(StairDrawingLine line) => line.Role switch
        {
            StairLineRole.AxisLine => Role.Axis,
            StairLineRole.Tread => Role.Tread,
            StairLineRole.WallBoundary or StairLineRole.WallOpeningLowerEdge or StairLineRole.WallOpeningUpperEdge => Role.Wall,
            StairLineRole.Handrail => Role.Handrail,
            _ when line.IsHidden => Role.Hidden,
            StairLineRole.CutBoundary or StairLineRole.CutFlightProfile or StairLineRole.StructuralEdge or StairLineRole.SectionProfile or StairLineRole.BeamBoundary => Role.Section,
            _ => Role.General
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CadStairPrimitive
    {
        public int Kind, Start, Count, Role, Option, Text;
        public double Size, Angle;
    }

    internal static partial class CadNative
    {
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int wl_stair_place(IntPtr session, ulong document, int layout, ulong viewport,
            [In] CadStairPrimitive[] items, int count, [In] CadCorrectionVertex[] points, int pointCount,
            [In] byte[] strings, int byteCount, [MarshalAs(UnmanagedType.LPUTF8Str)] string patternFolder);
    }
}
