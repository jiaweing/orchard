using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orchard.Core.Devices;
using Orchard.Core.Drivers;
using Orchard.Core.Gestures;
using Orchard.Core.Settings;
using Orchard.Platform;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ShapePath = System.Windows.Shapes.Path;
using TextBox = System.Windows.Controls.TextBox;
using WpfApplication = System.Windows.Application;

namespace Orchard.UI;

/// <summary>The settings window's building blocks: text, buttons, switches, cards and rows in the Theme.xaml styles.</summary>
internal sealed partial class SettingsWindow
{
    private static Style St(string key)
    {
        Theme.EnsureLoaded();
        return (Style)WpfApplication.Current.FindResource(key);
    }

    private static TextBlock Text(string text, string style)
    {
        Theme.EnsureLoaded();
        return new TextBlock { Text = text, Style = St(style) };
    }

    private static Button Btn(string text, string style)
    {
        Theme.EnsureLoaded();
        var button = new Button { Content = text, Style = St(style) };

        // A recent step for error reports (AppLog): which button, never what was typed.
        button.Click += (_, _) => AppLog.Step("Clicked " + text);
        return button;
    }

    private static ComboBox Select(double width)
    {
        Theme.EnsureLoaded();
        return new ComboBox { Style = St("Select"), Width = width };
    }

    private static ToggleButton Switch() => new() { Style = St("Switch") };

    private static FrameworkElement Icon24(string data, double size)
    {
        var path = new ShapePath
        {
            Data = Geometry.Parse(data),
            StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg");
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>A scrolling page: title, one line of description, then the content.</summary>
    private static FrameworkElement Page(string title, string description, params UIElement[] content)
    {
        var stack = new StackPanel { Margin = new Thickness(28, 22, 20, 28) };
        stack.Children.Add(Text(title, "H1"));
        stack.Children.Add(Text(description, "Desc"));
        foreach (UIElement e in content)
        {
            stack.Children.Add(e);
        }

        // The content column grows to 760 and then stays left, so rows do not stretch across a wide window.
        var column = new Grid();
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 760 });
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.0001, GridUnitType.Star) });
        column.Children.Add(stack);
        return new ScrollViewer { Content = column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static TextBlock Section(string text) => Text(text, "Section");

    private static TextBlock Note(string text)
    {
        TextBlock t = Text(text, "Hint");
        t.Margin = new Thickness(4, 10, 4, 0);
        return t;
    }

    /// <summary>A group of rows on a soft fill. Rows are separated by spacing, never by lines.</summary>
    private static Border Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        foreach (UIElement r in rows)
        {
            stack.Children.Add(r);
        }

        return CardAround(stack);
    }

    private static Border CardAround(UIElement child)
    {
        // The fill and its light-only shadow sit on their own layer, so the shadow never touches the text.
        var fill = new Border { CornerRadius = new CornerRadius(22) };
        fill.SetResourceReference(Border.BackgroundProperty, "Card");
        fill.SetResourceReference(UIElement.EffectProperty, "CardShadow");
        var layers = new Grid();
        layers.Children.Add(fill);
        layers.Children.Add(new Border { Padding = new Thickness(0, 8, 0, 8), Child = child });
        return new Border { Child = layers };
    }

    /// <summary>Label and optional hint on the left, the control on the right.</summary>
    private static Grid Row(string label, string? hint, FrameworkElement control)
    {
        var grid = new Grid { Margin = new Thickness(20, 8, 20, 8), MinHeight = 36 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(label, "Body"));
        if (hint is not null)
        {
            text.Children.Add(Text(hint, "Hint"));
        }

        control.Margin = new Thickness(20, 0, 0, 0);
        Grid.SetColumn(control, 1);
        AutomationProperties.SetName(control, label);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>
    /// A row with a switch. A click on the row (press and release on it) flips it. A release alone does not:
    /// a press that began elsewhere (another control, a closing drop-down or dialog, a window drag) must never
    /// change a setting such as "Pause Orchard".
    /// </summary>
    private static Grid SwitchRow(string label, string? hint, ToggleButton toggle)
    {
        Grid row = Row(label, hint, toggle);
        row.Background = System.Windows.Media.Brushes.Transparent;
        row.Cursor = Cursors.Hand;
        bool pressed = false;
        row.MouseLeftButtonDown += (_, _) => pressed = true; // the switch itself handles its own clicks
        row.MouseLeave += (_, _) => pressed = false;
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (pressed && toggle.IsEnabled)
            {
                toggle.IsChecked = toggle.IsChecked != true;
            }

            pressed = false;
        };
        return row;
    }

    private Grid Check(string label, string? hint, Func<bool> get, Action<bool> set)
    {
        ToggleButton toggle = Switch();
        refreshers.Add(() => toggle.IsChecked = get());
        void OnChanged(object sender, RoutedEventArgs e) => Changed(() =>
        {
            set(toggle.IsChecked == true);
            AppLog.Step($"{label}: {(toggle.IsChecked == true ? "on" : "off")}");
        });
        toggle.Checked += OnChanged;
        toggle.Unchecked += OnChanged;
        return SwitchRow(label, hint, toggle);
    }

    private ComboBox EnumSelect<T>(IReadOnlyList<(T Value, string Text)> items, Func<T> get, Action<T> set, double width)
        where T : struct, Enum
    {
        ComboBox box = Select(width);
        foreach ((T _, string text) in items)
        {
            box.Items.Add(text);
        }

        refreshers.Add(() =>
        {
            T current = get();
            box.SelectedIndex = Math.Max(0, items.ToList().FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, current)));
        });
        box.SelectionChanged += (_, _) => Changed(() =>
        {
            (T value, string text) = items[Math.Max(0, box.SelectedIndex)];
            set(value);
            AppLog.Step($"{AutomationProperties.GetName(box)}: {text}");
        });
        return box;
    }

    private static StackPanel Buttons(params UIElement[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (UIElement b in buttons)
        {
            if (panel.Children.Count > 0 && b is FrameworkElement f)
            {
                f.Margin = new Thickness(8, 0, 0, 0);
            }

            panel.Children.Add(b);
        }

        return panel;
    }

    private static Hyperlink Link(string text, string uri)
    {
        var link = new Hyperlink(new Run(text));
        link.Click += (_, _) => OpenUri(uri);
        return link;
    }

    private void Changed(Action apply)
    {
        if (loading)
        {
            return;
        }

        apply();
        app.SaveSettings();
    }

    private static void OpenUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Nothing registered for the URI.
        }
    }

    private static TextBlock Paragraph(string text)
    {
        TextBlock t = Text(text, "Body");
        t.Margin = new Thickness(20, 10, 20, 10);
        return t;
    }

    private static FrameworkElement Spacer(double height) => new Border { Height = height };

    private static T WithMargin<T>(T element, Thickness margin)
        where T : FrameworkElement
    {
        element.Margin = margin;
        return element;
    }
}
