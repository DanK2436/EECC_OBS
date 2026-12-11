using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EeccStudio;

public sealed record CmsMetadataInput(string Title, string Speaker, string Theme, string ScriptureRefs);

/// <summary>
/// Fenêtre légère et sombre de saisie des métadonnées avant publication sur Supabase.
/// </summary>
public static class CmsMetadataPrompt
{
    public static CmsMetadataInput? Show(
        Window owner,
        string dialogTitle,
        string defaultTitle,
        string defaultSpeaker = "Pasteur Principal",
        string defaultTheme = "",
        string defaultScripture = "",
        bool showScriptureAndTheme = true)
    {
        var win = new Window
        {
            Title = dialogTitle,
            Owner = owner,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x15, 0x1C)),
            Foreground = Brushes.White,
        };

        var root = new StackPanel { Margin = new Thickness(20) };

        TextBox AddField(string label, string initial, bool multiline = false)
        {
            root.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4),
            });
            var tb = new TextBox
            {
                Text = initial,
                Margin = new Thickness(0, 0, 0, 12),
                Padding = new Thickness(8, 6, 8, 6),
                AcceptsReturn = multiline,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                Height = multiline ? 82 : double.NaN,
            };
            root.Children.Add(tb);
            return tb;
        }

        var txtTitle = AddField("Titre :", defaultTitle);
        var txtSpeaker = AddField("Orateur / Auteur :", defaultSpeaker);
        TextBox? txtTheme = showScriptureAndTheme ? AddField("Thème / Description :", defaultTheme, multiline: true) : null;
        TextBox? txtRefs = showScriptureAndTheme ? AddField("Références bibliques (optionnel) :", defaultScripture) : null;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var btnCancel = new Button
        {
            Content = "Annuler",
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Color.FromRgb(0x21, 0x26, 0x2D)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(1),
        };
        btnCancel.Click += (_, _) => { win.DialogResult = false; win.Close(); };

        var btnOk = new Button
        {
            Content = "Publier sur EECC TV",
            Padding = new Thickness(16, 7, 16, 7),
            Background = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            Foreground = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
            FontWeight = FontWeights.Bold,
            BorderThickness = new Thickness(0),
        };
        btnOk.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(txtTitle.Text))
            {
                MessageBox.Show("Veuillez saisir un titre.", dialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            win.DialogResult = true;
            win.Close();
        };

        buttons.Children.Add(btnCancel);
        buttons.Children.Add(btnOk);
        root.Children.Add(buttons);
        win.Content = root;

        if (win.ShowDialog() != true)
            return null;

        return new CmsMetadataInput(
            txtTitle.Text.Trim(),
            string.IsNullOrWhiteSpace(txtSpeaker.Text) ? "Pasteur Principal" : txtSpeaker.Text.Trim(),
            txtTheme?.Text.Trim() ?? "",
            txtRefs?.Text.Trim() ?? "");
    }
}
