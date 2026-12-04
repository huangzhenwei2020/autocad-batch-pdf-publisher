using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using PreviewVisibility = System.Windows.Visibility;

namespace BatchPdfPublisher.Views
{
    public partial class BppFrameCreationWindow
    {
        private readonly ExternalCadView _frameView = new ExternalCadView { Visibility = PreviewVisibility.Collapsed };
        private readonly DispatcherTimer _framePreviewTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        private List<DetailPreviewPrimitive> _newFrameParts;
        private Point? _previewPanPoint;

        private void InitializeFramePreview()
        {
            PreviewHost.Children.Add(_frameView);
            _framePreviewTimer.Tick += (sender, args) =>
            {
                _framePreviewTimer.Stop();
                if (!IsCadBusy && IsVisible && IsRegisteredMode) LoadRegisteredPreview();
            };
            IsVisibleChanged += (sender, args) =>
            {
                if (IsVisible && IsRegisteredMode) QueueRegisteredPreview();
                else _framePreviewTimer.Stop();
            };
            Closed += (sender, args) => _framePreviewTimer.Stop();
            _frameView.PreviewMouseWheel += (sender, args) => args.Handled = _frameView.ZoomAt(args.GetPosition(_frameView), args.Delta);
            _frameView.MouseDown += (sender, args) =>
            {
                if (args.ChangedButton != MouseButton.Middle) return;
                _previewPanPoint = args.GetPosition(_frameView);
                _frameView.CaptureMouse();
                _frameView.Cursor = Cursors.Hand;
                args.Handled = true;
            };
            _frameView.MouseMove += (sender, args) =>
            {
                if (!_previewPanPoint.HasValue) return;
                var current = args.GetPosition(_frameView);
                _frameView.PanBy(current - _previewPanPoint.Value);
                _previewPanPoint = current;
            };
            _frameView.MouseUp += (sender, args) =>
            {
                if (args.ChangedButton == MouseButton.Middle && _frameView.IsMouseCaptured)
                    _frameView.ReleaseMouseCapture();
            };
            _frameView.LostMouseCapture += (sender, args) =>
            {
                _previewPanPoint = null;
                _frameView.Cursor = Cursors.Arrow;
            };
        }

        private void FrameTab_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || !ReferenceEquals(e.Source, FrameTabs)) return;
            if (IsRegisteredMode) QueueRegisteredPreview();
            else
            {
                _projectInfo.Visibility = PreviewVisibility.Collapsed;
                ProjectInfoHost.Margin = new Thickness(0);
                RefreshPreview();
            }
        }

        private void QueueRegisteredPreview()
        {
            if (_loading || !IsVisible) return;
            if (!IsRegisteredMode) return;
            var frame = Frames.SelectedItem as FrameDefinition;
            _projectInfo.SetFrame(frame, Value("InsertScope." + _frameListProjectId, ""));
            ProjectInfoHost.Margin = frame == null ? new Thickness(0) : new Thickness(0, PanelInset.Top, 0, 0);
            _projectInfo.Visibility = frame == null ? PreviewVisibility.Collapsed : PreviewVisibility.Visible;
            var range = FrameLayoutRangeService.Describe(frame);
            PreviewTitle.Text = frame?.FrameListName ?? "图框预览";
            PreviewTitle.ToolTip = frame?.SelectionName;
            FrameInfo.Text = frame == null ? "" : "排版范围  " + range;
            FrameInfo.ToolTip = frame == null ? null : string.Join("\n", new[]
            {
                "排版范围  " + range,
                "子项目  " + SelectAttribute(frame.BuildingAttributeTag, frame.DefaultBuilding),
                "图号  " + SelectAttribute(frame.SheetNumberAttributeTag, frame.DefaultSheetNumber),
                "图名  " + SelectAttribute(frame.SheetNameAttributeTag, frame.DefaultSheetName),
                "打印比例  " + SelectAttribute(frame.PrintScaleAttributeTag, frame.DefaultPrintScale),
                "序号／页码  " + SelectAttribute(frame.PageNumberAttributeTag, frame.DefaultPageNumber)
            });
            SizeInfo.Text = frame == null ? "" : string.Join("   ·   ", new[]
            {
                frame.PaperDisplay, frame.PaperOrientation,
                string.IsNullOrWhiteSpace(frame.DefaultPrintScale) ? null : "默认比例 " + frame.DefaultPrintScale,
                frame.Note
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
            SizeInfo.ToolTip = SizeInfo.Text;
            DisplayGeometry(null, frame == null ? "请选择图框" : "正在读取图框预览…");
            _framePreviewTimer.Stop();
            if (frame != null) _framePreviewTimer.Start();
        }

        private static string SelectAttribute(string tag, string value) =>
            string.IsNullOrWhiteSpace(tag) ? value ?? "" : tag + (string.IsNullOrWhiteSpace(value) ? "" : " · " + value);

        private void LoadRegisteredPreview()
        {
            if (!(Frames.SelectedItem is FrameDefinition frame)) return;
            try
            {
                List<DetailPreviewPrimitive> geometry;
                var path = FrameTemplatePaths.ExistingSnapshot(frame);
                if (path != null)
                    geometry = ExternalCadPreview.FrameSnapshot(path, frame, 1);
                else
                    using (SourceDocument.LockDocument())
                        geometry = ExternalCadPreview.Frame(SourceDocument, frame, 1);
                DisplayGeometry(geometry, geometry.Count == 0 ? "图框中没有可显示的图元" : null);
                if (FrameLayoutRangeService.HasValidRange(frame))
                {
                    var size = PaperSizeCatalog.GetSize(frame.PaperSize, frame.Extension, frame.PaperOrientation);
                    _frameView.Range = new Rect(frame.LayoutLeftMargin, frame.LayoutBottomMargin,
                        size[0] - frame.LayoutLeftMargin - frame.LayoutRightMargin,
                        size[1] - frame.LayoutBottomMargin - frame.LayoutTopMargin);
                    _frameView.InvalidateVisual();
                }
            }
            catch (Exception error)
            {
                DisplayGeometry(null, "图框预览不可用");
                _frameView.ToolTip = error.Message;
            }
        }

        private void PreviewSelection_Click(object sender, RoutedEventArgs e) => Execute(() =>
        {
            var selection = SourceDocument.Editor.GetSelection(new PromptSelectionOptions
            {
                MessageForAdding = "\n选择要预览的图框对象: "
            });
            if (selection.Status == PromptStatus.OK) CaptureNewFrame(selection.Value.GetObjectIds());
        });

        private void CaptureNewFrame(IEnumerable<ObjectId> ids)
        {
            using (var read = SourceDocument.Database.TransactionManager.StartOpenCloseTransaction())
                _newFrameParts = ExternalCadThumbnail.Capture(ids, read, frame: true);
        }

        private void ShowNewFrameGeometry()
        {
            _framePreviewTimer.Stop();
            PreviewTitle.Text = "新建图框预览";
            PreviewTitle.ToolTip = null;
            SizeInfo.ToolTip = null;
            FrameInfo.ToolTip = null;
            FrameInfo.Text = _newFrameParts == null ? "可在 CAD 中框选对象预览。" : "当前框选的图框对象";
            if (_newFrameParts == null)
            {
                PaperOutlinePreview.Visibility = PreviewVisibility.Visible;
                _frameView.Visibility = PreviewVisibility.Collapsed;
                ZoomInPreview.IsEnabled = ZoomOutPreview.IsEnabled = false;
            }
            else DisplayGeometry(_newFrameParts, _newFrameParts.Count == 0 ? "未找到可预览图元" : null);
        }

        private void DisplayGeometry(List<DetailPreviewPrimitive> parts, string message)
        {
            PaperOutlinePreview.Visibility = PreviewVisibility.Collapsed;
            _frameView.Visibility = PreviewVisibility.Visible;
            _frameView.Parts = parts;
            ZoomInPreview.IsEnabled = ZoomOutPreview.IsEnabled = parts?.Count > 0;
            _frameView.Range = Rect.Empty;
            _frameView.Error = message;
            _frameView.ToolTip = null;
            _frameView.ResetView();
            _frameView.InvalidateVisual();
        }

        private void FitPreview_Click(object sender, RoutedEventArgs e) => _frameView.ResetView();

        private void ZoomPreview_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            var delta = (string)button.Tag == "120" ? 120 : -120;
            _frameView.ZoomAt(new Point(_frameView.ActualWidth / 2, _frameView.ActualHeight / 2), delta);
        }
    }
}
