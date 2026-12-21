using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EeccStudio.Broadcast;

namespace EeccStudio;

/// <summary>
/// Replays des cultes sur YouTube, Facebook, TikTok ou Vimeo.
/// L'opérateur colle le lien du replay après le culte : EECC TV l'affiche aussitôt
/// dans « Replays », avec le logo de la plateforme, et l'ouvre dans son application.
/// </summary>
public sealed class ReplayLinksWindow : Window
{
    private static readonly Brush Surface = new SolidColorBrush(Color.FromRgb(0x23, 0x27, 0x2A));
    private static readonly Brush Field = new SolidColorBrush(Color.FromRgb(0x0D, 0x11, 0x17));
    private static readonly Brush LineBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x36, 0x3D));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0xDD, 0xDE));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x8E, 0x92, 0x97));
    private static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(0x20, 0x89, 0xE6));
    private static readonly Brush Danger = new SolidColorBrush(Color.FromRgb(0xE0, 0x32, 0x32));

    private readonly TextBox _link;
    private readonly TextBox _title;
    private readonly TextBox _speaker;
    private readonly TextBlock _detected;
    private readonly TextBlock _status;
    private readonly StackPanel _list;
    private readonly Button _publish;

    public ReplayLinksWindow(string defaultTitle, string defaultSpeaker)
    {
        Title = "Replays EECC TV — EECC Studio";
        Width = 720;
        Height = 640;
        MinWidth = 560;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x18, 0x19, 0x1C));
        FontFamily = new FontFamily("Bahnschrift, Segoe UI");
        Foreground = TextBrush;

        _link = Input("https://www.youtube.com/watch?v=…");
        _title = Input("");
        _title.Text = defaultTitle;
        _speaker = Input("");
        _speaker.Text = defaultSpeaker;
        _detected = new TextBlock { Foreground = Muted, Margin = new Thickness(0, 4, 0, 0), Text = "Collez le lien du replay." };
        _link.TextChanged += (_, _) => UpdateDetected();

        _publish = new Button
        {
            Content = "Publier dans EECC TV",
            IsDefault = true,
            Padding = new Thickness(16, 7, 16, 7),
            Background = Blue,
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
        };
        _publish.Click += async (_, _) => await PublishAsync();

        _status = new TextBlock { Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        _list = new StackPanel();

        var form = new StackPanel { Margin = new Thickness(20, 18, 20, 10) };
        form.Children.Add(new TextBlock
        {
            Text = "Replays des cultes",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
        });
        form.Children.Add(new TextBlock
        {
            Text = "Après le culte, collez ici le lien de la vidéo sur YouTube, Facebook, TikTok ou Vimeo. " +
                   "EECC TV l'affiche dans « Replays » avec le logo de la plateforme. La vidéo reste hébergée par la plateforme.",
            Foreground = Muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 14),
        });
        form.Children.Add(Label("Lien du replay"));
        form.Children.Add(_link);
        form.Children.Add(_detected);

        var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var titleBox = new StackPanel();
        titleBox.Children.Add(Label("Titre du culte"));
        titleBox.Children.Add(_title);
        var speakerBox = new StackPanel();
        speakerBox.Children.Add(Label("Orateur (facultatif)"));
        speakerBox.Children.Add(_speaker);
        Grid.SetColumn(speakerBox, 2);
        row.Children.Add(titleBox);
        row.Children.Add(speakerBox);
        form.Children.Add(row);
        form.Children.Add(new TextBlock
        {
            Text = "Les liens qui portent le même titre (YouTube et Facebook du même culte) sont regroupés.",
            Foreground = Muted,
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0),
        });
        form.Children.Add(_publish);
        form.Children.Add(_status);

        var listHeader = new TextBlock
        {
            Text = "Déjà publiés",
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(20, 8, 20, 6),
        };
        var scroller = new ScrollViewer
        {
            Content = _list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(20, 0, 20, 0),
        };
        var close = new Button
        {
            Content = "Fermer",
            IsCancel = true,
            Padding = new Thickness(16, 6, 16, 6),
            Background = Surface,
            Foreground = Brushes.White,
            BorderBrush = LineBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(20, 10, 20, 16),
        };
        close.Click += (_, _) => Close();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(listHeader, 1);
        Grid.SetRow(scroller, 2);
        Grid.SetRow(close, 3);
        root.Children.Add(form);
        root.Children.Add(listHeader);
        root.Children.Add(scroller);
        root.Children.Add(close);
        Content = root;

        Loaded += async (_, _) =>
        {
            _link.Focus();
            await RefreshAsync();
        };
    }

    private static TextBlock Label(string text) =>
        new() { Text = text, Foreground = TextBrush, Margin = new Thickness(0, 0, 0, 4) };

    private static TextBox Input(string placeholder) => new()
    {
        Padding = new Thickness(8, 6, 8, 6),
        Background = Field,
        Foreground = Brushes.White,
        BorderBrush = LineBrush,
        CaretBrush = Brushes.White,
        ToolTip = placeholder.Length > 0 ? placeholder : null,
    };

    private void UpdateDetected()
    {
        var link = _link.Text.Trim();
        if (link.Length == 0)
        {
            _detected.Text = "Collez le lien du replay.";
            _detected.Foreground = Muted;
        }
        else if (!EeccTvReplays.IsValidLink(link))
        {
            _detected.Text = "Le lien doit être complet et commencer par https://";
            _detected.Foreground = Danger;
        }
        else
        {
            _detected.Text = "Plateforme reconnue : " + EeccTvReplays.PlatformLabel(EeccTvReplays.DetectPlatform(link));
            _detected.Foreground = Muted;
        }
    }

    private async Task PublishAsync()
    {
        var link = _link.Text.Trim();
        if (!EeccTvReplays.IsValidLink(link))
        {
            UpdateDetected();
            _link.Focus();
            return;
        }

        _publish.IsEnabled = false;
        _status.Foreground = Muted;
        _status.Text = "Publication…";
        try
        {
            await EeccTvReplays.PublishAsync(link, _title.Text, _speaker.Text);
            _status.Text = "Publié. Le replay apparaît dans EECC TV, onglet « Replays ».";
            _link.Text = "";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _status.Foreground = Danger;
            _status.Text = Describe(ex);
        }
        finally
        {
            _publish.IsEnabled = true;
        }
    }

    private async Task RefreshAsync()
    {
        _list.Children.Clear();
        _list.Children.Add(new TextBlock { Text = "Chargement…", Foreground = Muted });
        try
        {
            var replays = await EeccTvReplays.ListAsync();
            _list.Children.Clear();
            if (replays.Count == 0)
            {
                _list.Children.Add(new TextBlock { Text = "Aucun replay publié pour le moment.", Foreground = Muted });
                return;
            }
            foreach (var replay in replays)
                _list.Children.Add(Row(replay));
        }
        catch (Exception ex)
        {
            _list.Children.Clear();
            _list.Children.Add(new TextBlock { Text = Describe(ex), Foreground = Danger, TextWrapping = TextWrapping.Wrap });
        }
    }

    private UIElement Row(ReplayLink replay)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = new Border
        {
            Background = PlatformBrush(replay.Platform),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 3, 6, 3),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = replay.PlatformLabel, Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold },
        };

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = replay.Title, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = replay.Date.ToLocalTime().ToString("dddd d MMMM yyyy", new System.Globalization.CultureInfo("fr-FR")),
            Foreground = Muted,
            FontSize = 12,
        });
        Grid.SetColumn(text, 1);

        var open = SmallButton("Ouvrir");
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(replay.Url) { UseShellExecute = true }); }
            catch { _status.Text = "Impossible d'ouvrir le lien dans le navigateur."; }
        };
        var remove = SmallButton("Retirer");
        remove.Foreground = Danger;
        remove.Click += async (_, _) =>
        {
            var answer = MessageBox.Show(this,
                $"Retirer « {replay.Title} » ({replay.PlatformLabel}) d'EECC TV ?\nLa vidéo n'est pas supprimée de {replay.PlatformLabel}.",
                "Retirer le replay", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;
            try
            {
                await EeccTvReplays.DeleteAsync(replay.Id);
                _status.Foreground = Muted;
                _status.Text = "Replay retiré d'EECC TV.";
                await RefreshAsync();
            }
            catch (Exception ex)
            {
                _status.Foreground = Danger;
                _status.Text = Describe(ex);
            }
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(open);
        actions.Children.Add(remove);
        Grid.SetColumn(actions, 2);

        grid.Children.Add(badge);
        grid.Children.Add(text);
        grid.Children.Add(actions);
        return new Border
        {
            Background = Surface,
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8, 10, 8),
            Child = grid,
        };
    }

    private static Button SmallButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(10, 4, 10, 4),
        Margin = new Thickness(6, 0, 0, 0),
        Background = new SolidColorBrush(Color.FromRgb(0x36, 0x39, 0x3F)),
        Foreground = Brushes.White,
        BorderBrush = LineBrush,
    };

    private static Brush PlatformBrush(string platform) => platform switch
    {
        "youtube" => new SolidColorBrush(Color.FromRgb(0xFF, 0x00, 0x00)),
        "facebook" => new SolidColorBrush(Color.FromRgb(0x18, 0x77, 0xF2)),
        "tiktok" => new SolidColorBrush(Color.FromRgb(0x01, 0x01, 0x01)),
        "vimeo" => new SolidColorBrush(Color.FromRgb(0x1A, 0xB7, 0xEA)),
        _ => Blue,
    };

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException or TaskCanceledException => "Pas de connexion Internet : vérifiez le réseau de la régie.",
        _ => ex.Message,
    };
}
