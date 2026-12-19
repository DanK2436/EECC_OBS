using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EeccStudio
{
    public partial class App : Application
    {
        public static bool IsSmokeTest { get; } =
            string.Equals(Environment.GetEnvironmentVariable("EECC_STUDIO_SMOKE"), "1", StringComparison.Ordinal);

        /// <summary>Données d'exemple de la maquette, uniquement si l'opérateur l'a demandé explicitement.</summary>
        public static bool IsDemoMode { get; } =
            string.Equals(Environment.GetEnvironmentVariable("EECC_STUDIO_DEMO"), "1", StringComparison.Ordinal);

        public static string LogPath { get; } =
            Path.Combine(AppContext.BaseDirectory, "startup.log");

        public static void WriteLog(string message)
        {
            try
            {
                File.AppendAllText(LogPath, DateTime.UtcNow.ToString("o") + " " + message + Environment.NewLine);
            }
            catch
            {
                // Le journal est un diagnostic ; son échec ne doit pas remplacer l'erreur d'origine.
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            WriteLog("OnStartup " + Environment.ProcessPath);
            // Police de la régie : Bahnschrift (fournie avec Windows, style DIN des régies et
            // de la signalétique : chiffres nets pour les durées et les niveaux). Toutes les fenêtres
            // en héritent, y compris celles créées en code ; Segoe UI prend le relais si besoin.
            Control.FontFamilyProperty.OverrideMetadata(
                typeof(Window),
                new FrameworkPropertyMetadata(new FontFamily("Bahnschrift, Segoe UI"), FrameworkPropertyMetadataOptions.Inherits));
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                WriteLog("UnhandledException " + args.ExceptionObject);
            DispatcherUnhandledException += (_, args) =>
            {
                WriteLog("DispatcherUnhandledException " + args.Exception);
                if (!IsSmokeTest)
                {
                    try
                    {
                        Clipboard.SetText(args.Exception.ToString());
                    }
                    catch
                    {
                        // Le presse-papiers peut échouer si occupé par un autre processus
                    }

                    var userMsg = NetworkErrorHelper.IsConnectivityFailure(args.Exception)
                        ? NetworkErrorHelper.OfflineMessage
                        : NetworkErrorHelper.FormatMessage(args.Exception, "EECC Studio");

                    MessageBox.Show(
                        userMsg,
                        "EECC Studio",
                        MessageBoxButton.OK,
                        NetworkErrorHelper.IsConnectivityFailure(args.Exception)
                            ? MessageBoxImage.Warning
                            : MessageBoxImage.Error);
                }
                args.Handled = true;
            };
            base.OnStartup(e);
        }
    }
}
