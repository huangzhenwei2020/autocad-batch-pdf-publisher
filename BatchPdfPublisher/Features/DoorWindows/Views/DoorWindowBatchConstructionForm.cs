using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using static BatchPdfPublisher.Views.DoorWindowWpfUi;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowBatchConstructionForm : Window
    {
        private readonly CheckBox _applyGap = Toggle("应用安装缝"), _applyOuter = Toggle("应用外框"),
            _applyMullion = Toggle("应用分隔框"), _applyDoorType = Toggle("应用门框形式");
        private readonly CheckBox _gapEnabled = Toggle("启用", true), _outerEnabled = Toggle("启用", true),
            _mullionEnabled = Toggle("启用", true);
        private readonly TextBox _gap = new TextBox { Text = "20" }, _outer = new TextBox { Text = "50" },
            _mullion = new TextBox { Text = "50" };
        private readonly ComboBox _doorType = Combo(new[] { "N型", "口型" });
        private readonly TextBlock _message = Text("", 12, true);

        internal bool ApplyGap => _applyGap.IsChecked == true;
        internal bool GapEnabled => _gapEnabled.IsChecked == true;
        internal double Gap { get; private set; }
        internal bool ApplyOuter => _applyOuter.IsChecked == true;
        internal bool OuterEnabled => _outerEnabled.IsChecked == true;
        internal double Outer { get; private set; }
        internal bool ApplyMullion => _applyMullion.IsChecked == true;
        internal bool MullionEnabled => _mullionEnabled.IsChecked == true;
        internal double Mullion { get; private set; }
        internal bool ApplyDoorType => _applyDoorType.IsChecked == true;
        internal string DoorType => (string)_doorType.SelectedItem;

        internal DoorWindowBatchConstructionForm()
        {
            Setup(this, "批量修改门窗构造", 540, 390, 440, 345);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(Text("勾选需要批量修改的构造项。宽度以毫米计。", 13, true));
            Row(_applyGap, _gapEnabled, _gap);
            Row(_applyOuter, _outerEnabled, _outer);
            Row(_applyMullion, _mullionEnabled, _mullion);
            Row(_applyDoorType, null, _doorType);
            panel.Children.Add(_message);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(Button("取消", Close));
            buttons.Children.Add(Button("应用构造", Confirm, "Save", true));
            panel.Children.Add(buttons);
            Content = Scroll(panel);

            void Row(CheckBox apply, CheckBox enable, Control field)
            {
                var row = new Grid { Margin = new Thickness(0, 10, 0, 3) };
                foreach (var width in new[] { new GridLength(1, GridUnitType.Star), new GridLength(80), new GridLength(110) })
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
                row.Children.Add(apply);
                if (enable != null) { Grid.SetColumn(enable, 1); row.Children.Add(enable); }
                Grid.SetColumn(field, 2); row.Children.Add(field);
                panel.Children.Add(row);
                void Refresh()
                {
                    if (enable != null) enable.IsEnabled = apply.IsChecked == true;
                    field.IsEnabled = apply.IsChecked == true && (enable == null || enable.IsChecked == true);
                }
                apply.Click += (s, e) => Refresh();
                if (enable != null) enable.Click += (s, e) => Refresh();
                Refresh();
            }
        }

        private void Confirm()
        {
            if (!TrySize(_gap, 20, out var gap) || !TrySize(_outer, 50, out var outer) || !TrySize(_mullion, 50, out var mullion))
            { _message.Text = "请输入 0～500 mm 范围内的数值。"; return; }
            Gap = gap; Outer = outer; Mullion = mullion;
            DialogResult = true;
        }

        private static bool TrySize(TextBox box, double fallback, out double size)
        {
            size = fallback;
            return !box.IsEnabled || (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out size)
                && size >= 0 && size <= 500);
        }

        private static CheckBox Toggle(string label, bool enabled = false) => new CheckBox
        { Content = label, IsChecked = enabled, VerticalAlignment = VerticalAlignment.Center };
    }
}
