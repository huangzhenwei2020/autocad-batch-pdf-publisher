using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using static BatchPdfPublisher.Views.DoorWindowWpfUi;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowOpeningDialog
    {
        internal enum Result { Cancel, Pick, EditDivision }

        private string _code, _type, _width, _height, _scaleText;
        private bool _keepCorner;
        internal string Code => _code.Trim();
        internal string Type => _type;
        internal double Width { get; private set; }
        internal double Height { get; private set; }
        internal int DrawingScale { get; private set; }
        internal DoorWindowElevationInsertionService.OpeningRange Range { get; private set; }

        internal DoorWindowOpeningDialog(DoorWindowScheduleItem row, DoorWindowElevationInsertionService.OpeningRange range, int? drawingScale = null)
        {
            _code = row?.Code ?? "";
            _type = row?.ElevationType ?? "普通窗";
            _width = row == null ? "" : Display(row.Width);
            _height = row == null ? "" : Display(row.Height);
            Range = range;
            if (row == null && range != null) SetRange(range);
            _keepCorner = range != null;
            _scaleText = drawingScale?.ToString(CultureInfo.CurrentCulture);
        }

        internal void SetRange(DoorWindowElevationInsertionService.OpeningRange range)
        {
            Range = range;
            _width = Display(range.Width);
            _height = Display(range.Height);
            _keepCorner = false;
        }

        internal Result Show(Window owner, string[] types, bool existingRow)
        {
            var window = new Window { ResizeMode = ResizeMode.NoResize };
            var direct = _scaleText != null;
            Setup(window, direct ? "框选新建门窗" : existingRow ? "修改洞口尺寸" : "新建门窗", 510, direct ? 434 : 376, 480, 362);
            var body = new StackPanel { Margin = new Thickness(16) };
            window.Content = Scroll(body);
            var code = Input(_code, "门窗编号");
            var type = Combo(types, _type);
            AutomationProperties.SetName(type, "门窗类型");
            Field(body, "门窗编号（可自动编号）", code);
            Field(body, "门窗类型", type);

            var dimensions = new Grid();
            dimensions.ColumnDefinitions.Add(new ColumnDefinition());
            dimensions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            dimensions.ColumnDefinitions.Add(new ColumnDefinition());
            var width = Input(_width, "洞口宽度 mm");
            var height = Input(_height, "洞口高度 mm");
            AddDimension(width, "洞口宽度 mm", 0);
            AddDimension(height, "洞口高度 mm", 2);
            body.Children.Add(dimensions);
            var scale = direct ? Input(_scaleText, "出图比例") : null;
            if (direct) Field(body, "出图比例 1:", scale);

            var status = Text("", 12);
            var result = Result.Cancel;
            var acknowledge = new CheckBox { Content = "按输入尺寸生成，保留框选左下角", IsChecked = _keepCorner };
            var source = Text("", 12, true);
            var sourceLine = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var pick = Button(Range == null ? "框选尺寸" : "重新框选", () => Accept(Result.Pick), "Select");
            DockPanel.SetDock(pick, Dock.Right);
            sourceLine.Children.Add(pick);
            sourceLine.Children.Add(source);
            body.Children.Add(sourceLine);

            body.Children.Add(acknowledge);
            width.TextChanged += DimensionsChanged;
            height.TextChanged += DimensionsChanged;
            RefreshRange();

            body.Children.Add(status);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0) };
            var cancel = Button("取消", window.Close);
            cancel.IsCancel = true;
            var edit = Button("编辑分格", () => Accept(Result.EditDivision), "Frame", true);
            edit.IsDefault = true;
            buttons.Children.Add(cancel);
            buttons.Children.Add(edit);
            body.Children.Add(buttons);
            return BppDialog.Show(window, owner) == true ? result : Result.Cancel;

            void AddDimension(TextBox input, string caption, int column)
            {
                var field = new StackPanel();
                Field(field, caption, input);
                Grid.SetColumn(field, column);
                dimensions.Children.Add(field);
            }

            void DimensionsChanged(object sender, TextChangedEventArgs args)
            {
                acknowledge.IsChecked = false;
                RefreshRange();
            }

            void RefreshRange()
            {
                source.Text = Range == null ? "手输尺寸后，在 CAD 中点选放置位置。" : "框选洞口 " + Display(Range.Width) + " × " + Display(Range.Height) + " mm";
                acknowledge.Visibility = Range != null && TrySize(width.Text, out var w) && TrySize(height.Text, out var h)
                    && !Range.Matches(w, h) ? Visibility.Visible : Visibility.Collapsed;
            }

            void Accept(Result choice)
            {
                if (choice == Result.EditDivision)
                {
                    if (!TrySize(width.Text, out var w) || !TrySize(height.Text, out var h))
                    { status.Text = "请输入有效的洞口宽高（1–1,000,000 mm）。"; return; }
                    if (type.SelectedItem == null)
                    { status.Text = "请选择门窗类型。"; return; }
                    if (acknowledge.Visibility == Visibility.Visible && acknowledge.IsChecked != true)
                    { status.Text = "宽高已改动，请重新框选或确认沿用原左下角。"; return; }
                    if (direct)
                    {
                        if (!TryDrawingScale(scale.Text, out var denominator))
                        { status.Text = "请输入 1–10000 范围内的出图比例。"; return; }
                        DrawingScale = denominator;
                    }
                    Width = w;
                    Height = h;
                }
                _code = code.Text;
                _type = (string)type.SelectedItem ?? _type;
                _width = width.Text;
                _height = height.Text;
                if (direct) _scaleText = scale.Text;
                _keepCorner = acknowledge.IsChecked == true;
                result = choice;
                window.DialogResult = true;
            }
        }

        private static TextBox Input(string text, string label)
        {
            var input = new TextBox { Text = text, Margin = new Thickness(0, 0, 0, 4) };
            AutomationProperties.SetName(input, label);
            return input;
        }

        internal static bool TrySize(string text, out double value) =>
            (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            && value >= 1 && value <= 1000000;

        internal static bool TryDrawingScale(string text, out int value)
        {
            var normalized = (text ?? string.Empty).Trim().Replace('：', ':');
            return int.TryParse(normalized.Substring(normalized.LastIndexOf(':') + 1), out value) && value >= 1 && value <= 10000;
        }

        private static string Display(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
    }
}
