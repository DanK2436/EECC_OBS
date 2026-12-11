using System;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace EeccStudio;

public static class NetworkErrorHelper
{
    public const string OfflineMessage = "Veuillez Vérifier votre Connexion Internet";

    public static bool IsConnectivityFailure(Exception? ex)
    {
        while (ex != null)
        {
            if (ex is HttpRequestException or SocketException or TaskCanceledException or TimeoutException)
                return true;

            var msg = ex.Message;
            if (!string.IsNullOrEmpty(msg) &&
                (msg.Contains("No such host is known", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("hôte inconnu", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("NameResolutionFailure", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("Unable to connect", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("network", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("connection", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("n'a pas répondu", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            ex = ex.InnerException;
        }
        return false;
    }

    public static string FormatMessage(Exception ex, string fallbackPrefix = "Erreur")
    {
        if (IsConnectivityFailure(ex))
            return OfflineMessage;

        var clean = ex.Message?.Trim();
        if (string.IsNullOrWhiteSpace(clean))
            return OfflineMessage;

        // Ne jamais afficher un stacktrace complet à l'utilisateur
        var newlineIdx = clean.IndexOfAny(['\r', '\n']);
        if (newlineIdx > 0)
            clean = clean[..newlineIdx].Trim();

        return string.IsNullOrWhiteSpace(fallbackPrefix) ? clean : $"{fallbackPrefix} : {clean}";
    }
}
