using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using EeccStudio.Broadcast;
using EeccStudio.Core.Network;

namespace EeccStudio
{
    public partial class SettingsWindow : Window
    {
        private readonly CameraServer _server;
        private readonly DispatcherTimer _captionTimer;
        private bool _ready;

        public SettingsWindow(CameraServer server)
        {
            InitializeComponent();
            _server = server;
            _captionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _captionTimer.Tick += async (_, _) =>
            {
                _captionTimer.Stop();
                await PushCaptionAsync();
            };

            LoadSettings();
        }

        private void ShowServer(string? note = null)
        {
            var (url, _) = EeccCloud.Resolve();
            var forced = EeccCloud.ForcedByEnvironment;
            TxtServerStatus.Text = note ?? (forced
                ? $"Adresse imposée par la variable Windows EECC_SUPABASE_URL : {url}"
                : EeccCloud.Saved is null ? "Serveur utilisé : Supabase." : $"Serveur utilisé : {url}");
            TxtServerAddress.IsEnabled = BtnServerSave.IsEnabled = !forced;
            BtnServerForget.IsEnabled = !forced && EeccCloud.Saved is not null;
            TxtCloudStreamUrl.Text = $"Relais Cloud : {PublicProgramRelay.PlaybackUrl}";
        }

        private bool LiveInProgress()
        {
            if (!EeccTvCatalog.IsLiveAnnounced)
                return false;
            ShowServer("Un direct est en cours : changez de serveur après l'avoir arrêté.");
            return true;
        }

        private async void BtnServerSave_Click(object sender, RoutedEventArgs e)
        {
            if (LiveInProgress())
                return;
            BtnServerSave.IsEnabled = false;
            TxtServerStatus.Text = "Recherche du serveur…";
            try
            {
                var (url, key) = await EeccCloud.DiscoverAsync(TxtServerAddress.Text);
                EeccCloud.Save(url, key);
                TxtServerAddress.Text = url;
                ShowServer($"Serveur trouvé et enregistré : {url}");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                           or IOException or UnauthorizedAccessException)
            {
                ShowServer(ex.Message);
            }
            finally
            {
                BtnServerSave.IsEnabled = !EeccCloud.ForcedByEnvironment;
            }
        }

        private void BtnServerForget_Click(object sender, RoutedEventArgs e)
        {
            if (LiveInProgress())
                return;
            EeccCloud.Forget();
            TxtServerAddress.Text = "";
            ShowServer();
        }

        private void BtnCopyStudioSecret_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(StudioSecret.Current);
                ShowServer("Code de la régie copié. Collez-le dans la console du serveur, puis copiez autre chose.");
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                ShowServer("Le presse-papiers est occupé : réessayez.");
            }
        }

        private void LoadSettings()
        {
            TxtServerAddress.Text = EeccCloud.Saved?.Url ?? "";
            ShowServer();
            TxtCloudStreamUrl.Text = $"Relais Cloud : {PublicProgramRelay.PlaybackUrl}";
            TxtChurchName.Text = _server.ChurchName;
            TxtProgramTitle.Text = _server.ProgramTitle;
            TxtSpeaker.Text = _server.Speaker;
            TxtTheme.Text = _server.Theme;
            _ready = true;

            var defaultVideoDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "EECC_Enregistrements");
            TxtRecordPath.Text = defaultVideoDir;
        }

        private void BtnBrowseRecord_Click(object sender, RoutedEventArgs e)
        {
            var defaultVideoDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "EECC_Enregistrements");
            Directory.CreateDirectory(defaultVideoDir);
            TxtRecordPath.Text = defaultVideoDir;
            MessageBox.Show(
                $"Dossier d'enregistrement sélectionné :\n{defaultVideoDir}",
                "Dossier Vidéo",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void ApplySettings()
        {
            var church = TxtChurchName.Text.Trim();
            if (!string.IsNullOrEmpty(church))
                _server.ChurchName = church;
            _server.ProgramTitle = TxtProgramTitle.Text.Trim();
            _server.Speaker = TxtSpeaker.Text.Trim();
            _server.Theme = TxtTheme.Text.Trim();
        }

        private void Caption_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (!_ready) return;
            ApplySettings();
            TxtSyncStatus.Text = "Synchronisation avec EECC TV en cours…";
            TxtSyncStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
            _captionTimer.Stop();
            _captionTimer.Start();
        }

        private async Task<bool> PushCaptionAsync()
        {
            try
            {
                await EeccTvCatalog.UpdateCaptionAsync(_server.ProgramTitle, _server.Speaker, _server.Theme);
                TxtSyncStatus.Text = $"Synchronisé en direct avec EECC TV ({DateTime.Now:HH:mm:ss})";
                TxtSyncStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
                return true;
            }
            catch (Exception ex)
            {
                TxtSyncStatus.Text = NetworkErrorHelper.IsConnectivityFailure(ex)
                    ? NetworkErrorHelper.OfflineMessage
                    : $"Synchro en attente : {ex.Message}";
                TxtSyncStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                return false;
            }
        }

        private async void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            ApplySettings();
            var synced = await PushCaptionAsync();
            MessageBox.Show(
                synced
                    ? "Paramètres appliqués et synchronisés en direct avec EECC TV !"
                    : $"Paramètres enregistrés localement.\n{NetworkErrorHelper.OfflineMessage}",
                "EECC Studio",
                MessageBoxButton.OK,
                synced ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private async void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            ApplySettings();
            await PushCaptionAsync();
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
