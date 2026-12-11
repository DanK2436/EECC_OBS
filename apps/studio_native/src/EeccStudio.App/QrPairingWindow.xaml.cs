using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EeccStudio.Broadcast;
using EeccStudio.Core.Network;
using EeccStudio.Core.Pairing;

namespace EeccStudio;

public partial class QrPairingWindow : Window
{
    private readonly CameraServer _server;
    private readonly PairingBoard _board = new();
    private readonly DispatcherTimer _timer;
    private readonly ShownQr _shownQr = new();
    private string? _lastSyncedToken;
    private List<RouterDeviceInfo> _supabaseDevices = [];
    private bool _loading = true;
    private int _tickCount;

    public QrPairingWindow(CameraServer server)
    {
        InitializeComponent();
        _server = server;
        _server.OnCameraConnected += OnPhonesChanged;
        _server.OnCameraDisconnected += OnPhoneGone;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync();
        Loaded += (_, _) => LoadAddresses();
    }

    private async void LoadAddresses()
    {
        _loading = true;
        CmbLan.Items.Clear();
        foreach (var address in _server.ListLanAddresses())
            CmbLan.Items.Add(address);

        if (CmbLan.Items.Count == 0)
        {
            ShowUnavailable(_server.IsRunning
                ? "Aucune interface routeur/réseau privée détectée. Connectez le PC au routeur Wi-Fi."
                : (_server.StartError ?? "Le service d'appairage n'écoute pas."));
            _loading = false;
            return;
        }

        CmbLan.SelectedIndex = 0;
        _loading = false;
        await TickAsync();
        _timer.Start();
    }

    private async Task TickAsync()
    {
        _tickCount++;
        ApplyDisplay();
        if (_tickCount % 4 == 0)
        {
            _supabaseDevices = await RouterPairingService.FetchSessionDevicesAsync(_board.SessionCode);
            RefreshPhones();
        }
    }

    private void ApplyDisplay()
    {
        RefreshPhones();
        if (!_server.IsRunning)
        {
            ShowUnavailable(_server.StartError ?? "Le service d'appairage n'écoute pas.");
            return;
        }

        var selectedHost = CmbLan.SelectedItem as string;
        PairingDisplay display;
        try
        {
            display = _board.Refresh(_server, selectedHost);
        }
        catch (Exception ex)
        {
            ShowUnavailable(ex.Message);
            return;
        }

        var gateway = RouterPairingService.DetectRouterGateway(selectedHost);
        var ticket = _board.CurrentTicket;
        string? enrichedQrJson = display.QrJson;
        if (display.ShowsQr && ticket != null)
        {
            var (sbUrl, sbKey) = EeccCloud.Resolve();
            enrichedQrJson = ticket.ToQrJson(gateway, _board.SessionCode, sbUrl, sbKey);
        }

        TxtCountdown.Text = display.Message;
        TxtServerStatus.Text = display.ShowsQr
            ? $"Session {_board.SessionCode} · Routeur : {gateway ?? selectedHost} · Maintenue dans Supabase."
            : string.Empty;
        TxtError.Text = display.ShowsQr ? string.Empty : display.Message;

        if (display.ShowsQr && ticket != null && !string.Equals(_lastSyncedToken, ticket.Token, StringComparison.Ordinal))
        {
            _lastSyncedToken = ticket.Token;
            _ = SyncRouterSessionAsync(ticket, gateway);
        }

        if (!_shownQr.Apply(enrichedQrJson))
            return;

        try
        {
            ImgQrCode.Source = enrichedQrJson == null ? null : QrCodeGenerator.GenerateQrCode(enrichedQrJson);
        }
        catch (Exception ex)
        {
            ShowUnavailable("Erreur lors de la génération du QR : " + ex.Message);
        }
    }

    private async Task SyncRouterSessionAsync(PairingTicket ticket, string? gateway)
    {
        TxtRouterSync.Text = "Synchronisation de la session routeur dans Supabase…";
        var (ok, message) = await RouterPairingService.UpsertSessionAsync(
            _board.SessionCode,
            ticket.Token,
            ticket.StudioName,
            ticket.LanIpv4,
            gateway,
            ticket.Port,
            32);
        TxtRouterSync.Text = ok
            ? $"Session routeur active dans Supabase ({_board.SessionCode})"
            : message;
    }

    private void RefreshPhones()
    {
        var phones = _server.ConnectedCameras.Values.OrderBy(phone => phone.SlotNumber).ToList();
        if (phones.Count == 0 && _server.ReservedPhoneCount == 0 && _supabaseDevices.Count == 0)
        {
            TxtPhones.Text = "En attente d'EECC Caméra via le routeur et Supabase.";
            return;
        }

        var builder = new StringBuilder();
        foreach (var phone in phones)
        {
            var battery = phone.BatteryLevel < 0 ? "batterie non reçue" : $"{phone.BatteryLevel} %";
            var frame = _server.GetCameraFrame(phone.StreamName) == null ? "aucune image" : "image reçue";
            builder.AppendLine($"{phone.StreamName} · {phone.DisplayName} · {phone.DeviceModel} · {phone.RemoteIp} · {battery} · {frame}");
        }

        foreach (var dev in _supabaseDevices.Where(d => phones.All(p => !string.Equals(p.DeviceId, d.DeviceId, StringComparison.OrdinalIgnoreCase))))
        {
            var state = dev.IsConnected ? "synchronisé Supabase" : "en pause";
            builder.AppendLine($"{dev.DeviceName} ({dev.Platform}) · {dev.LocalIp ?? "routeur"} · {state}");
        }

        if (_server.ReservedPhoneCount > 0)
            builder.AppendLine($"{_server.ReservedPhoneCount} téléphone(s) en reconnexion rapide.");
        builder.Append($"Connectés : {_server.ConnectedPhoneCount} appareil(s) direct(s) · {_supabaseDevices.Count} enregistré(s) dans Supabase.");
        TxtPhones.Text = builder.ToString();
    }

    private void ShowUnavailable(string message)
    {
        TxtError.Text = message;
        TxtCountdown.Text = string.Empty;
        TxtServerStatus.Text = string.Empty;
        ImgQrCode.Source = null;
        _shownQr.Apply(null);
        TxtPhones.Text = "Aucun QR tant que la connexion routeur est indisponible.";
    }

    private void OnPhonesChanged(CameraClient _) => Dispatcher.Invoke(ApplyDisplay);
    private void OnPhoneGone(string _) => Dispatcher.Invoke(ApplyDisplay);

    private void CmbLan_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsLoaded)
            return;
        ApplyDisplay();
    }

    private void BtnRenew_Click(object sender, RoutedEventArgs e)
    {
        _lastSyncedToken = null;
        _board.RequestReplacement();
        ApplyDisplay();
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_shownQr.Json))
        {
            TxtError.Text = "Aucun code valable à copier.";
            return;
        }

        try
        {
            Clipboard.SetText(_shownQr.Json);
            TxtError.Text = "Code de session routeur + Supabase copié.";
        }
        catch (Exception ex)
        {
            TxtError.Text = "Copie impossible : " + ex.Message;
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _server.OnCameraConnected -= OnPhonesChanged;
        _server.OnCameraDisconnected -= OnPhoneGone;
        _board.Refresh(_server, null);
        base.OnClosed(e);
    }
}
