using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowDivisionCanvas : FrameworkElement
    {
        private static readonly Brush Background = Brush("#14232F");
        private static readonly Brush Ink = Brush("#C1D1DF");
        private static readonly Brush Glass = Brush("#80506979");
        private static readonly Brush Solid = Brush("#AA6C6358");
        private static readonly Brush Deleted = Brush("#30343A");
        private static readonly Brush Active = Brush("#71358AB8");
        private static readonly Pen GridPen = Pen("#223544", .6);
        private static readonly Pen SelectionPen = Pen("#65C7FF", 2);
        private static readonly Pen FramePen = Pen("#CFDAE4", 1.5);
        private static readonly Pen StrokePen = Pen("#CFDAE4", .8);
        private static readonly Pen OpeningPen = Pen("#90BFCD", .8, DashStyles.Dash);
        private static readonly Pen DividerPen = Pen("#FF9B60", 2);
        private static readonly Pen DimensionPen = Pen("#B4C6D5", .8);
        internal OpeningLayoutEditing State { get; set; }
        internal double Snap { get; set; } = 5;
        internal readonly HashSet<int> Selected = new HashSet<int>();
        internal event Action LayoutChanged, SelectionChanged, DragPreviewChanged;
        internal event Action<string> Error;
        internal Func<DoorWindowElevationGeometry> Geometry;
        private DoorWindowElevationGeometry _drawing;
        private Point? _boxStart, _panStart;
        private Point _boxCurrent, _press;
        private Vector _pan;
        private bool _boxShift, _vertical;
        private OpeningLayoutEditing _beforeDrag;
        private (bool Vertical, double Coordinate, double Start, double End)? _hoveredDivider;
        private double _divider, _along, _target, _dragStart, _dragEnd, _dragScale, _zoom = 1;

        internal DoorWindowDivisionCanvas() { Focusable = true; ClipToBounds = true; }
        internal bool IsEditing => _beforeDrag != null || _boxStart.HasValue;
        internal bool IsDragging => _beforeDrag != null;
        private bool Shift => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        private double Scale => Math.Min(Math.Max(1, ActualWidth - 104) / State.Width, Math.Max(1, ActualHeight - 104) / State.Height) * _zoom;
        private Point Screen(double x, double y) => new Point(ActualWidth / 2 + (x - State.Width / 2) * Scale + _pan.X,
            ActualHeight / 2 - (y - State.Height / 2) * Scale + _pan.Y);
        private Point World(Point p) => new Point((p.X - ActualWidth / 2 - _pan.X) / Scale + State.Width / 2,
            (ActualHeight / 2 + _pan.Y - p.Y) / Scale + State.Height / 2);

        internal void Fit()
        {
            _pan = new Vector();
            _zoom = 1;
            RefreshDividerHover();
            InvalidateVisual();
        }

        internal void UpdateDrawing()
        {
            _drawing = null;
            try { _drawing = Geometry?.Invoke(); }
            catch (InvalidOperationException) { }
            RefreshDividerHover();
            InvalidateVisual();
        }

        internal bool CancelInteraction()
        {
            if (_boxStart.HasValue)
            {
                _boxStart = null;
                RefreshDividerHover();
                InvalidateVisual();
                return true;
            }
            if (_beforeDrag == null) return false;
            State = _beforeDrag;
            _beforeDrag = null;
            Cursor = null;
            ReleaseMouseCapture();
            UpdateDrawing();
            SelectionChanged?.Invoke();
            DragPreviewChanged?.Invoke();
            return true;
        }

        protected override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(Background, null, new Rect(RenderSize));
            if (State == null) return;
            var step = 100d;
            while (step * Scale < 16) step *= 2;
            while (step * Scale > 48) step /= 2;
            var low = World(new Point(0, ActualHeight));
            var high = World(new Point(ActualWidth, 0));
            for (var x = Math.Ceiling(low.X / step) * step; x <= high.X; x += step)
                context.DrawLine(GridPen, Screen(x, low.Y), Screen(x, high.Y));
            for (var y = Math.Ceiling(low.Y / step) * step; y <= high.Y; y += step)
                context.DrawLine(GridPen, Screen(low.X, y), Screen(high.X, y));
            for (var i = 0; i < State.Cells.Count; i++)
            {
                var cell = State.Cells[i];
                var rect = CellRect(cell);
                context.DrawRectangle(cell.IsDeleted ? Deleted : Selected.Contains(i) ? Active : cell.Material == "实板" ? Solid : Glass, null, rect);
                if (rect.Width >= 75 && rect.Height >= 50)
                {
                    var text = $"{cell.Right - cell.Left:0} × {cell.Top - cell.Bottom:0}\n{(cell.IsDeleted ? "已删除" : cell.Opening)} · {cell.Material}";
                    Label(context, text, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2 - 12), rect.Width - 8);
                }
            }
            if (_drawing != null)
                DrawLines(context, _drawing, (x, y) => Screen(x - _drawing.FrameLeft, y - _drawing.FrameBottom));
            foreach (var i in Selected.Where(index => index < State.Cells.Count))
                context.DrawRectangle(null, SelectionPen, CellRect(State.Cells[i]));
            DrawDimensions(context);
            var guide = IsDragging ? (_vertical, _target, _dragStart, _dragEnd) : _hoveredDivider;
            if (guide.HasValue)
            {
                var (vertical, coordinate, segmentStart, segmentEnd) = guide.Value;
                context.DrawLine(DividerPen, vertical ? Screen(coordinate, segmentStart) : Screen(segmentStart, coordinate),
                    vertical ? Screen(coordinate, segmentEnd) : Screen(segmentEnd, coordinate));
            }
            if (_boxStart is Point start)
            {
                var crossing = _boxCurrent.X < start.X;
                context.DrawRectangle(Brush(crossing ? "#243CBA8B" : "#242D8FDA"),
                    crossing ? Pen("#65E8B2", 1, DashStyles.Dash) : SelectionPen, new Rect(start, _boxCurrent));
            }
        }

        internal static void DrawLines(DrawingContext context, DoorWindowElevationGeometry geometry, Func<double, double, Point> transform)
        {
            foreach (var line in geometry.Lines)
                context.DrawLine(line.Role == DoorWindowLineRole.Opening ? OpeningPen : line.Role == DoorWindowLineRole.Hole
                    ? DimensionPen : line.Role == DoorWindowLineRole.Frame ? FramePen : StrokePen,
                    transform(line.X1, line.Y1), transform(line.X2, line.Y2));
        }

        private Rect CellRect(DoorWindowLayoutCell cell) => new Rect(Screen(cell.Left, cell.Top), Screen(cell.Right, cell.Bottom));
        private void DrawDimensions(DrawingContext context)
        {
            var a = Screen(0, State.Height);
            var b = Screen(State.Width, 0);
            var left = a.X - 24;
            var top = a.Y - 24;
            context.DrawLine(DimensionPen, new Point(a.X, top), new Point(b.X, top));
            context.DrawLine(DimensionPen, new Point(left, a.Y), new Point(left, b.Y));
            foreach (var x in new[] { a.X, b.X })
                context.DrawLine(DimensionPen, new Point(x, a.Y - 5), new Point(x, top - 5));
            foreach (var y in new[] { a.Y, b.Y })
                context.DrawLine(DimensionPen, new Point(a.X - 5, y), new Point(left - 5, y));
            Label(context, State.Width.ToString("0.##"), new Point((a.X + b.X) / 2, top - 13));
            var anchor = new Point(left - 13, (a.Y + b.Y) / 2);
            context.PushTransform(new RotateTransform(-90, anchor.X, anchor.Y));
            Label(context, State.Height.ToString("0.##"), anchor);
            context.Pop();
        }

        private void Label(DrawingContext context, string content, Point center, double maximum = double.PositiveInfinity)
        {
            var label = new FormattedText(content, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 12, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if (label.Width <= maximum)
                context.DrawText(label, new Point(center.X - label.Width / 2, center.Y - label.Height / 2));
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (State == null) return;
            var position = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Right)
            {
                if (_beforeDrag == null) { _panStart = position; SetDividerHover(null); CaptureMouse(); }
                e.Handled = true;
                return;
            }
            if (e.ChangedButton != MouseButton.Left || _panStart.HasValue) return;
            Focus();
            if (_boxStart is Point start)
            {
                var rect = new Rect(start, position);
                var crossing = position.X < start.X;
                var extend = _boxShift || Shift;
                if (!extend) Selected.Clear();
                for (var i = 0; i < State.Cells.Count; i++)
                {
                    var bounds = CellRect(State.Cells[i]);
                    if (crossing ? rect.IntersectsWith(bounds) : rect.Contains(bounds)) Toggle(i);
                }
                _boxStart = null;
            }
            else
            {
                var p = World(position);
                var index = State.Cells.FindIndex(c => p.X >= c.Left && p.X <= c.Right && p.Y >= c.Bottom && p.Y <= c.Top);
                if (index < 0) { _boxStart = _boxCurrent = position; _boxShift = Shift; }
                else if (!Shift && TryStartDivider(p, position)) { e.Handled = true; return; }
                else { if (!Shift) Selected.Clear(); Toggle(index); }
            }
            InvalidateVisual();
            RefreshDividerHover();
            SelectionChanged?.Invoke();
            e.Handled = true;
        }

        private void Toggle(int i) { if (!Selected.Add(i)) Selected.Remove(i); }

        private bool TryStartDivider(Point p, Point position)
        {
            var hit = DividerAt(p);
            if (!hit.HasValue) return false;
            SetDividerHover(null);
            _vertical = hit.Value.Vertical;
            _divider = _target = hit.Value.Coordinate;
            _dragStart = hit.Value.Start;
            _dragEnd = hit.Value.End;
            _along = _vertical ? p.Y : p.X;
            _beforeDrag = State;
            _press = position;
            _dragScale = Scale;
            Cursor = _vertical ? Cursors.SizeWE : Cursors.SizeNS;
            CaptureMouse();
            return true;
        }

        private (bool Vertical, double Coordinate, double Start, double End)? DividerAt(Point p)
        {
            if (State == null || p.X < 0 || p.Y < 0 || p.X > State.Width || p.Y > State.Height) return null;
            var tolerance = 6 / Scale;
            var vertical = State.Cells.Where(c => p.Y >= c.Bottom - .05 && p.Y <= c.Top + .05)
                .SelectMany(c => new[] { c.Left, c.Right }).Distinct()
                .Where(x => x > .05 && x < State.Width - .05 && Math.Abs(x - p.X) < tolerance)
                .Select(x => (Vertical: true, Coordinate: x, Along: p.Y, Distance: Math.Abs(x - p.X)));
            var horizontal = State.Cells.Where(c => p.X >= c.Left - .05 && p.X <= c.Right + .05)
                .SelectMany(c => new[] { c.Bottom, c.Top }).Distinct()
                .Where(y => y > .05 && y < State.Height - .05 && Math.Abs(y - p.Y) < tolerance)
                .Select(y => (Vertical: false, Coordinate: y, Along: p.X, Distance: Math.Abs(y - p.Y)));
            foreach (var edge in horizontal.Concat(vertical).OrderBy(candidate => candidate.Distance))
            {
                if (State.TryGetDividerTravel(edge.Vertical, edge.Coordinate, edge.Along,
                    out var start, out var end, out var lower, out var upper, out _) && upper - lower > .001)
                    return (edge.Vertical, edge.Coordinate, start, end);
            }
            return null;
        }

        private void SetDividerHover((bool Vertical, double Coordinate, double Start, double End)? divider)
        {
            if (Nullable.Equals(_hoveredDivider, divider)) return;
            _hoveredDivider = divider;
            Cursor = divider.HasValue ? (divider.Value.Vertical ? Cursors.SizeWE : Cursors.SizeNS) : null;
            InvalidateVisual();
        }

        private void RefreshDividerHover()
        {
            if (IsDragging) return;
            SetDividerHover(State != null && IsMouseOver && !IsEditing && !_panStart.HasValue && !Shift
                ? DividerAt(World(Mouse.GetPosition(this))) : null);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_boxStart.HasValue) { _boxCurrent = p; InvalidateVisual(); }
            if (_panStart is Point previous) { _pan += p - previous; _panStart = p; InvalidateVisual(); }
            if (_beforeDrag == null) { RefreshDividerHover(); return; }
            var trial = new OpeningLayoutEditing(_beforeDrag.Width, _beforeDrag.Height, _beforeDrag.Cells);
            var target = _divider + (_vertical ? p.X - _press.X : _press.Y - p.Y) / _dragScale;
            if (!trial.MoveDivider(_vertical, _divider, target, out _, _along, Snap)) return;
            _target = trial.LastDividerCoordinate;
            State = trial;
            UpdateDrawing();
            SelectionChanged?.Invoke();
            DragPreviewChanged?.Invoke();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (_beforeDrag != null && e.ChangedButton == MouseButton.Left)
            {
                State = _beforeDrag;
                _beforeDrag = null;
                if (Math.Abs(_target - _divider) > .001)
                {
                    if (State.MoveDivider(_vertical, _divider, _target, out var error, _along))
                        LayoutChanged?.Invoke();
                    else Error?.Invoke(error);
                }
                Cursor = null;
                UpdateDrawing();
                ReleaseMouseCapture();
            }
            if (_panStart.HasValue && e.ChangedButton != MouseButton.Left)
            {
                _panStart = null;
                ReleaseMouseCapture();
            }
            RefreshDividerHover();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (!IsDragging) SetDividerHover(null);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift) RefreshDividerHover();
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift) RefreshDividerHover();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            _panStart = null;
            if (IsDragging) CancelInteraction();
            RefreshDividerHover();
            base.OnLostMouseCapture(e);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (!IsEditing) _zoom = Math.Max(.2, Math.Min(20, _zoom * Math.Pow(1.15, e.Delta / 120d)));
            RefreshDividerHover();
            InvalidateVisual();
            e.Handled = true;
        }

        internal static Brush Brush(string value)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            return brush;
        }

        private static Pen Pen(string color, double width, DashStyle dash = null)
        {
            var pen = new Pen(Brush(color), width);
            if (dash != null) pen.DashStyle = dash;
            pen.Freeze();
            return pen;
        }
    }
}
