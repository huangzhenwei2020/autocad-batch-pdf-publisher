using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static BatchPdfPublisher.Views.DoorWindowWpfUi;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowElevationProgressForm : Window
    {
        private readonly ProgressBar _progress = new ProgressBar { Height = 12, Minimum = 0, Margin = new Thickness(0, 10, 0, 0) };
        private readonly TextBlock _message = Text("");

        internal DoorWindowElevationProgressForm(int total)
        {
            Setup(this, "生成门窗立面", 420, 145, 320, 130);
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(_message); panel.Children.Add(_progress); Content = panel;
            Report(0, total, "等待指定插入点");
        }

        internal void Report(int completed, int total, string code)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => Report(completed, total, code)));
                return;
            }
            _progress.Maximum = Math.Max(1, total);
            _progress.Value = Math.Max(0, Math.Min(total, completed));
            _message.Text = (completed <= 0 ? code : "正在生成 " + (code ?? "未编号")) + "  ·  " + completed + " / " + total;
            if (IsVisible) Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        }
    }
}
