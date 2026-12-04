using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using System;
using System.Linq;
using System.Windows;
using CadApplication = Autodesk.AutoCAD.ApplicationServices.Application;

namespace BatchPdfPublisher.Views
{
    public sealed class StairLayoutFrameInfo
    {
        public string RegistrationId { get; set; }
        public string DisplayName { get; set; }
        public double PageWidth { get; set; }
        public double PageHeight { get; set; }
        public double LeftMargin { get; set; }
        public double RightMargin { get; set; }
        public double TopMargin { get; set; }
        public double BottomMargin { get; set; }
    }

    public static class StairLayoutFrameBridge
    {
        public static FrameworkElement CreateProjectInfoPanel()
        {
            var panel = new FrameProjectTitlePanel(CadApplication.DocumentManager.MdiActiveDocument)
            {
                Margin = new Thickness(0),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 37, 49))
            };
            panel.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/BatchPdfPublisher;component/Features/Publishing/Views/Wpf/BppTheme.xaml", UriKind.Relative)
            });
            System.Windows.Documents.TextElement.SetForeground(panel, System.Windows.Media.Brushes.White);
            return panel;
        }

        public static void RefreshProjectInfo(FrameworkElement view, string frameId, string preferredScope)
        {
            var panel = (FrameProjectTitlePanel)view;
            var frame = string.IsNullOrWhiteSpace(frameId) ? null : FindFrame(frameId);
            panel.SetFrame(frame);
            if (!string.IsNullOrWhiteSpace(preferredScope)) panel.SelectScope(preferredScope);
        }

        public static object CaptureProjectInfo(FrameworkElement view)
        {
            var panel = (FrameProjectTitlePanel)view;
            var title = panel.Capture();
            panel.RememberScope();
            return title;
        }

        public static StairLayoutFrameInfo[] GetRegisteredFrames()
        {
            return new PublishPlanStore().LoadInsertionFrames()
                .Where(frame => frame != null && !string.IsNullOrWhiteSpace(frame.BlockName)
                    && FrameLayoutRangeService.HasValidRange(frame))
                .Select(frame =>
                {
                    var paper = PaperSizeCatalog.GetSize(frame.PaperSize, frame.Extension,
                        string.IsNullOrWhiteSpace(frame.PaperOrientation) ? "横向" : frame.PaperOrientation);
                    return new StairLayoutFrameInfo
                    {
                        RegistrationId = frame.RegistrationId,
                        DisplayName = frame.SelectionName,
                        PageWidth = paper[0],
                        PageHeight = paper[1],
                        LeftMargin = frame.LayoutLeftMargin,
                        RightMargin = frame.LayoutRightMargin,
                        TopMargin = frame.LayoutTopMargin,
                        BottomMargin = frame.LayoutBottomMargin
                    };
                })
                .ToArray();
        }

        public static void InsertFrames(
            string registrationId,
            int scale,
            double x,
            double y,
            double z,
            int pageCount,
            double pageGap)
            => InsertFramesWithProjectInfo(registrationId, scale, x, y, z, pageCount, pageGap, null);

        public static void InsertFramesWithProjectInfo(
            string registrationId, int scale, double x, double y, double z, int pageCount, double pageGap, object projectTitle)
        {
            var document = CadApplication.DocumentManager.MdiActiveDocument;
            if (document == null) throw new InvalidOperationException("当前没有活动图纸。");
            var frame = FindFrame(registrationId);
            if (frame == null) throw new InvalidOperationException("找不到所选登记图框，请刷新楼梯窗口后重试。");
            DetailLayoutService.InsertRegisteredFramesAt(document, frame, scale,
                new Point3d(x, y, z), pageCount, pageGap, (FrameProjectTitle)projectTitle);
        }

        private static FrameDefinition FindFrame(string registrationId) =>
            new PublishPlanStore().LoadInsertionFrames().FirstOrDefault(value => value != null
                && string.Equals(value.RegistrationId, registrationId, StringComparison.OrdinalIgnoreCase));
    }
}
