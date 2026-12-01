using System;
using System.Globalization;
using System.Linq;
using System.Text;
using WL.Stair.Core.Domain;
using WL.Stair.Core.Geometry;

namespace WL.Stair.CadShared
{
    internal static class StairEditorPreview
    {
        internal static string Build(DrawingView view, StairProjectDefinition project, string selectedComponentId, string previewFloorLabel)
        {
            if (view == null || view.Lines == null || view.Lines.Count == 0)
                return "<svg id='sectionSvg' viewBox='0 0 1 1'></svg>";

            var xs = view.Lines.SelectMany(line => new[] { line.Start.X, line.End.X })
                .Concat(view.HatchRegions.SelectMany(region => region.Boundary.Select(point => point.X)))
                .Concat(view.Dimensions.SelectMany(dimension => new[]
                {
                    dimension.FirstExtensionOrigin.X,
                    dimension.SecondExtensionOrigin.X,
                    dimension.DimensionLinePoint.X
                }))
                .Concat(view.Tables.SelectMany(table => new[]
                {
                    table.Position.X,
                    table.Position.X + table.ColumnWidths.Sum()
                }))
                .ToArray();
            var ys = view.Lines.SelectMany(line => new[] { line.Start.Y, line.End.Y })
                .Concat(view.HatchRegions.SelectMany(region => region.Boundary.Select(point => point.Y)))
                .Concat(view.Dimensions.SelectMany(dimension => new[]
                {
                    dimension.FirstExtensionOrigin.Y,
                    dimension.SecondExtensionOrigin.Y,
                    dimension.DimensionLinePoint.Y
                }))
                .Concat(view.Tables.SelectMany(table => new[]
                {
                    table.Position.Y,
                    table.Position.Y - table.RowHeight * table.Rows.Count
                }))
                .ToArray();
            var minX = xs.Min() - 350.0;
            var geometryMaxX = xs.Max();
            var drawingScale = project != null
                ? Math.Max(1, project.DrawingScale)
                : 50;
            var levelTextRight = view.Texts
                .Where(text => text != null && text.Content != null
                    && text.Content.EndsWith("F)", StringComparison.Ordinal))
                .Select(text => text.Position.X
                    + EstimatePreviewTextWidth(text.Content, text.Height))
                .DefaultIfEmpty(geometryMaxX)
                .Max();
            var floorLabelFontSize = 7.0 * drawingScale;
            var floorLabelX = Math.Max(geometryMaxX, levelTextRight) + (4.0 * drawingScale);
            var showsSectionFloorLabels = string.IsNullOrWhiteSpace(previewFloorLabel)
                && project != null
                && project.Storeys != null && project.Storeys.Count > 0;
            var maxX = showsSectionFloorLabels
                ? Math.Max(geometryMaxX + (36.0 * drawingScale),
                    floorLabelX + (12.0 * drawingScale))
                : geometryMaxX + 350.0;
            var minY = ys.Min() - 350.0;
            var maxY = ys.Max() + 350.0;
            var builder = new StringBuilder();
            builder.AppendFormat(
                CultureInfo.InvariantCulture,
                "<svg id='sectionSvg' viewBox='{0} {1} {2} {3}' preserveAspectRatio='xMidYMid meet'>",
                minX,
                -maxY,
                Math.Max(1.0, maxX - minX),
                Math.Max(1.0, maxY - minY));
            builder.Append("<defs><pattern id='sectionHatch' width='20' height='20' patternUnits='userSpaceOnUse'><path d='M-4 18L18-4M3 24L24 3' stroke='#d7b93e' stroke-width='1'/><circle cx='5' cy='5' r='1.3' fill='#d7b93e'/><circle cx='15' cy='13' r='1' fill='#d7b93e'/></pattern><pattern id='wallHatch' width='12' height='12' patternUnits='userSpaceOnUse'><path d='M-3 12L12-3M3 15L15 3' stroke='#c7d0d9' stroke-width='1'/></pattern></defs>");
            if (!string.IsNullOrWhiteSpace(previewFloorLabel))
            {
                builder.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "<text x='{0}' y='{1}' style='font-size:150px;font-weight:700;fill:#58ef70;stroke:#101820;stroke-width:3;paint-order:stroke'>{2} · 楼梯平面预览</text>",
                    minX + 70.0,
                    -maxY + 190.0,
                    Escape(previewFloorLabel));
            }
            else if (project != null && project.Storeys != null)
            {
                // A storey is the vertical interval between two floor slabs.
                // Therefore N storeys have N+1 plan levels. Put labels on the
                // actual slab elevations instead of at storey mid-heights.
                // BuildSection rebases the lowest physical floor to drawing Y=0.
                // Preview labels must use the same drawing coordinate; starting
                // again from the (possibly negative) physical elevation shifts
                // every label down by the basement depth.
                var elevation = 0.0;
                var physicalStoreys = project.Storeys.Where(item => item != null).ToArray();
                for (var storeyIndex = 0; storeyIndex < physicalStoreys.Length; storeyIndex++)
                {
                    var storey = physicalStoreys[storeyIndex];
                    var lowerFloor = project.Floors == null
                        ? null
                        : project.Floors.FirstOrDefault(item => item != null
                            && string.Equals(item.Id, storey.LowerFloorId, StringComparison.OrdinalIgnoreCase));
                    var label = storeyIndex < Math.Max(0, project.BasementStoreyCount)
                        ? (storeyIndex - project.BasementStoreyCount).ToString(
                            CultureInfo.InvariantCulture) + "层"
                        : (lowerFloor != null && !string.IsNullOrWhiteSpace(lowerFloor.PlanFloorLabel)
                            ? lowerFloor.PlanFloorLabel
                            : (!string.IsNullOrWhiteSpace(storey.PlanFloorLabel)
                                ? storey.PlanFloorLabel : storey.Name));
                    builder.AppendFormat(
                        CultureInfo.InvariantCulture,
                        "<text x='{0}' y='{1}' text-anchor='start' style='font-size:{2}px;font-weight:700;fill:#58ef70;stroke:#101820;stroke-width:6;paint-order:stroke'>{3}</text>",
                        floorLabelX,
                        -elevation,
                        floorLabelFontSize,
                        Escape(label));
                    elevation += Math.Max(0.0, storey.Height);
                }

                var finalStorey = project.Storeys.LastOrDefault(item => item != null);
                var topFloor = finalStorey == null || project.Floors == null
                    ? null
                    : project.Floors.FirstOrDefault(item => item != null
                        && string.Equals(item.Id, finalStorey.UpperFloorId, StringComparison.OrdinalIgnoreCase));
                if (topFloor != null)
                {
                    builder.AppendFormat(
                        CultureInfo.InvariantCulture,
                        "<text x='{0}' y='{1}' text-anchor='start' style='font-size:{2}px;font-weight:700;fill:#58ef70;stroke:#101820;stroke-width:6;paint-order:stroke'>{3}</text>",
                        floorLabelX,
                        -elevation,
                        floorLabelFontSize,
                        Escape(topFloor.PlanFloorLabel));
                }
            }
            foreach (var line in view.Lines)
            {
                if (line.Role == StairLineRole.HatchBoundary) continue;
                var css = line.IsHidden ? "rear" : "cut";
                if (line.Role == StairLineRole.BeamBoundary) css += " beam";
                if (line.Role == StairLineRole.WallBoundary) css += " wall";
                if (line.Role == StairLineRole.OpeningBoundary) css = "opening";
                if (line.Role == StairLineRole.DoorWindowWindowMain) css = "dw-window-main";
                if (line.Role == StairLineRole.DoorWindowDoorMain) css = "dw-door-main";
                if (line.Role == StairLineRole.DoorWindowWindowSash
                    || line.Role == StairLineRole.DoorWindowDoorSash) css = "dw-sash";
                if (line.Role == StairLineRole.DoorWindowOpeningHole) css = "dw-opening";
                if (line.Role == StairLineRole.AxisLine) css = "axis";
                if (line.Role == StairLineRole.Handrail) css = "handrail";
                if (line.Role == StairLineRole.BreakLine) css = "breakline";
                if (!string.IsNullOrEmpty(selectedComponentId)
                    && string.Equals(line.ComponentId, selectedComponentId, StringComparison.OrdinalIgnoreCase))
                {
                    css += " selected";
                }
                builder.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "<line class='{0}' data-component='{1}' x1='{2}' y1='{3}' x2='{4}' y2='{5}'/>",
                    css,
                    Escape(line.ComponentId),
                    line.Start.X,
                    -line.Start.Y,
                    line.End.X,
                    -line.End.Y);
            }
            foreach (var drawingText in view.Texts)
            {
                builder.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "<text x='{0}' y='{1}' style='font-size:{2}px'>{3}</text>",
                    drawingText.Position.X,
                    -drawingText.Position.Y,
                    Math.Max(1.0, drawingText.Height),
                    Escape(drawingText.Content));
            }
            foreach (var dimension in view.Dimensions)
            {
                if (dimension.Orientation == DrawingDimensionOrientation.Horizontal)
                {
                    var y = dimension.DimensionLinePoint.Y;
                    builder.AppendFormat(CultureInfo.InvariantCulture,
                        "<line style='stroke:#58ef70;stroke-width:2' x1='{0}' y1='{1}' x2='{0}' y2='{2}'/>",
                        dimension.FirstExtensionOrigin.X, -dimension.FirstExtensionOrigin.Y, -y);
                    builder.AppendFormat(CultureInfo.InvariantCulture,
                        "<line style='stroke:#58ef70;stroke-width:2' x1='{0}' y1='{1}' x2='{0}' y2='{2}'/>",
                        dimension.SecondExtensionOrigin.X, -dimension.SecondExtensionOrigin.Y, -y);
                    builder.AppendFormat(CultureInfo.InvariantCulture,
                        "<line style='stroke:#58ef70;stroke-width:2' x1='{0}' y1='{1}' x2='{2}' y2='{1}'/>",
                        dimension.FirstExtensionOrigin.X, -y, dimension.SecondExtensionOrigin.X);
                    builder.AppendFormat(CultureInfo.InvariantCulture,
                        "<text x='{0}' y='{1}'>{2}</text>",
                        dimension.DimensionLinePoint.X, -y - 25.0, Escape(dimension.TextOverride));
                    continue;
                }
                var x = dimension.DimensionLinePoint.X;
                builder.AppendFormat(CultureInfo.InvariantCulture,
                    "<line style='stroke:#58ef70;stroke-width:2' x1='{0}' y1='{1}' x2='{2}' y2='{3}'/>",
                    dimension.FirstExtensionOrigin.X, -dimension.FirstExtensionOrigin.Y, x, -dimension.FirstExtensionOrigin.Y);
                builder.AppendFormat(CultureInfo.InvariantCulture,
                    "<line style='stroke:#58ef70;stroke-width:2' x1='{0}' y1='{1}' x2='{2}' y2='{3}'/>",
                    dimension.SecondExtensionOrigin.X, -dimension.SecondExtensionOrigin.Y, x, -dimension.SecondExtensionOrigin.Y);
                builder.AppendFormat(CultureInfo.InvariantCulture,
                    "<line style='stroke:#58ef70;stroke-width:2' x1='{0}' y1='{1}' x2='{0}' y2='{2}'/>",
                    x, -dimension.FirstExtensionOrigin.Y, -dimension.SecondExtensionOrigin.Y);
                builder.AppendFormat(CultureInfo.InvariantCulture,
                    "<text transform='translate({0} {1}) rotate(-90)'>{2}</text>",
                    x - 25.0, -dimension.DimensionLinePoint.Y, Escape(dimension.TextOverride));
            }
            foreach (var table in view.Tables)
            {
                var x = table.Position.X;
                var top = table.Position.Y;
                var width = table.ColumnWidths.Sum();
                var height = table.RowHeight * table.Rows.Count;
                builder.AppendFormat(CultureInfo.InvariantCulture,
                    "<rect x='{0}' y='{1}' width='{2}' height='{3}' fill='none' stroke='#f4e74f' stroke-width='2'/>",
                    x, -top, width, height);
                var columnX = x;
                for (var column = 0; column < table.ColumnWidths.Count - 1; column++)
                {
                    columnX += table.ColumnWidths[column];
                    builder.AppendFormat(CultureInfo.InvariantCulture,
                        "<line style='stroke:#f4e74f;stroke-width:2' x1='{0}' y1='{1}' x2='{0}' y2='{2}'/>",
                        columnX, -top, -top + height);
                }
                for (var row = 1; row < table.Rows.Count; row++)
                {
                    var y = -top + row * table.RowHeight;
                    builder.AppendFormat(CultureInfo.InvariantCulture,
                        "<line style='stroke:#f4e74f;stroke-width:2' x1='{0}' y1='{1}' x2='{2}' y2='{1}'/>",
                        x, y, x + width);
                }
                for (var row = 0; row < table.Rows.Count; row++)
                {
                    columnX = x;
                    for (var column = 0; column < table.ColumnWidths.Count; column++)
                    {
                        var content = column < table.Rows[row].Count ? table.Rows[row][column] : string.Empty;
                        builder.AppendFormat(CultureInfo.InvariantCulture,
                            "<text x='{0}' y='{1}' style='font-size:{2}px'>{3}</text>",
                            columnX + table.ColumnWidths[column] / 2.0,
                            -top + (row + 0.68) * table.RowHeight,
                            2.5 * view.Scale,
                            Escape(content));
                        columnX += table.ColumnWidths[column];
                    }
                }
            }
            AppendDragHandle(builder, view, project, selectedComponentId);
            builder.Append("</svg>");
            return builder.ToString();
        }

        private static void AppendDragHandle(StringBuilder builder, DrawingView view, StairProjectDefinition project, string componentId)
        {
            if (string.IsNullOrWhiteSpace(componentId)) return;
            if (string.Equals(componentId, "WALL", StringComparison.OrdinalIgnoreCase)
                || componentId.StartsWith("WALL-", StringComparison.OrdinalIgnoreCase)) return;
            var componentLines = view.Lines
                .Where(line => string.Equals(line.ComponentId, componentId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (componentLines.Length == 0) return;

            var points = componentLines.SelectMany(line => new[] { line.Start, line.End }).ToArray();
            var mode = "depth";
            var axis = "x";
            var x = points.Max(point => point.X);
            var y = points.Max(point => point.Y);

            var flight = project.Storeys
                .SelectMany(storey => storey.Flights)
                .FirstOrDefault(item => string.Equals(item.Id, componentId, StringComparison.OrdinalIgnoreCase));
            if (flight != null)
            {
                mode = "flightTread";
                x = points.OrderByDescending(point => point.Y).ThenByDescending(point => point.X).First().X;
                y = points.Max(point => point.Y);
            }
            else
            {
                var floor = project.Floors.FirstOrDefault(item =>
                    string.Equals(item.Id, componentId, StringComparison.OrdinalIgnoreCase));
                if (floor != null)
                {
                    mode = "floorDepth";
                    x = floor.ProjectionDirection < 0 ? points.Min(point => point.X) : points.Max(point => point.X);
                    y = points.Max(point => point.Y);
                }
                else
                {
                    var landing = project.Storeys.SelectMany(storey => storey.Landings).FirstOrDefault(item =>
                        string.Equals(item.Id, componentId, StringComparison.OrdinalIgnoreCase));
                    if (landing != null)
                    {
                        mode = "landingDepth";
                        x = landing.ProjectionDirection < 0 ? points.Min(point => point.X) : points.Max(point => point.X);
                        y = points.Max(point => point.Y);
                    }
                    else
                    {
                        mode = "beamDepth";
                        axis = "y";
                        x = points.Average(point => point.X);
                        y = points.Min(point => point.Y);
                    }
                }
            }

            builder.AppendFormat(
                CultureInfo.InvariantCulture,
                "<circle class='drag-handle' data-component='{0}' data-mode='{1}' data-axis='{2}' cx='{3}' cy='{4}' r='45'/>",
                Escape(componentId),
                mode,
                axis,
                x,
                -y);
        }

        internal static string Escape(string value)
        {
            return (value ?? string.Empty)
                .Replace("&", "&amp;")
                .Replace("'", "&#39;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;");
        }

        private static double EstimatePreviewTextWidth(string value, double height)
        {
            var textHeight = Math.Max(1.0, height);
            return (value ?? string.Empty).Sum(character =>
                char.IsWhiteSpace(character)
                    ? textHeight * 0.35
                    : character <= 0x7f
                        ? textHeight * 0.62
                        : textHeight);
        }

    }
}
