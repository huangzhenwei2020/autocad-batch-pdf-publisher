using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowElevationPreviewControl : FrameworkElement
    {
        private static readonly Brush Surface = DoorWindowDivisionCanvas.Brush("#101E2B");
        private static readonly Brush Rescue = DoorWindowDivisionCanvas.Brush("#FF856C");
        private static readonly Pen RescuePen = new Pen(Rescue, 1.5);
        private static readonly Pen Dim = new Pen(DoorWindowWpfUi.Muted, .8);
        private DoorWindowElevationGeometry _geometry;
        private DoorWindowScheduleItem _item;
        private string _error;

        internal DoorWindowElevationPreviewControl() { ClipToBounds = true; }

        internal void ShowItem(DoorWindowScheduleItem item)
        {
            _item = item;
            _geometry = null;
            _error = null;
            if (item != null)
            {
                try { _geometry = DoorWindowElevationGeometryBuilder.Build(item); }
                catch (InvalidOperationException ex) { _error = ex.Message; }
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(Surface, null, new Rect(RenderSize));
            if (ActualWidth < 50 || ActualHeight < 90) return;
            var center = ActualWidth / 2;
            if (_geometry == null)
            {
                Label(context, _error ?? "选择门窗查看立面", center, ActualHeight / 2, DoorWindowWpfUi.Muted, 13);
                return;
            }
            var g = _geometry;
            var span = Math.Max(1, g.HoleWidth + g.BayLeftExtent + g.BayRightExtent);
            var scale = Math.Min((ActualWidth - 60) / span, (ActualHeight - 52) / Math.Max(1, g.HoleHeight));
            if (scale <= 0 || double.IsInfinity(scale) || double.IsNaN(scale)) return;
            var x0 = (ActualWidth - span * scale) / 2 + g.BayLeftExtent * scale;
            var y0 = (ActualHeight - 24 + g.HoleHeight * scale) / 2;
            Point At(double x, double y) => new Point(x0 + x * scale, y0 - y * scale);
            DoorWindowDivisionCanvas.DrawLines(context, g, At);
            var left = At(0, 0);
            var corner = At(g.HoleWidth, g.HoleHeight);
            context.DrawLine(Dim, new Point(left.X, left.Y + 12), new Point(corner.X, left.Y + 12));
            foreach (var x in new[] { left.X, corner.X })
                context.DrawLine(Dim, new Point(x, left.Y + 6), new Point(x, left.Y + 16));
            Label(context, _item.Width.ToString("0.##"), (left.X + corner.X) / 2, left.Y + 23, DoorWindowWpfUi.Muted, 11);
            var dimensionX = Math.Max(15, At(-g.BayLeftExtent, 0).X - 12);
            context.DrawLine(Dim, new Point(dimensionX, left.Y), new Point(dimensionX, corner.Y));
            foreach (var y in new[] { left.Y, corner.Y })
                context.DrawLine(Dim, new Point(dimensionX - 4, y), new Point(left.X - 4, y));
            var middle = (left.Y + corner.Y) / 2;
            context.PushTransform(new RotateTransform(-90, dimensionX - 8, middle));
            Label(context, _item.Height.ToString("0.##"), dimensionX - 8, middle, DoorWindowWpfUi.Muted, 11);
            context.Pop();
            foreach (var cell in g.Cells)
            {
                if (!cell.IsDoor) continue;
                var door = At((cell.Left + cell.Right) / 2, (cell.Bottom + cell.Top) / 2);
                Label(context, "门", door.X, door.Y, DoorWindowWpfUi.Muted, 12);
            }
            if (_item.GenerateFireRescueElevation)
            {
                var marker = At(g.HoleWidth / 2, g.HoleHeight / 2);
                context.DrawRectangle(null, RescuePen, new Rect(marker.X - 8, marker.Y - 8, 16, 16));
                Label(context, "▲", marker.X, marker.Y, Rescue, 10);
            }
        }

        private void Label(DrawingContext context, string value, double x, double y, Brush brush, double size)
        {
            var label = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            { MaxTextWidth = Math.Max(1, ActualWidth - 12), TextAlignment = TextAlignment.Center, Trimming = TextTrimming.CharacterEllipsis, MaxLineCount = 2 };
            context.DrawText(label, new Point(x - label.MaxTextWidth / 2, y - label.Height / 2));
        }
    }
}
