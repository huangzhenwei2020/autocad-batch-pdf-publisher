using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BatchPdfPublisher.Views
{
    internal sealed class ExternalCadInsertionProgress : IDisposable
    {
        private readonly object _gate = new object();
        private readonly IntPtr _owner;
        private string _phase, _name;
        private int _completed, _total;
        private bool _finished;

        internal ExternalCadInsertionProgress(IntPtr owner, string phase, string name)
        {
            _owner = owner;
            Report(phase, name, 0, 0);
            if (owner == IntPtr.Zero) return;
            // Drawing reads and cloning stay on the CAD thread. Only the progress UI runs here.
            var thread = new Thread(Show) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        internal void Report(string phase, string name, int completed, int total)
        {
            lock (_gate)
            {
                _phase = phase;
                _name = name;
                _completed = completed;
                _total = total;
            }
        }

        public void Dispose()
        {
            lock (_gate) _finished = true;
        }

        private void Show()
        {
            Thread.Sleep(180);
            lock (_gate) if (_finished) return;
            var dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                var foreground = new SolidColorBrush(Color.FromRgb(219, 235, 245));
                var heading = new TextBlock { Foreground = foreground, FontWeight = FontWeights.SemiBold, FontSize = 14 };
                var file = new TextBlock { Foreground = foreground, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 12) };
                var bar = new ProgressBar
                {
                    Height = 6, Minimum = 0, Maximum = 1, IsIndeterminate = true,
                    Foreground = new SolidColorBrush(Color.FromRgb(23, 153, 240)),
                    Background = new SolidColorBrush(Color.FromRgb(42, 62, 80))
                };
                var content = new StackPanel { Margin = new Thickness(16) };
                content.Children.Add(heading);
                content.Children.Add(file);
                content.Children.Add(bar);
                var window = new Window
                {
                    Title = "图库插入", Width = 430, SizeToContent = SizeToContent.Height,
                    Content = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(20, 34, 47)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(52, 82, 106)),
                        BorderThickness = new Thickness(1), Child = content
                    },
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false, Topmost = true,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
                bool Update()
                {
                    string phase, name;
                    int completed, total;
                    lock (_gate)
                    {
                        if (_finished) return false;
                        phase = _phase;
                        name = _name;
                        completed = _completed;
                        total = _total;
                    }
                    heading.Text = total > 1 ? phase + " · " + completed + " / " + total : phase;
                    window.Title = string.IsNullOrEmpty(name) ? heading.Text : heading.Text + " · " + name;
                    file.Text = name;
                    file.Visibility = string.IsNullOrEmpty(name) ? Visibility.Collapsed : Visibility.Visible;
                    bar.IsIndeterminate = total <= 1;
                    bar.Maximum = Math.Max(1, total);
                    bar.Value = completed;
                    return true;
                }
                timer.Tick += (sender, args) => { if (!Update()) window.Close(); };
                window.Closed += (sender, args) =>
                {
                    timer.Stop();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                };
                if (!Update()) return;
                window.Show();
                // A native owner would tie this window's creation to the busy CAD thread.
                var handle = new WindowInteropHelper(window).Handle;
                if (GetWindowRect(_owner, out var cad) && GetWindowRect(handle, out var panel))
                {
                    const uint noSizeNoZOrderNoActivate = 0x0015;
                    SetWindowPos(handle, IntPtr.Zero, (cad.Left + cad.Right - (panel.Right - panel.Left)) / 2,
                        (cad.Top + cad.Bottom - (panel.Bottom - panel.Top)) / 2, 0, 0, noSizeNoZOrderNoActivate);
                }
                timer.Start();
                Dispatcher.Run();
            }
            catch (Exception error)
            {
                // A display failure must not terminate the CAD process or interrupt an insertion.
                System.Diagnostics.Trace.TraceWarning("External CAD insertion progress: " + error.Message);
            }
            finally { if (!dispatcher.HasShutdownStarted) dispatcher.InvokeShutdown(); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
