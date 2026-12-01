using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using static BatchPdfPublisher.Views.ExternalCadLibraryWindow;

namespace BatchPdfPublisher.Views
{
    internal sealed partial class ExternalCadBatchWindow
    {
        private const string PreviewDragFormat = "WanLuoExternalBatchAsset";
        private static readonly Pen CellPen = MakeOutline("#A37B9AAF", 1);
        private static readonly Pen OverflowPen = MakeOutline("#FF766B", 1.5);
        private static readonly Pen SelectionPen = MakeOutline("#49D8FF", 2.5);
        private static readonly Brush SelectionFill = Brush("#2249D8FF");
        private readonly ExternalCadLibraryPreferences _preferences;
        private readonly Border _dropMarker = new Border { Background = Brush("#51C6FF"), Width = 3, Visibility = Visibility.Collapsed };
        private SlotOverlay _slotOverlay;
        private ExternalCadAsset _previewDragAsset;
        private Point _previewDragOrigin, _lastPanPoint;
        private int _previewPage = -1;
        private bool _orderChanged, _updatingItems, _middlePan;

        private void RestoreBatchPreferences(string defaultScale)
        {
            var saved = _preferences.Batch;
            if (saved == null)
            {
                if (TryScale(defaultScale, out _)) _scale.Text = defaultScale;
            }
            else
            {
                RestoreSize(_window, saved);
                _include.IsChecked = saved.Include;
                _paginate.IsChecked = saved.Paginate;
                _source.SelectedIndex = Math.Max(0, Math.Min(2, saved.Source));
                _title.IsChecked = saved.Title;
                _number.IsChecked = saved.Number;
                if (TryScale(saved.Scale, out _)) _scale.Text = saved.Scale;
                if (TryDistance(saved.Gap, out var gap) && gap <= 1000) _gap.Text = saved.Gap;
                if (TryDistance(saved.Inset, out _)) _frameInset.Text = saved.Inset;
                if (ValidStart(saved.Start)) _start.Text = saved.Start;
            }
            _window.Closing += (sender, args) => SaveBatchPreferences();
        }

        private static bool ValidStart(string value) => int.TryParse(value, out var number) && number >= 1 && number <= 9999999;

        private static string FrameKey(FrameDefinition frame)
        {
            if (frame == null) return null;
            var id = string.IsNullOrEmpty(frame.RegistrationId) ? frame.SelectionName : frame.RegistrationId;
            return (frame.IsCompanyFrame ? "company:" : "project:") + id;
        }

        private void SaveBatchPreferences()
        {
            var state = new ExternalCadLibraryPreferences.BatchState
            {
                Include = _include.IsChecked == true,
                Paginate = _paginate.IsChecked == true,
                Source = _source.SelectedIndex,
                Frame = FrameKey(_frame.SelectedItem as FrameDefinition),
                Scale = TryScale(_scale.Text, out _) ? _scale.Text.Trim() : null,
                Gap = TryDistance(_gap.Text, out var gap) && gap <= 1000 ? gap.ToString("R", CultureInfo.InvariantCulture) : null,
                Inset = TryDistance(_frameInset.Text, out var inset) ? inset.ToString("R", CultureInfo.InvariantCulture) : null,
                Start = ValidStart(_start.Text) ? _start.Text.Trim() : null,
                Title = _title.IsChecked == true,
                Number = _number.IsChecked == true
            };
            _insertion.Snapshot(state);
            SaveSize(_window, state);
            try
            {
                _preferences.Update(preferences =>
                {
                    var previous = preferences.Batch;
                    state.Order = _orderChanged ? _assets.Select(asset => asset.Path).ToList() : previous?.Order;
                    state.Scale = state.Scale ?? previous?.Scale ?? "1:25";
                    state.Gap = state.Gap ?? previous?.Gap ?? "10";
                    state.Inset = state.Inset ?? previous?.Inset ?? ExternalCadSheet.DefaultFrameInset.ToString(CultureInfo.InvariantCulture);
                    state.Start = state.Start ?? previous?.Start ?? "1";
                    preferences.Batch = state;
                });
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                _document.Editor.WriteMessage("\n未能保存批量插入设置：" + error.Message);
            }
        }

        private UIElement PreviewSurface()
        {
            var surface = new Grid();
            surface.Children.Add(_preview);
            _slotOverlay = new SlotOverlay(DrawSlotBoundaries) { IsHitTestVisible = false };
            surface.Children.Add(_slotOverlay);
            _preview.ProjectionChanged += _slotOverlay.InvalidateVisual;
            var overlay = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
            overlay.Children.Add(_dropMarker);
            surface.Children.Add(overlay);

            _preview.AllowDrop = true;
            _items.SelectionChanged += (sender, args) =>
            {
                if (_updatingItems) return;
                var index = _items.SelectedIndex;
                if (_previewPlan != null && index >= 0 && index < _previewPlan.Slots.Count)
                {
                    var slot = _previewPlan.Slots[index];
                    if (_page != slot.Page)
                    {
                        _page = slot.Page;
                        PreviewPage();
                    }
                    else if (!_preview.TryProject(CellBounds(slot), out _)) _preview.ResetView();
                }
                _slotOverlay.InvalidateVisual();
            };
            _preview.MouseWheel += (sender, args) =>
            {
                args.Handled = _preview.ZoomAt(args.GetPosition(_preview), args.Delta);
            };
            _preview.MouseDown += (sender, args) =>
            {
                if (args.ChangedButton != MouseButton.Middle || _previewPlan == null) return;
                args.Handled = true;
                _previewDragAsset = null;
                if (args.ClickCount == 2) { _preview.ResetView(); return; }
                _lastPanPoint = args.GetPosition(_preview);
                _middlePan = _preview.CaptureMouse();
                if (_middlePan) _preview.Cursor = Cursors.ScrollAll;
            };
            _preview.MouseUp += (sender, args) =>
            {
                if (args.ChangedButton != MouseButton.Middle || !_middlePan) return;
                args.Handled = true;
                _preview.ReleaseMouseCapture();
            };
            _preview.LostMouseCapture += (sender, args) =>
            {
                _middlePan = false;
                _preview.Cursor = Cursors.Arrow;
            };
            _preview.MouseLeftButtonDown += (sender, args) =>
            {
                if (_middlePan || _layoutTimer.IsEnabled) return;
                var slot = HitPreview(args.GetPosition(_preview), out _);
                _previewDragAsset = slot?.Asset;
                _previewDragOrigin = args.GetPosition(_preview);
                _items.SelectedIndex = _previewDragAsset == null ? -1 : _assets.IndexOf(_previewDragAsset);
                if (_previewDragAsset == null) return;
                _items.ScrollIntoView(_items.SelectedItem);
                args.Handled = true;
            };
            _preview.MouseLeftButtonUp += (sender, args) => _previewDragAsset = null;
            _preview.MouseMove += (sender, args) =>
            {
                var position = args.GetPosition(_preview);
                if (_middlePan)
                {
                    if (args.MiddleButton != MouseButtonState.Pressed) _preview.ReleaseMouseCapture();
                    else
                    {
                        _preview.PanBy(position - _lastPanPoint);
                        _lastPanPoint = position;
                    }
                    return;
                }
                _preview.Cursor = HitPreview(position, out _) == null ? Cursors.Arrow : Cursors.SizeAll;
                if (_previewDragAsset == null || args.LeftButton != MouseButtonState.Pressed) return;
                var delta = position - _previewDragOrigin;
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
                    && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                var asset = _previewDragAsset;
                _previewDragAsset = null;
                try { DragDrop.DoDragDrop(_preview, new DataObject(PreviewDragFormat, asset), DragDropEffects.Move); }
                finally { _dropMarker.Visibility = Visibility.Collapsed; }
            };
            _preview.DragOver += (sender, args) =>
            {
                var asset = DraggedAsset(args.Data);
                var position = args.GetPosition(_preview);
                var target = HitPreview(position, out var bounds);
                var allowed = asset != null && target != null && target.Asset != asset;
                _dropMarker.Visibility = Visibility.Collapsed;
                if (allowed)
                {
                    var after = position.X >= bounds.Left + bounds.Width / 2;
                    var visible = Rect.Intersect(bounds, new Rect(_preview.RenderSize));
                    Canvas.SetLeft(_dropMarker, Math.Max(0, (after ? visible.Right : visible.Left) - 1));
                    Canvas.SetTop(_dropMarker, visible.Top);
                    _dropMarker.Height = visible.Height;
                    _dropMarker.Visibility = Visibility.Visible;
                }
                args.Effects = allowed ? DragDropEffects.Move : DragDropEffects.None;
                args.Handled = true;
            };
            _preview.DragLeave += (sender, args) => _dropMarker.Visibility = Visibility.Collapsed;
            _preview.Drop += (sender, args) =>
            {
                _dropMarker.Visibility = Visibility.Collapsed;
                args.Handled = true;
                var asset = DraggedAsset(args.Data);
                var position = args.GetPosition(_preview);
                var target = HitPreview(position, out var bounds);
                if (asset == null || target == null || target.Asset == asset) return;
                var from = _assets.IndexOf(asset);
                var anchor = _assets.IndexOf(target.Asset);
                var after = position.X >= bounds.Left + bounds.Width / 2;
                Move(from, anchor + (after ? 1 : 0) - (from < anchor ? 1 : 0));
            };
            foreach (var entry in new[] { (Button: _previous, Step: -1), (Button: _next, Step: 1) })
                FollowDragPage(entry.Button, data => DraggedAsset(data) != null, () => { _page += entry.Step; PreviewPage(); });
            return surface;
        }

        private ExternalCadAsset DraggedAsset(IDataObject data)
        {
            var asset = data.GetData(PreviewDragFormat) as ExternalCadAsset;
            return asset != null && _assets.Contains(asset) ? asset : null;
        }

        private ExternalCadSheet.Slot HitPreview(Point position, out Rect bounds)
        {
            bounds = Rect.Empty;
            if (_previewPlan == null || _layoutTimer.IsEnabled || !new Rect(_preview.RenderSize).Contains(position)) return null;
            foreach (var slot in _previewPlan.Slots)
            {
                if (slot.Page == _page && _preview.TryProjectUnclipped(CellBounds(slot), out var candidate) && candidate.Contains(position))
                {
                    bounds = candidate;
                    return slot;
                }
            }
            return null;
        }

        private static Rect CellBounds(ExternalCadSheet.Slot slot) => new Rect(slot.CellLeft, slot.CellBottom, slot.CellWidth, slot.CellHeight);

        private void UpdateItemRows(List<string> rows, int selected)
        {
            _updatingItems = true;
            try
            {
                _items.ItemsSource = rows;
                _items.SelectedIndex = selected;
            }
            finally { _updatingItems = false; }
        }

        private void DrawSlotBoundaries(DrawingContext context)
        {
            if (_previewPlan == null) return;
            var selected = _items.SelectedIndex;
            var highlight = Rect.Empty;
            for (var i = 0; i < _previewPlan.Slots.Count; i++)
            {
                var slot = _previewPlan.Slots[i];
                if (slot.Page != _page || !_preview.TryProjectUnclipped(CellBounds(slot), out var bounds)) continue;
                context.DrawRectangle(null, slot.OverflowsFrame ? OverflowPen : CellPen, bounds);
                if (i != selected) continue;
                highlight = bounds;
                if (slot.OverflowsFrame) highlight.Inflate(3, 3);
            }
            if (!highlight.IsEmpty) context.DrawRectangle(SelectionFill, SelectionPen, highlight);
        }

        private static Pen MakeOutline(string color, double thickness)
        {
            var pen = new Pen(Brush(color), thickness);
            pen.Freeze();
            return pen;
        }

        private sealed class SlotOverlay : FrameworkElement
        {
            private readonly Action<DrawingContext> _draw;
            internal SlotOverlay(Action<DrawingContext> draw) { _draw = draw; }

            protected override void OnRender(DrawingContext context)
            {
                context.PushClip(new RectangleGeometry(new Rect(RenderSize)));
                _draw(context);
                context.Pop();
            }
        }
    }
}
