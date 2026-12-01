using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BatchPdfPublisher.Services;

namespace Wanluo.StandaloneWorkbench
{
    public partial class CadWorkspace
    {
        private bool CorrectLines()
        {
            if (!CommitFocusedProperty()) return false;
            CadCorrectionSelection selection = null;
            if (!Run(() => selection = CadNative.CorrectionSelection(Client.Handle))) return false;
            if (selection.Items.Length == 0)
            {
                Status.Text = "请先点选或框选要校正的直线和多段线，再运行 XTJZ。";
                Viewport.FocusDrawing();
                return true;
            }

            var preview = new CadCorrectionPreview { Height = 188, ClipToBounds = true };
            var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            var dialog = new CadParameterWindow("线条校正", form =>
            {
                var rows = Analyze(form);
                CadNative.ApplyCorrection(Client.Handle, selection, rows);
                Status.Text = $"已校正 {rows.Count(row => row.Result?.Changed == true)} 个对象，可一次撤销。";
            });
            dialog.Width = 560;
            dialog.ApplyButton.Content = "应用校正";
            dialog.Numeric("angle", "角度容差（°）", 1);
            dialog.Toggle("horizontal", "校正接近水平的线段", true);
            dialog.Toggle("vertical", "校正接近垂直的线段", true);
            dialog.Toggle("flatten", "将顶点 Z 归零", true);
            dialog.Choice("plane", "预览投影", new[] { "XY 俯视", "XZ 正视", "YZ 侧视" }, "XY 俯视");
            dialog.Field("preview", "灰色为原线 · 蓝色为校正结果", new ContentControl { Content = preview, HorizontalContentAlignment = HorizontalAlignment.Stretch });
            dialog.Field("summary", "", new ContentControl { Content = summary, HorizontalContentAlignment = HorizontalAlignment.Stretch });

            var update = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            update.Tick += (_, __) => { update.Stop(); RefreshPreview(); };
            void QueuePreview()
            {
                dialog.ApplyButton.IsEnabled = false;
                update.Stop();
                update.Start();
            }
            ((TextBox)dialog.Inputs["angle"]).TextChanged += (_, __) => QueuePreview();
            foreach (var key in new[] { "horizontal", "vertical", "flatten" })
            {
                var toggle = (CheckBox)dialog.Inputs[key];
                toggle.Checked += (_, __) => QueuePreview();
                toggle.Unchecked += (_, __) => QueuePreview();
            }
            ((ComboBox)dialog.Inputs["plane"]).SelectionChanged += (_, __) => RefreshPreview();
            dialog.Closed += (_, __) => update.Stop();
            RefreshPreview();
            ShowParameters(dialog);
            return true;

            CadCorrectionRow[] Analyze(CadParameterWindow form)
            {
                var angle = form.Number("angle");
                if (angle < 0 || angle >= 45) throw new ArgumentException("角度容差必须大于等于 0 且小于 45 度。");
                var options = new LineCorrectionOptions
                {
                    ToleranceDegrees = angle,
                    Horizontal = form.Checked("horizontal"),
                    Vertical = form.Checked("vertical"),
                    FlattenZ = form.Checked("flatten")
                };
                return selection.Items.Select(item => CadCorrectionRow.Analyze(item, options)).ToArray();
            }

            void RefreshPreview()
            {
                try
                {
                    var rows = Analyze(dialog);
                    var changed = rows.Where(row => row.Result?.Changed == true).ToArray();
                    var warnings = rows.Where(row => row.Note != null).GroupBy(row => row.Note)
                        .Select(group => $"{group.Key}（{group.Count()}）");
                    summary.Text = $"已选 {rows.Length} 个对象，待修改 {changed.Length} 个，校正 {changed.Sum(row => row.Result.CorrectedSegments)} 段，Z 归零 {changed.Sum(row => row.Result.FlattenedVertices)} 个顶点。"
                        + (rows.Any(row => row.Note != null) ? "\n" + string.Join(" · ", warnings) : "");
                    preview.SetRows(rows, dialog.Index("plane"));
                    dialog.ApplyButton.IsEnabled = changed.Length > 0;
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                {
                    summary.Text = error.Message;
                    dialog.ApplyButton.IsEnabled = false;
                }
            }
        }
    }

    internal sealed class CadCorrectionPreview : FrameworkElement
    {
        private static readonly Brush Background = new SolidColorBrush(Color.FromRgb(17, 25, 34));
        private static readonly Pen Original = new Pen(Brushes.LightSlateGray, 1.2);
        private static readonly Pen Corrected = new Pen(Brushes.DeepSkyBlue, 2);
        private List<(Point[] Points, bool Closed, bool Changed)> _paths = new List<(Point[], bool, bool)>();

        internal void SetRows(IEnumerable<CadCorrectionRow> rows, int plane)
        {
            Point Project(CorrectionPoint point) => plane switch
            {
                1 => new Point(point.X, point.Z),
                2 => new Point(point.Y, point.Z),
                _ => new Point(point.X, point.Y)
            };
            _paths.Clear();
            foreach (var row in rows.Where(item => item.Item.Points != null))
            {
                var item = row.Item;
                var before = (item.ArcPreview ?? item.Points).Select(p => p.Point).ToArray();
                if (before.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))) continue;
                _paths.Add((before.Select(Project).ToArray(), item.Closed && item.ArcPreview == null, false));
                if (row.Result?.Changed != true) continue;
                var after = item.ArcPreview != null ? before.Select(p => new CorrectionPoint(p.X, p.Y, 0)) : row.Result.Points;
                _paths.Add((after.Select(Project).ToArray(), item.Closed && item.ArcPreview == null, true));
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            drawing.DrawRectangle(Background, null, new Rect(RenderSize));
            var bounds = Rect.Empty;
            foreach (var path in _paths)
                foreach (var point in path.Points)
                    if (double.IsFinite(point.X) && double.IsFinite(point.Y)) bounds.Union(point);
            if (bounds.IsEmpty) return;
            var scale = Math.Min(Math.Max(1, ActualWidth - 28) / Math.Max(bounds.Width, 1e-9),
                Math.Max(1, ActualHeight - 28) / Math.Max(bounds.Height, 1e-9));
            Point Screen(Point point) => new Point((ActualWidth - bounds.Width * scale) / 2 + (point.X - bounds.Left) * scale,
                (ActualHeight + bounds.Height * scale) / 2 - (point.Y - bounds.Top) * scale);
            foreach (var changed in new[] { false, true })
            {
                var geometry = new StreamGeometry();
                using (var context = geometry.Open())
                    foreach (var path in _paths.Where(path => path.Changed == changed && path.Points.Length >= 2))
                    {
                        context.BeginFigure(Screen(path.Points[0]), false, path.Closed);
                        for (var index = 1; index < path.Points.Length; index++)
                            context.LineTo(Screen(path.Points[index]), true, false);
                    }
                drawing.DrawGeometry(null, changed ? Corrected : Original, geometry);
            }
        }
    }
}
