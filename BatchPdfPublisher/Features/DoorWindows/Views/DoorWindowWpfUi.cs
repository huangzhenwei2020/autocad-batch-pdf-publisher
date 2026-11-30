using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace BatchPdfPublisher.Views
{
    internal static class DoorWindowWpfUi
    {
        internal static readonly Brush Surface = DoorWindowDivisionCanvas.Brush("#192735");
        internal static readonly Brush Outline = DoorWindowDivisionCanvas.Brush("#344B5F");
        internal static readonly Brush Muted = DoorWindowDivisionCanvas.Brush("#A8BACB");
        private static readonly Brush Accent = DoorWindowDivisionCanvas.Brush("#1397FF");
        internal static readonly Style CheckStyle = MakeCheckStyle();

        internal static void Setup(Window window, string title, double width, double height, double minWidth, double minHeight)
        {
            window.Title = title;
            window.Width = Math.Min(width, SystemParameters.WorkArea.Width);
            window.Height = Math.Min(height, SystemParameters.WorkArea.Height);
            window.MinWidth = Math.Min(minWidth, window.Width);
            window.MinHeight = Math.Min(minHeight, window.Height);
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/BatchPdfPublisher;component/Features/Publishing/Views/Wpf/BppTheme.xaml", UriKind.Relative)
            });
            window.SetResourceReference(Control.BackgroundProperty, "BppCanvas");
            window.Resources[typeof(CheckBox)] = CheckStyle;
            var toolTip = new Style(typeof(ToolTip));
            toolTip.Setters.Add(new Setter(Control.BackgroundProperty, Surface));
            toolTip.Setters.Add(new Setter(Control.BorderBrushProperty, Outline));
            toolTip.Setters.Add(new Setter(Control.ForegroundProperty, DoorWindowDivisionCanvas.Brush("#E6EFF6")));
            toolTip.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
            window.Resources[typeof(ToolTip)] = toolTip;
        }

        internal static TextBlock Text(string value, double fontSize = 13, bool muted = false) => new TextBlock
        {
            Text = value, FontSize = fontSize, TextWrapping = TextWrapping.Wrap,
            Foreground = muted ? Muted : DoorWindowDivisionCanvas.Brush("#E6EFF6"),
            VerticalAlignment = VerticalAlignment.Center
        };

        internal static Button Button(string label, Action action, string icon = null, bool primary = false)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 6, 5), MinHeight = 30 };
            if (icon != null) BppIcons.SetKind(button, icon);
            if (primary) button.SetResourceReference(FrameworkElement.StyleProperty, "BppPrimary");
            button.Click += (s, e) => action();
            return button;
        }

        internal static ComboBox Combo(IEnumerable<string> items, string selected = null)
        {
            var box = new ComboBox { ItemsSource = items, MinHeight = 30, Margin = new Thickness(0, 0, 0, 5) };
            if (selected == null) box.SelectedIndex = 0;
            else box.SelectedItem = selected;
            return box;
        }

        internal static Border Card(UIElement child, Thickness? padding = null) => new Border
        {
            Child = child, Padding = padding ?? new Thickness(0), Background = Surface,
            BorderBrush = Outline, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6)
        };

        internal static Border Band(UIElement child, bool bottom = false) => new Border
        {
            Child = child, Background = Surface, BorderBrush = Outline,
            BorderThickness = bottom ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1)
        };

        private static Style MakeCheckStyle()
        {
            var style = new Style(typeof(CheckBox));
            style.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
            var row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var box = new FrameworkElementFactory(typeof(Border), "CheckBoxFace");
            box.SetValue(Border.WidthProperty, 16d);
            box.SetValue(Border.HeightProperty, 16d);
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1.4));
            box.SetValue(Border.BorderBrushProperty, Muted);
            box.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var check = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path), "CheckMark");
            var tick = Geometry.Parse("M 3,7 L 6,10 L 11,4");
            tick.Freeze();
            check.SetValue(System.Windows.Shapes.Path.DataProperty, tick);
            check.SetValue(System.Windows.Shapes.Shape.StrokeProperty, Brushes.White);
            check.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.6d);
            check.SetValue(UIElement.VisibilityProperty, Visibility.Hidden);
            box.AppendChild(check);
            row.AppendChild(box);
            var label = new FrameworkElementFactory(typeof(ContentPresenter));
            label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            label.SetBinding(FrameworkElement.MarginProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            row.AppendChild(label);
            var template = new ControlTemplate(typeof(CheckBox)) { VisualTree = row };
            var selected = new Trigger { Property = CheckBox.IsCheckedProperty, Value = true };
            selected.Setters.Add(new Setter(Border.BackgroundProperty, Accent, "CheckBoxFace"));
            selected.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "CheckBoxFace"));
            selected.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CheckMark"));
            template.Triggers.Add(selected);
            foreach (var property in new[] { UIElement.IsMouseOverProperty, UIElement.IsKeyboardFocusedProperty })
            {
                var highlight = new Trigger { Property = property, Value = true };
                highlight.Setters.Add(new Setter(Border.BorderBrushProperty, Brushes.White, "CheckBoxFace"));
                template.Triggers.Add(highlight);
            }
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .48));
            template.Triggers.Add(disabled);
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }

        internal static DockPanel Panel(string title, UIElement content, UIElement right = null, double headerHeight = double.NaN)
        {
            var panel = new DockPanel();
            var header = new DockPanel { Margin = new Thickness(12, 7, 10, 7), MinHeight = 30 };
            if (right != null) { DockPanel.SetDock(right, Dock.Right); header.Children.Add(right); }
            var label = Text(title, 14); label.FontWeight = FontWeights.SemiBold; header.Children.Add(label);
            var divider = new Border { Child = header, BorderBrush = Outline, BorderThickness = new Thickness(0, 0, 0, 1), Height = headerHeight };
            DockPanel.SetDock(divider, Dock.Top); panel.Children.Add(divider); panel.Children.Add(content);
            return panel;
        }

        internal static ScrollViewer Scroll(UIElement content) => new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        internal static TabControl Tabs()
        {
            var tabs = new TabControl { Background = Surface, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
            var style = new Style(typeof(TabItem));
            style.Setters.Add(new Setter(Control.ForegroundProperty, Muted));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Surface));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.MarginProperty, new Thickness(2, 4, 2, 4));
            border.SetValue(Border.PaddingProperty, new Thickness(12, 6, 12, 6));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            var header = new FrameworkElementFactory(typeof(ContentPresenter));
            header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            border.AppendChild(header);
            style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(TabItem)) { VisualTree = border }));
            var selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            selected.Setters.Add(new Setter(Control.BackgroundProperty, DoorWindowDivisionCanvas.Brush("#1D5786")));
            style.Triggers.Add(selected);
            tabs.ItemContainerStyle = style;
            return tabs;
        }

        internal static void Field(Panel panel, string label, Control input)
        {
            var title = Text(label, 12, true);
            title.Margin = new Thickness(0, 6, 0, 3);
            panel.Children.Add(title);
            panel.Children.Add(input);
        }

        internal static string Prompt(Window owner, string title, string label, string value)
        {
            var dialog = BppDialog.Create(title, 420, 205);
            dialog.MinHeight = 190;
            var input = new TextBox { Text = value };
            var panel = new StackPanel { Margin = new Thickness(16) };
            Field(panel, label, input);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            var cancel = Button("取消", dialog.Close); cancel.IsCancel = true;
            var ok = Button("确定", () => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; }, "Save", true);
            ok.IsDefault = true;
            buttons.Children.Add(cancel); buttons.Children.Add(ok);
            panel.Children.Add(buttons); dialog.Content = panel;
            dialog.Loaded += (s, e) => { input.Focus(); input.SelectAll(); };
            return BppDialog.Show(dialog, owner) == true ? input.Text.Trim() : null;
        }
    }
}
