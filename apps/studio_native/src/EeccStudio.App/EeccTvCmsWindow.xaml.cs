using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using EeccStudio.Broadcast;
using EeccStudio.Core.Cms;
using EeccStudio.Core.Network;
using Microsoft.Win32;

namespace EeccStudio
{
    public partial class EeccTvCmsWindow : Window
    {
        private readonly EeccTvCmsService _cmsService;
        private readonly BatchPhotoUploader _batchUploader;
        private CancellationTokenSource? _batchCts;
        private readonly DispatcherTimer _captionTimer;
        private bool _captionReady;

        public CameraServer? StudioServer { get; set; }

        public class PodcastDisplay : PodcastItem
        {
            public string IsPublishedText => IsPublished ? "🟢 Visible sur EECC TV" : "🟡 Masqué (Brouillon)";
            public string DateFormatted => Date.ToString("dd/MM/yyyy");
            public string DurationFormatted => TimeSpan.FromSeconds(DurationSeconds).ToString(@"mm\:ss");
        }

        public class AudioSummaryDisplay : AudioSummaryItem
        {
            public string IsPublishedText => IsPublished ? "🟢 Visible sur EECC TV" : "🟡 Masqué (Brouillon)";
            public string DateFormatted => Date.ToString("dd/MM/yyyy");
            public string DurationFormatted => TimeSpan.FromSeconds(DurationSeconds).ToString(@"mm\:ss");
        }

        public class ShortVideoDisplay : ShortVideoItem
        {
            public string IsPublishedText => IsPublished ? "🟢 Visible sur EECC TV" : "🟡 Masqué (Brouillon)";
            public string DateFormatted => Date.ToString("dd/MM/yyyy");
            public string DurationFormatted => TimeSpan.FromSeconds(DurationSeconds).ToString(@"mm\:ss");
        }

        public class SermonTextDisplay : SermonTextItem
        {
            public string IsPublishedText => IsPublished ? "🟢 Visible sur EECC TV" : "🟡 Masqué (Brouillon)";
            public string DateFormatted => Date.ToString("dd/MM/yyyy");
        }

        public class BannerDisplay : BannerItem
        {
            public string IsPublishedText => IsPublished ? "🟢 Visible sur EECC TV" : "🟡 Masqué (Brouillon)";
        }

        public class PhotoAlbumDisplay : PhotoAlbumItem
        {
            public string IsPublishedText => IsPublished ? "🟢 Visible sur EECC TV" : "🟡 Masqué (Brouillon)";
            public string DateFormatted => Date.ToString("dd/MM/yyyy");
            public string PhotoCountFormatted => $"{PhotoCount} photo(s)";
        }

        private readonly ObservableCollection<PodcastDisplay> _podcasts = new();
        private readonly ObservableCollection<AudioSummaryDisplay> _audioSummaries = new();
        private readonly ObservableCollection<ShortVideoDisplay> _shortVideos = new();
        private readonly ObservableCollection<SermonTextDisplay> _sermonTexts = new();
        private readonly ObservableCollection<BannerDisplay> _banners = new();
        private readonly ObservableCollection<PhotoAlbumDisplay> _albums = new();

        public EeccTvCmsWindow(EeccTvCmsService? cmsService = null)
        {
            InitializeComponent();
            _cmsService = cmsService ?? EeccTvCmsService.ForStudio();
            _batchUploader = new BatchPhotoUploader(_cmsService, maxConcurrency: 4);

            GridPodcasts.ItemsSource = _podcasts;
            GridAudioSummaries.ItemsSource = _audioSummaries;
            GridShortVideos.ItemsSource = _shortVideos;
            GridSermonTexts.ItemsSource = _sermonTexts;
            GridBanners.ItemsSource = _banners;
            GridAlbums.ItemsSource = _albums;

            _captionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _captionTimer.Tick += async (_, _) =>
            {
                _captionTimer.Stop();
                var server = StudioServer;
                if (server == null) return;
                server.ProgramTitle = TxtLiveTitle.Text.Trim();
                server.Speaker = TxtLiveSpeaker.Text.Trim();
                try
                {
                    await EeccTvCatalog.UpdateCaptionAsync(server.ProgramTitle, server.Speaker, server.Theme);
                }
                catch
                {
                    // Le texte local reste affiché en attendant la connexion.
                }
            };

            Loaded += async (_, _) =>
            {
                var server = StudioServer;
                TxtLiveTitle.Text = server?.ProgramTitle ?? "Culte EECC";
                TxtLiveSpeaker.Text = server?.Speaker ?? "";
                _captionReady = true;
                TxtLiveUrl.Text = PublicProgramRelay.PlaybackUrl;
                await LoadAllDataAsync();
            };
        }

        private void LiveCaption_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (!_captionReady) return;
            _captionTimer.Stop();
            _captionTimer.Start();
        }

        private async void BtnPublishLive_Click(object sender, RoutedEventArgs e)
        {
            var url = TxtLiveUrl.Text.Trim();
            if (url.Length == 0)
                url = PublicProgramRelay.PlaybackUrl;

            try
            {
                StudioServer?.StartStreaming();
                TxtLiveState.Text = "Publication…";
                TxtLiveState.Foreground = System.Windows.Media.Brushes.White;
                var localPort = StudioServer?.ListeningPort > 0 ? StudioServer.ListeningPort : (StudioServer?.Port ?? 8089);
                var message = await EeccTvCatalog.PublishLiveAsync(
                    url,
                    TxtLiveTitle.Text.Trim(),
                    TxtLiveSpeaker.Text.Trim(),
                    localPort: localPort);
                TxtLiveResult.Text = message;
                var ok = message.Contains("publié", StringComparison.OrdinalIgnoreCase);
                TxtLiveState.Text = ok ? "En direct" : "À vérifier";
                TxtLiveState.Foreground = ok
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE0, 0x32, 0x32))
                    : System.Windows.Media.Brushes.Goldenrod;
                TxtGlobalStatus.Text = message;
            }
            catch (Exception ex)
            {
                var msg = NetworkErrorHelper.FormatMessage(ex);
                TxtLiveResult.Text = msg;
                TxtGlobalStatus.Text = msg;
                MessageBox.Show(msg, "Direct EECC TV", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void BtnEndLive_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                StudioServer?.StopStreaming();
                var message = await EeccTvCatalog.EndLiveAsync() ?? "Le direct est terminé.";
                TxtLiveResult.Text = message;
                TxtLiveState.Text = "Hors ligne";
                TxtLiveState.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8E, 0x92, 0x97));
                TxtGlobalStatus.Text = message;
            }
            catch (Exception ex)
            {
                var msg = NetworkErrorHelper.FormatMessage(ex);
                TxtLiveResult.Text = msg;
                TxtGlobalStatus.Text = msg;
                MessageBox.Show(msg, "Fin du Direct", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task LoadAllDataAsync()
        {
            try
            {
                TxtGlobalStatus.Text = "Chargement des contenus depuis Supabase...";

                var pods = await _cmsService.GetPodcastsAsync();
                _podcasts.Clear();
                foreach (var p in pods)
                {
                    _podcasts.Add(new PodcastDisplay
                    {
                        Id = p.Id,
                        Title = p.Title,
                        Speaker = p.Speaker,
                        Date = p.Date,
                        Theme = p.Theme,
                        ScriptureRefs = p.ScriptureRefs,
                        AudioUrl = p.AudioUrl,
                        DurationSeconds = p.DurationSeconds,
                        IsPublished = p.IsPublished
                    });
                }
                TxtPodcastCount.Text = $"{_podcasts.Count} épisode(s)";

                var audios = await _cmsService.GetAudioSummariesAsync();
                _audioSummaries.Clear();
                foreach (var a in audios)
                {
                    _audioSummaries.Add(new AudioSummaryDisplay
                    {
                        Id = a.Id,
                        Title = a.Title,
                        Speaker = a.Speaker,
                        Date = a.Date,
                        Description = a.Description,
                        AudioUrl = a.AudioUrl,
                        DurationSeconds = a.DurationSeconds,
                        IsPublished = a.IsPublished
                    });
                }
                TxtAudioSummaryCount.Text = $"{_audioSummaries.Count} capsule(s)";

                var shorts = await _cmsService.GetShortVideosAsync();
                _shortVideos.Clear();
                foreach (var v in shorts)
                {
                    _shortVideos.Add(new ShortVideoDisplay
                    {
                        Id = v.Id,
                        Title = v.Title,
                        Speaker = v.Speaker,
                        Date = v.Date,
                        Description = v.Description,
                        VideoUrl = v.VideoUrl,
                        DurationSeconds = v.DurationSeconds,
                        AspectRatio = v.AspectRatio,
                        IsPublished = v.IsPublished
                    });
                }
                TxtShortVideoCount.Text = $"{_shortVideos.Count} clip(s)";

                var texts = await _cmsService.GetSermonTextsAsync();
                _sermonTexts.Clear();
                foreach (var t in texts)
                {
                    _sermonTexts.Add(new SermonTextDisplay
                    {
                        Id = t.Id,
                        Title = t.Title,
                        Speaker = t.Speaker,
                        Date = t.Date,
                        Theme = t.Theme,
                        ScriptureRefs = t.ScriptureRefs,
                        Summary = t.Summary,
                        KeyPoints = t.KeyPoints,
                        IsPublished = t.IsPublished
                    });
                }
                TxtSermonTextCount.Text = $"{_sermonTexts.Count} résumé(s)";

                var banners = await _cmsService.GetBannersAsync();
                _banners.Clear();
                foreach (var b in banners)
                {
                    _banners.Add(new BannerDisplay
                    {
                        Id = b.Id,
                        Title = b.Title,
                        Subtitle = b.Subtitle,
                        ImageUrl = b.ImageUrl,
                        DisplayOrder = b.DisplayOrder,
                        IsPublished = b.IsPublished
                    });
                }
                TxtBannerCount.Text = $"{_banners.Count} affiche(s)";

                var albums = await _cmsService.GetPhotoAlbumsAsync();
                _albums.Clear();
                foreach (var alb in albums)
                {
                    _albums.Add(new PhotoAlbumDisplay
                    {
                        Id = alb.Id,
                        Title = alb.Title,
                        Date = alb.Date,
                        Description = alb.Description,
                        PhotoCount = alb.PhotoCount,
                        IsPublished = alb.IsPublished
                    });
                }
                TxtAlbumCount.Text = $"{_albums.Count} album(s)";

                TxtGlobalStatus.Text = "Contenus synchronisés avec Supabase.";
            }
            catch (Exception ex)
            {
                var msg = NetworkErrorHelper.FormatMessage(ex);
                TxtGlobalStatus.Text = msg;
            }
        }

        private async void BtnRefreshAll_Click(object sender, RoutedEventArgs e) => await LoadAllDataAsync();

        private static string BuildRemotePath(string folder, string localPath)
        {
            var ext = Path.GetExtension(localPath);
            var safeName = Path.GetFileNameWithoutExtension(localPath)
                .Replace(" ", "-")
                .Replace("'", "");
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "media";
            return $"{DateTime.UtcNow:yyyy/MM}/{Guid.NewGuid():N}_{safeName}{ext}";
        }

        private void HandleActionError(Exception ex, string context)
        {
            var msg = NetworkErrorHelper.FormatMessage(ex, context);
            TxtGlobalStatus.Text = msg;
            MessageBox.Show(msg, "EECC TV — Publication", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        #region Actions Podcasts
        private async void BtnNewPodcast_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Title = "Sélectionner l'enregistrement audio du Culte (MP3 / M4A / WAV / OGG)",
                Filter = "Fichiers Audio (*.mp3;*.m4a;*.aac;*.wav;*.ogg)|*.mp3;*.m4a;*.aac;*.wav;*.ogg"
            };
            if (ofd.ShowDialog() != true) return;

            var meta = CmsMetadataPrompt.Show(
                this,
                "Nouveau Podcast EECC TV",
                Path.GetFileNameWithoutExtension(ofd.FileName),
                StudioServer?.Speaker ?? "Pasteur Principal",
                StudioServer?.Theme ?? "Message du culte");
            if (meta == null) return;

            try
            {
                TxtGlobalStatus.Text = "Téléversement du podcast vers Supabase Storage...";
                var remotePath = BuildRemotePath("podcasts", ofd.FileName);
                var publicUrl = await _cmsService.UploadMediaFileAsync("podcasts", remotePath, ofd.FileName);

                var newPodcast = new PodcastItem
                {
                    Title = meta.Title,
                    Speaker = meta.Speaker,
                    Theme = meta.Theme,
                    ScriptureRefs = meta.ScriptureRefs,
                    Date = DateTime.Today,
                    AudioUrl = publicUrl,
                    StoragePath = remotePath,
                    DurationSeconds = 1800,
                    IsPublished = true
                };

                await _cmsService.SavePodcastAsync(newPodcast);
                await LoadAllDataAsync();
                MessageBox.Show($"Le podcast '{newPodcast.Title}' a été téléversé et publié sur EECC TV !", "Podcast Publié", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { HandleActionError(ex, "Publication podcast"); }
        }

        private async void BtnTogglePodcast_Click(object sender, RoutedEventArgs e)
        {
            if (GridPodcasts.SelectedItem is not PodcastDisplay selected)
            {
                MessageBox.Show("Veuillez sélectionner un podcast dans la liste.", "Sélection Requise", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                await _cmsService.TogglePodcastVisibilityAsync(selected.Id, !selected.IsPublished);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Visibilité podcast"); }
        }

        private async void BtnDeletePodcast_Click(object sender, RoutedEventArgs e)
        {
            if (GridPodcasts.SelectedItem is not PodcastDisplay selected) return;
            if (MessageBox.Show($"Supprimer définitivement '{selected.Title}' ?", "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                await _cmsService.DeletePodcastAsync(selected.Id);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Suppression podcast"); }
        }
        #endregion

        #region Actions Résumés Audios
        private async void BtnNewAudioSummary_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Title = "Sélectionner la capsule audio courte",
                Filter = "Fichiers Audio (*.mp3;*.m4a;*.aac;*.wav;*.ogg)|*.mp3;*.m4a;*.aac;*.wav;*.ogg"
            };
            if (ofd.ShowDialog() != true) return;

            var meta = CmsMetadataPrompt.Show(
                this,
                "Nouvelle Capsule Audio",
                Path.GetFileNameWithoutExtension(ofd.FileName),
                StudioServer?.Speaker ?? "Pasteur Principal",
                "Extrait spirituel EECC TV");
            if (meta == null) return;

            try
            {
                TxtGlobalStatus.Text = "Téléversement de la capsule audio vers Supabase Storage...";
                var remotePath = BuildRemotePath("audio-summaries", ofd.FileName);
                var publicUrl = await _cmsService.UploadMediaFileAsync("audio-summaries", remotePath, ofd.FileName);

                var newAudio = new AudioSummaryItem
                {
                    Title = meta.Title,
                    Speaker = meta.Speaker,
                    Description = meta.Theme,
                    Date = DateTime.Today,
                    AudioUrl = publicUrl,
                    StoragePath = remotePath,
                    DurationSeconds = 180,
                    IsPublished = true
                };

                await _cmsService.SaveAudioSummaryAsync(newAudio);
                await LoadAllDataAsync();
                MessageBox.Show($"La capsule audio '{newAudio.Title}' est en ligne !", "Capsule Publiée", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { HandleActionError(ex, "Publication capsule audio"); }
        }

        private async void BtnToggleAudioSummary_Click(object sender, RoutedEventArgs e)
        {
            if (GridAudioSummaries.SelectedItem is not AudioSummaryDisplay selected) return;
            try
            {
                await _cmsService.ToggleAudioSummaryVisibilityAsync(selected.Id, !selected.IsPublished);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Visibilité capsule"); }
        }

        private async void BtnDeleteAudioSummary_Click(object sender, RoutedEventArgs e)
        {
            if (GridAudioSummaries.SelectedItem is not AudioSummaryDisplay selected) return;
            if (MessageBox.Show($"Supprimer définitivement la capsule '{selected.Title}' ?", "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                await _cmsService.DeleteAudioSummaryAsync(selected.Id);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Suppression capsule"); }
        }
        #endregion

        #region Actions Petites Vidéos (Shorts)
        private async void BtnNewShortVideo_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Title = "Sélectionner la courte vidéo (Short / Reel)",
                Filter = "Fichiers Vidéo (*.mp4;*.webm;*.mov)|*.mp4;*.webm;*.mov"
            };
            if (ofd.ShowDialog() != true) return;

            var meta = CmsMetadataPrompt.Show(
                this,
                "Nouveau Clip / Short Vidéo",
                Path.GetFileNameWithoutExtension(ofd.FileName),
                StudioServer?.Speaker ?? "Chorale EECC",
                "Moment fort du culte");
            if (meta == null) return;

            try
            {
                TxtGlobalStatus.Text = "Téléversement de la vidéo vers Supabase Storage...";
                var remotePath = BuildRemotePath("short-videos", ofd.FileName);
                var publicUrl = await _cmsService.UploadMediaFileAsync("short-videos", remotePath, ofd.FileName);

                var newVideo = new ShortVideoItem
                {
                    Title = meta.Title,
                    Speaker = meta.Speaker,
                    Description = meta.Theme,
                    Date = DateTime.Today,
                    VideoUrl = publicUrl,
                    StoragePath = remotePath,
                    DurationSeconds = 60,
                    AspectRatio = "9:16",
                    IsPublished = true
                };

                await _cmsService.SaveShortVideoAsync(newVideo);
                await LoadAllDataAsync();
                MessageBox.Show($"La vidéo courte '{newVideo.Title}' a été publiée sur EECC TV !", "Vidéo Publiée", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { HandleActionError(ex, "Publication vidéo"); }
        }

        private async void BtnToggleShortVideo_Click(object sender, RoutedEventArgs e)
        {
            if (GridShortVideos.SelectedItem is not ShortVideoDisplay selected) return;
            try
            {
                await _cmsService.ToggleShortVideoVisibilityAsync(selected.Id, !selected.IsPublished);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Visibilité clip"); }
        }

        private async void BtnDeleteShortVideo_Click(object sender, RoutedEventArgs e)
        {
            if (GridShortVideos.SelectedItem is not ShortVideoDisplay selected) return;
            if (MessageBox.Show($"Supprimer définitivement le clip '{selected.Title}' ?", "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                await _cmsService.DeleteShortVideoAsync(selected.Id);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Suppression clip"); }
        }
        #endregion

        #region Actions Résumés Textes
        private async void BtnNewSermonText_Click(object sender, RoutedEventArgs e)
        {
            var meta = CmsMetadataPrompt.Show(
                this,
                "Nouveau Résumé de Prédication",
                $"Résumé du {DateTime.Today:dd/MM/yyyy}",
                StudioServer?.Speaker ?? "Pasteur Principal",
                "Points clés du message et versets à méditer.",
                "Jean 3:16");
            if (meta == null) return;

            try
            {
                var newText = new SermonTextItem
                {
                    Title = meta.Title,
                    Speaker = meta.Speaker,
                    Date = DateTime.Today,
                    Theme = StudioServer?.Theme ?? "Message EECC",
                    ScriptureRefs = meta.ScriptureRefs,
                    Summary = meta.Theme,
                    KeyPoints = new List<string> { "Méditation de la Parole", "Application pratique" },
                    IsPublished = true
                };

                await _cmsService.SaveSermonTextAsync(newText);
                await LoadAllDataAsync();
                MessageBox.Show($"Le résumé textuel '{newText.Title}' est disponible sur EECC TV !", "Résumé Publié", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { HandleActionError(ex, "Publication résumé"); }
        }

        private async void BtnToggleSermonText_Click(object sender, RoutedEventArgs e)
        {
            if (GridSermonTexts.SelectedItem is not SermonTextDisplay selected) return;
            try
            {
                await _cmsService.ToggleSermonTextVisibilityAsync(selected.Id, !selected.IsPublished);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Visibilité résumé"); }
        }

        private async void BtnDeleteSermonText_Click(object sender, RoutedEventArgs e)
        {
            if (GridSermonTexts.SelectedItem is not SermonTextDisplay selected) return;
            if (MessageBox.Show($"Supprimer définitivement le résumé '{selected.Title}' ?", "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                await _cmsService.DeleteSermonTextAsync(selected.Id);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Suppression résumé"); }
        }
        #endregion

        #region Actions Affiches & Flyers
        private async void BtnNewBanner_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog
            {
                Title = "Sélectionner l'affiche ou le flyer d'événement",
                Filter = "Images (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp"
            };
            if (ofd.ShowDialog() != true) return;

            var meta = CmsMetadataPrompt.Show(
                this,
                "Nouvelle Affiche / Événement",
                Path.GetFileNameWithoutExtension(ofd.FileName),
                "EECC",
                $"Annonce du {DateTime.Today:dd/MM/yyyy}",
                showScriptureAndTheme: true);
            if (meta == null) return;

            try
            {
                TxtGlobalStatus.Text = "Téléversement de l'affiche vers Supabase Storage...";
                var remotePath = BuildRemotePath("banners", ofd.FileName);
                var publicUrl = await _cmsService.UploadMediaFileAsync("banners", remotePath, ofd.FileName);

                var newBanner = new BannerItem
                {
                    Title = meta.Title,
                    Subtitle = meta.Theme,
                    ImageUrl = publicUrl,
                    StoragePath = remotePath,
                    StartDate = DateTime.Today,
                    DisplayOrder = _banners.Count + 1,
                    IsPublished = true
                };

                await _cmsService.SaveBannerAsync(newBanner);
                await LoadAllDataAsync();
                MessageBox.Show($"L'affiche '{newBanner.Title}' a été publiée sur EECC TV !", "Affiche Publiée", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { HandleActionError(ex, "Publication affiche"); }
        }

        private async void BtnToggleBanner_Click(object sender, RoutedEventArgs e)
        {
            if (GridBanners.SelectedItem is not BannerDisplay selected) return;
            try
            {
                await _cmsService.ToggleBannerVisibilityAsync(selected.Id, !selected.IsPublished);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Visibilité affiche"); }
        }

        private async void BtnDeleteBanner_Click(object sender, RoutedEventArgs e)
        {
            if (GridBanners.SelectedItem is not BannerDisplay selected) return;
            if (MessageBox.Show($"Supprimer définitivement l'affiche '{selected.Title}' ?", "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                await _cmsService.DeleteBannerAsync(selected.Id);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Suppression affiche"); }
        }
        #endregion

        #region Actions Galeries Photos
        private async void BtnNewAlbum_Click(object sender, RoutedEventArgs e)
        {
            var meta = CmsMetadataPrompt.Show(
                this,
                "Nouvel Album Photos",
                $"Album Culte du {DateTime.Today:dd/MM/yyyy}",
                "EECC Média",
                "Photos de la célébration dominicale.");
            if (meta == null) return;

            try
            {
                var newAlbum = new PhotoAlbumItem
                {
                    Title = meta.Title,
                    Date = DateTime.Today,
                    Description = meta.Theme,
                    PhotoCount = 0,
                    IsPublished = true
                };

                await _cmsService.SavePhotoAlbumAsync(newAlbum);
                await LoadAllDataAsync();
                MessageBox.Show($"L'album '{newAlbum.Title}' a été créé. Vous pouvez maintenant y téléverser jusqu'à 200 photos !", "Album Créé", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { HandleActionError(ex, "Création album"); }
        }

        private async void BtnUploadBatchPhotos_Click(object sender, RoutedEventArgs e)
        {
            if (GridAlbums.SelectedItem is not PhotoAlbumDisplay selectedAlbum)
            {
                MessageBox.Show("Veuillez d'abord sélectionner un album dans la liste ci-dessus.", "Sélection Requise", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var ofd = new OpenFileDialog
            {
                Title = "Sélectionner jusqu'à 200 photos pour l'album",
                Filter = "Images (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp",
                Multiselect = true
            };
            if (ofd.ShowDialog() != true) return;

            var files = ofd.FileNames;
            if (files.Length == 0) return;

            if (files.Length > 200)
                MessageBox.Show($"Vous avez sélectionné {files.Length} photos. Seules les 200 premières seront téléversées.", "Limite de 200 photos", MessageBoxButton.OK, MessageBoxImage.Information);

            PanelBatchProgress.Visibility = Visibility.Visible;
            ProgressBatch.Value = 0;
            TxtBatchStatus.Text = $"Téléversement de {Math.Min(files.Length, 200)} photos en cours...";

            _batchCts = new CancellationTokenSource();
            var progress = new Progress<BatchUploadProgress>(p =>
            {
                ProgressBatch.Value = p.OverallPercent;
                TxtBatchFileName.Text = $"{p.CompletedCount}/{p.TotalCount} ({p.CurrentFileName})";
            });

            try
            {
                var uploaded = await _batchUploader.UploadAlbumPhotosAsync(selectedAlbum.Id, files, progress, _batchCts.Token);
                selectedAlbum.PhotoCount += uploaded.Count;
                await _cmsService.SavePhotoAlbumAsync(selectedAlbum);
                await LoadAllDataAsync();

                MessageBox.Show($"Succès ! {uploaded.Count} photos ont été téléversées et publiées dans l'album pour EECC TV.", "Lot Téléversé", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                HandleActionError(ex, "Envoi des photos");
            }
            finally
            {
                PanelBatchProgress.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnToggleAlbum_Click(object sender, RoutedEventArgs e)
        {
            if (GridAlbums.SelectedItem is not PhotoAlbumDisplay selected) return;
            try
            {
                await _cmsService.TogglePhotoAlbumVisibilityAsync(selected.Id, !selected.IsPublished);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Visibilité album"); }
        }

        private async void BtnDeleteAlbum_Click(object sender, RoutedEventArgs e)
        {
            if (GridAlbums.SelectedItem is not PhotoAlbumDisplay selected) return;
            if (MessageBox.Show($"Supprimer définitivement l'album '{selected.Title}' et toutes ses photos ?", "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                await _cmsService.DeletePhotoAlbumAsync(selected.Id);
                await LoadAllDataAsync();
            }
            catch (Exception ex) { HandleActionError(ex, "Suppression album"); }
        }
        #endregion

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
