using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EeccStudio;

/// <summary>Petite fenêtre de saisie d'un texte (nom de modèle…), aux couleurs de la régie.</summary>
public sealed class PromptWindow : Window
{
    private readonly TextBox _input;

    private PromptWindow(string title, string label, string initial)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x15, 0x1C));
        FontFamily = new FontFamily("Bahnschrift, Segoe UI");

        var border = new SolidColorBrush(Color.FromRgb(0x30, 0x36, 0x3D));
        _input = new TextBox
        {
            Text = initial,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 6, 0, 14),
            Background = new SolidColorBrush(Color.FromRgb(0x0D, 0x11, 0x17)),
            Foreground = Brushes.White,
            BorderBrush = border,
        };
        var ok = new Button
        {
            Content = "Enregistrer",
            IsDefault = true,
            Padding = new Thickness(16, 6, 16, 6),
            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x89, 0xE6)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
        };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button
        {
            Content = "Annuler",
            IsCancel = true,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x21, 0x28)),
            Foreground = Brushes.White,
            BorderBrush = border,
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xD9)) });
        root.Children.Add(_input);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) =>
        {
            _input.Focus();
            _input.SelectAll();
        };
    }

    /// <summary>Renvoie le texte saisi, ou null si l'utilisateur annule.</summary>
    public static string? Ask(Window owner, string title, string label, string initial = "")
    {
        var window = new PromptWindow(title, label, initial) { Owner = owner };
        return window.ShowDialog() == true ? window._input.Text : null;
    }
}
