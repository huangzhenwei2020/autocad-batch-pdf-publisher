using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using Slot = BatchPdfPublisher.Services.DoorWindowElevationInsertionService.DoorWindowLayoutSlot;
using Plan = BatchPdfPublisher.Services.DoorWindowElevationInsertionService.DoorWindowLayoutPlan;
using Options = BatchPdfPublisher.Services.DoorWindowElevationInsertionService.DoorWindowLayoutOptions;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowLayoutPreviewControl : FrameworkElement
    {
        private static readonly Brush Background = DoorWindowDivisionCanvas.Brush("#101B25");
        private static readonly Brush Page = DoorWindowDivisionCanvas.Brush("#192A37");
        private static readonly Pen Edge = new Pen(DoorWindowWpfUi.Outline, 1.2);
        private static readonly Pen Guide = new Pen(DoorWindowWpfUi.Muted, .75) { DashStyle = DashStyles.Dash };
        private static readonly Pen FocusPen = new Pen(DoorWindowDivisionCanvas.Brush("#55C7FF"), 2);
        private readonly Dictionary<DoorWindowScheduleItem, DoorWindowElevationGeometry> _geometry =
            new Dictionary<DoorWindowScheduleItem, DoorWindowElevationGeometry>();
        private List<DoorWindowScheduleItem> _items = new List<DoorWindowScheduleItem>();
        private FrameDefinition _frame;
        private Options _options = new Options();
        private Plan _plan;
        private int _scale = 50;
        private double _zoom = 1;
        private Vector _offset;
        private Point? _pan;
        private Slot _selected, _drag, _target;
        private string _error;
        internal event Action OrderChanged;
        internal IList<DoorWindowScheduleItem> OrderedItems => _items;

        internal DoorWindowLayoutPreviewControl()
        {
            ClipToBounds = true;
            SizeChanged += (s, e) => Fit();
        }

        internal void SetLayout(IList<DoorWindowScheduleItem> items, FrameDefinition frame, int scale, Options options)
        {
            var selected = _selected?.Item;
            _items = items.ToList();
            _frame = frame; _scale = Math.Max(1, scale); _options = options;
            _geometry.Clear();
            Reflow(selected);
            Fit();
        }

        internal void LockSelectedToPage() { if (_selected != null) Lock(_selected.Page + 1); }
        internal void UnlockSelected() { if (_selected != null) Lock(0); }
        private void Lock(int page)
        {
            var item = _selected.Item;
            var previous = item.LockedPage;
            item.LockedPage = page;
            if (!Reflow(item)) { item.LockedPage = previous; Reflow(item); }
            OrderChanged?.Invoke();
        }

        private bool Reflow(DoorWindowScheduleItem selected)
        {
            try
            {
                _plan = _frame == null ? null : DoorWindowElevationInsertionService.ComputeLayout(_items, _scale, _frame, _options);
                _error = null;
            }
            catch (InvalidOperationException ex) { _plan = null; _error = ex.Message; }
            _selected = _plan?.Slots.FirstOrDefault(slot => ReferenceEquals(slot.Item, selected));
            InvalidateVisual();
            return _plan != null;
        }

        internal void Fit()
        {
            if (_plan == null) return;
            var total = _plan.PageWidth * _plan.PageCount + (_plan.PageCount - 1) * _options.PageGap * _scale;
            _zoom = Math.Max(1e-6, Math.Min((ActualWidth - 28) / Math.Max(1, total), (ActualHeight - 52) / Math.Max(1, _plan.PageHeight)));
            _offset = new Vector(Math.Max(14, (ActualWidth - total * _zoom) / 2), 32);
            InvalidateVisual();
        }

        private Rect PageRect(int page) => new Rect(_offset.X + page * (_plan.PageWidth + _options.PageGap * _scale) * _zoom,
            _offset.Y, _plan.PageWidth * _zoom, _plan.PageHeight * _zoom);
        private Rect SlotRect(Slot slot)
        {
            var page = PageRect(slot.Page);
            return new Rect(page.X + slot.X * _zoom, page.Y + (_plan.PageHeight - slot.Y - slot.Item.Height) * _zoom,
                slot.FootprintWidth * _zoom, slot.FootprintHeight * _zoom);
        }

        protected override void OnRender(DrawingContext context)
        {
            var viewport = new Rect(RenderSize);
            context.DrawRectangle(Background, null, viewport);
            if (_plan == null)
            {
                Label(context, _error ?? "请选择排版图框", new Point(ActualWidth / 2, ActualHeight / 2), ActualWidth - 20, 13);
                return;
            }
            for (var i = 0; i < _plan.PageCount; i++)
            {
                var paper = PageRect(i);
                if (!paper.IntersectsWith(viewport)) continue;
                context.DrawRectangle(Page, Edge, paper);
                context.DrawRectangle(null, Guide, new Rect(paper.X + _plan.ContentLeft * _zoom,
                    paper.Y + (_plan.PageHeight - _plan.ContentTop) * _zoom,
                    (_plan.ContentRight - _plan.ContentLeft) * _zoom, (_plan.ContentTop - _plan.ContentBottom) * _zoom));
                Label(context, "第 " + (i + 1) + " 页", new Point(paper.X + paper.Width / 2, paper.Y - 14), paper.Width, 12);
            }
            foreach (var slot in _plan.Slots)
            {
                var bounds = SlotRect(slot);
                if (!bounds.IntersectsWith(viewport)) continue;
                context.DrawRectangle(null, slot == _selected || slot == _target ? FocusPen : Edge, bounds);
                context.PushClip(new RectangleGeometry(bounds));
                if (!_geometry.TryGetValue(slot.Item, out var shape))
                {
                    try { shape = DoorWindowElevationGeometryBuilder.Build(slot.Item); }
                    catch (InvalidOperationException) { }
                    _geometry[slot.Item] = shape;
                }
                if (shape != null)
                    DoorWindowDivisionCanvas.DrawLines(context, shape, (x, y) =>
                        new Point(bounds.X + x * _zoom, bounds.Y + (slot.Item.Height - y) * _zoom));
                var caption = (slot.Item.Code ?? "未编号") + "  1:" + _scale
                    + (slot.Item.IsFireRescueVariant ? " · 消防救援" : "");
                Label(context, caption, new Point(bounds.X + bounds.Width / 2, bounds.Bottom - 8), bounds.Width, 10);
                if (slot.Item.LockedPage > 0)
                    Label(context, "锁定 " + slot.Item.LockedPage, new Point(bounds.X + bounds.Width / 2, bounds.Top + 8), bounds.Width, 10);
                context.Pop();
            }
            foreach (var attachment in _plan.Attachments)
            {
                var paper = PageRect(attachment.Page);
                var rect = new Rect(paper.X + attachment.X * _zoom, paper.Y + (_plan.PageHeight - attachment.Top) * _zoom,
                    attachment.Width * _zoom, attachment.Height * _zoom);
                context.DrawRectangle(null, Edge, rect);
                Label(context, attachment.Kind == "Schedule" ? "门窗表" : "门窗设计说明",
                    new Point(rect.X + rect.Width / 2, rect.Y + Math.Min(10, rect.Height / 2)), rect.Width, 10);
                for (var row = 1; row <= Math.Min(8, _items.Count); row++)
                {
                    var y = rect.Top + row * rect.Height / 9;
                    context.DrawLine(Guide, new Point(rect.Left, y), new Point(rect.Right, y));
                }
            }
        }

        private void Label(DrawingContext context, string value, Point center, double width, double size)
        {
            if (width < size * 2) return;
            var label = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), size, DoorWindowWpfUi.Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
            context.DrawText(label, new Point(center.X - width / 2, center.Y - label.Height / 2));
        }

        private Slot FindSlot(Point point) => _plan?.Slots.LastOrDefault(slot => SlotRect(slot).Contains(point));
        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            var point = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Left) _drag = _selected = FindSlot(point);
            else if (e.ChangedButton == MouseButton.Right || e.ChangedButton == MouseButton.Middle) _pan = point;
            if (_drag != null || _pan.HasValue) CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var point = e.GetPosition(this);
            if (_pan.HasValue) { _offset += point - _pan.Value; _pan = point; }
            if (_drag != null) _target = FindSlot(point);
            InvalidateVisual();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (_drag != null && e.ChangedButton == MouseButton.Left && _target != null && _target != _drag)
            {
                var dragged = _drag.Item; var oldPage = dragged.LockedPage;
                var original = _items.ToList();
                _items.Remove(dragged);
                _items.Insert(_items.IndexOf(_target.Item), dragged);
                if (_target.Page != _drag.Page) dragged.LockedPage = _target.Page + 1;
                if (!Reflow(dragged))
                {
                    _items = original; dragged.LockedPage = oldPage; Reflow(dragged);
                }
                OrderChanged?.Invoke();
            }
            ReleaseMouseCapture();
            ResetPointer();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) { ResetPointer(); base.OnLostMouseCapture(e); }
        private void ResetPointer() { _drag = _target = null; _pan = null; InvalidateVisual(); }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (_plan == null) return;
            var previous = _zoom;
            _zoom = Math.Max(1e-6, Math.Min(6, _zoom * Math.Pow(1.15, e.Delta / 120d)));
            var cursor = (Vector)e.GetPosition(this);
            _offset = cursor - (cursor - _offset) * (_zoom / previous);
            InvalidateVisual();
            e.Handled = true;
        }
    }
}
