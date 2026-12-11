using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClaudeLauncher.Dialogs;

/// <summary>"Xem chi tiết": the sync script's full output, read-only and selectable.</summary>
public static class OutputWindow
{
    public static void Show(Window owner, string title, IReadOnlyList<string> lines)
    {
        var box = new System.Windows.Controls.TextBox
        {
            Text = string.Join(Environment.NewLine, lines),
            IsReadOnly = true,
            FontSize = 12,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12),
        };
        box.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty, "MonoFont");
        box.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "PanelBrush");
        box.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextBrush");

        var w = new Window
        {
            Title = title,
            Owner = owner,
            Width = 760,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = box,
            UseLayoutRounding = true,
        };
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(w, TextRenderingMode.Grayscale);
        w.SetResourceReference(Window.BackgroundProperty, "BgBrush");
        w.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(w);
        w.Show();
        box.ScrollToEnd();
    }
}
