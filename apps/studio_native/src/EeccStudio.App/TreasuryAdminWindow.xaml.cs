using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using EeccStudio.Broadcast;

namespace EeccStudio;

public partial class TreasuryAdminWindow : Window
{
    private readonly TreasuryService _service = new();
    private AdminAuthSession? _session;
    private List<ContentStatRow> _allContentStats = [];
    private Guid _pendingWithdrawalId;

    public TreasuryAdminWindow()
    {
        InitializeComponent();
        ChartSignupsCanvas.SizeChanged += (_, _) => RedrawCharts();
        ChartContentCanvas.SizeChanged += (_, _) => RedrawCharts();
    }

    private StudioAnalyticsData? _lastAnalytics;

    private async void BtnAdminLogin_Click(object sender, RoutedEventArgs e)
    {
        var email = TxtAdminEmail.Text.Trim();
        var password = PwdAdminPassword.Password;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            TxtAuthStatus.Text = "Entrez votre e-mail et votre mot de passe Supabase.";
            return;
        }

        BtnAdminLogin.IsEnabled = false;
        TxtAuthStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
        TxtAuthStatus.Text = "Connexion à Supabase en cours…";

        try
        {
            _session = await _service.SignInAdminAsync(email, password);

            if (_session.RequiresOtp)
            {
                var masked = await _service.SendAdminLoginOtpAsync(_session.AccessToken);
                TxtAdminOtpInfo.Text = $"Un code OTP à 5 caractères a été envoyé à {masked}. Saisissez-le pour ouvrir la Trésorerie.";
                PanelCredentials.Visibility = Visibility.Collapsed;
                PanelAdminOtp.Visibility = Visibility.Visible;
                TxtAuthStatus.Text = string.Empty;
            }
            else
            {
                await UnlockDashboardAsync();
            }
        }
        catch (Exception ex)
        {
            TxtAuthStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            TxtAuthStatus.Text = NetworkErrorHelper.FormatMessage(ex, "Connexion");
        }
        finally
        {
            BtnAdminLogin.IsEnabled = true;
        }
    }

    private async void BtnVerifyAdminOtp_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        var otp = TxtAdminOtpCode.Text.Trim().ToUpperInvariant();
        if (otp.Length != 5)
        {
            TxtAuthStatus.Text = "Le code OTP doit contenir 5 caractères.";
            return;
        }

        try
        {
            TxtAuthStatus.Text = "Vérification OTP…";
            await _service.VerifyAdminLoginOtpAsync(_session.AccessToken, otp);
            await UnlockDashboardAsync();
        }
        catch (Exception ex)
        {
            TxtAuthStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            TxtAuthStatus.Text = NetworkErrorHelper.FormatMessage(ex, "OTP");
        }
    }

    private async void BtnResendAdminOtp_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        try
        {
            var masked = await _service.SendAdminLoginOtpAsync(_session.AccessToken);
            TxtAdminOtpInfo.Text = $"Nouveau code OTP envoyé à {masked}.";
        }
        catch (Exception ex)
        {
            TxtAuthStatus.Text = NetworkErrorHelper.FormatMessage(ex);
        }
    }

    private async Task UnlockDashboardAsync()
    {
        PanelAuth.Visibility = Visibility.Collapsed;
        PanelDashboard.Visibility = Visibility.Visible;
        if (_session != null)
        {
            var otpLabel = _session.RequiresOtp ? "OTP actif" : "1er accès — configurez votre e-mail OTP dans Paramètres";
            TxtSessionBanner.Text = $"Connecté : {_session.Email} ({_session.Role}) · {otpLabel}";
        }
        await RefreshAllAsync();
    }

    private async void BtnRefreshDashboard_Click(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    private void BtnLogout_Click(object sender, RoutedEventArgs e)
    {
        _session = null;
        PanelDashboard.Visibility = Visibility.Collapsed;
        PanelAuth.Visibility = Visibility.Visible;
        PanelAdminOtp.Visibility = Visibility.Collapsed;
        PanelCredentials.Visibility = Visibility.Visible;
        PwdAdminPassword.Clear();
        TxtAdminOtpCode.Clear();
        TxtAuthStatus.Text = string.Empty;
    }

    private async Task RefreshAllAsync()
    {
        if (_session == null) return;
        try
        {
            TxtDashboardStatus.Text = "Actualisation des statistiques et transactions…";
            var token = _session.AccessToken;

            var analytics = await _service.GetAnalyticsAsync(token);
            _lastAnalytics = analytics;

            KpiUsers.Text = analytics.TotalUsers.ToString("N0", CultureInfo.InvariantCulture);
            KpiUsersVerified.Text = $"{analytics.VerifiedUsers} compte(s) vérifié(s) par OTP";
            KpiLiveViewers.Text = analytics.LiveViewers24h.ToString("N0", CultureInfo.InvariantCulture);
            KpiTotalViews.Text = analytics.TotalViews.ToString("N0", CultureInfo.InvariantCulture);
            KpiTotalComments.Text = analytics.TotalComments.ToString("N0", CultureInfo.InvariantCulture);

            BuildCurrencyCards(analytics.DonationsByCurrency);

            _allContentStats = analytics.ContentStats;
            ApplyContentFilter();
            RedrawCharts();

            GridDonations.ItemsSource = await _service.GetDonationsAsync(token);
            GridAuditLogs.ItemsSource = await _service.GetAuditLogsAsync(token);
            GridWithdrawals.ItemsSource = await _service.GetWithdrawalsAsync(token);

            var settings = await _service.GetSettingsAsync(token);
            TxtSecurityOtpEmail.Text = settings.VerifiedSecurityEmail;
            TxtSenderEmail.Text = settings.SenderEmail;
            TxtOtpMinutes.Text = settings.OtpValidityMinutes.ToString(CultureInfo.InvariantCulture);
            TxtAndroidStoreUrl.Text = settings.AndroidStoreUrl;
            TxtIosStoreUrl.Text = settings.IosStoreUrl;
            TxtShareWebUrl.Text = settings.ShareWebBaseUrl;

            TxtDashboardStatus.Text = $"Synchronisé avec Supabase à {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            TxtDashboardStatus.Text = NetworkErrorHelper.FormatMessage(ex);
        }
    }

    private void BuildCurrencyCards(List<CurrencyTotalRow> rows)
    {
        GridCurrencyCards.Children.Clear();
        string[] currencies = ["USD", "GBP", "FCFA", "FC"];
        foreach (var code in currencies)
        {
            var match = rows.FirstOrDefault(r => string.Equals(r.Currency, code, StringComparison.OrdinalIgnoreCase));
            var symbol = code switch
            {
                "USD" => "$",
                "GBP" => "£",
                _ => code,
            };
            var total = match?.ConfirmedTotal ?? 0m;
            var count = match?.ConfirmedCount ?? 0;

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0D, 0x11, 0x17)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x36, 0x3D)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 8, 0),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"{code} ({symbol})", Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), FontSize = 11, FontWeight = FontWeights.Bold },
                        new TextBlock { Text = $"{total:N2} {symbol}", Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeights.Black, Margin = new Thickness(0, 4, 0, 2) },
                        new TextBlock { Text = $"{count} don(s) confirmé(s)", Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)), FontSize = 11 },
                    }
                }
            };
            GridCurrencyCards.Children.Add(card);
        }
    }

    private void CmbContentFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            ApplyContentFilter();
    }

    private void ApplyContentFilter()
    {
        var idx = CmbContentFilter.SelectedIndex;
        var filtered = idx switch
        {
            1 => _allContentStats.Where(c => c.ContentType == "live").ToList(),
            2 => _allContentStats.Where(c => c.ContentType == "podcast").ToList(),
            3 => _allContentStats.Where(c => c.ContentType == "audio_summary").ToList(),
            4 => _allContentStats.Where(c => c.ContentType == "sermon_text").ToList(),
            _ => _allContentStats,
        };
        GridContentStats.ItemsSource = filtered;
    }

    private void RedrawCharts()
    {
        if (_lastAnalytics == null) return;
        DrawSignupsHistogram(_lastAnalytics.SignupsDaily);
        DrawContentHistogram(_lastAnalytics.ContentStats);
    }

    private void DrawSignupsHistogram(List<DailyPoint> points)
    {
        var canvas = ChartSignupsCanvas;
        canvas.Children.Clear();
        var w = canvas.ActualWidth > 40 ? canvas.ActualWidth : 460;
        var h = canvas.ActualHeight > 40 ? canvas.ActualHeight : 180;

        if (points.Count == 0)
        {
            var empty = new TextBlock { Text = "Aucune inscription sur la période", Foreground = Brushes.Gray, FontSize = 12 };
            Canvas.SetLeft(empty, 16);
            Canvas.SetTop(empty, h / 2 - 10);
            canvas.Children.Add(empty);
            return;
        }

        var maxVal = Math.Max(1L, points.Max(p => p.Count));
        var padLeft = 24.0;
        var padBottom = 26.0;
        var plotW = Math.Max(40, w - padLeft - 16);
        var plotH = Math.Max(40, h - padBottom - 16);
        var barW = Math.Max(8, Math.Min(34, plotW / points.Count - 6));
        var step = plotW / points.Count;

        var polyline = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)),
            StrokeThickness = 2,
        };

        for (var i = 0; i < points.Count; i++)
        {
            var pt = points[i];
            var barH = (pt.Count / (double)maxVal) * plotH;
            var x = padLeft + i * step + (step - barW) / 2;
            var y = 12 + (plotH - barH);

            var rect = new Rectangle
            {
                Width = barW,
                Height = Math.Max(2, barH),
                Fill = new SolidColorBrush(Color.FromRgb(0x02, 0x84, 0xC7)),
                RadiusX = 3,
                RadiusY = 3,
            };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            canvas.Children.Add(rect);

            polyline.Points.Add(new Point(x + barW / 2, y));

            var valTxt = new TextBlock { Text = pt.Count.ToString(), Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeights.Bold };
            Canvas.SetLeft(valTxt, x);
            Canvas.SetTop(valTxt, Math.Max(0, y - 14));
            canvas.Children.Add(valTxt);

            if (points.Count <= 10 || i % Math.Max(1, points.Count / 6) == 0)
            {
                var dateTxt = new TextBlock { Text = pt.Day.Length >= 10 ? pt.Day[5..] : pt.Day, Foreground = Brushes.Gray, FontSize = 9 };
                Canvas.SetLeft(dateTxt, x);
                Canvas.SetTop(dateTxt, h - 18);
                canvas.Children.Add(dateTxt);
            }
        }
        canvas.Children.Add(polyline);
    }

    private void DrawContentHistogram(List<ContentStatRow> rows)
    {
        var canvas = ChartContentCanvas;
        canvas.Children.Clear();
        var w = canvas.ActualWidth > 40 ? canvas.ActualWidth : 460;
        var h = canvas.ActualHeight > 40 ? canvas.ActualHeight : 180;

        var groups = new (string Code, string Label)[]
        {
            ("live", "Live"),
            ("podcast", "Podcasts"),
            ("audio_summary", "Audios"),
            ("sermon_text", "Textes"),
        };

        var totals = groups.Select(g => new
        {
            g.Label,
            Views = rows.Where(r => r.ContentType == g.Code).Sum(r => r.Views),
            Comments = rows.Where(r => r.ContentType == g.Code).Sum(r => r.Comments),
        }).ToList();

        var maxVal = Math.Max(1L, totals.Max(t => Math.Max(t.Views, t.Comments)));
        var padLeft = 24.0;
        var padBottom = 26.0;
        var plotW = Math.Max(40, w - padLeft - 16);
        var plotH = Math.Max(40, h - padBottom - 20);
        var groupW = plotW / totals.Count;
        var barW = Math.Max(12, Math.Min(28, groupW * 0.28));

        for (var i = 0; i < totals.Count; i++)
        {
            var t = totals[i];
            var baseX = padLeft + i * groupW + (groupW - barW * 2 - 6) / 2;

            var vh = (t.Views / (double)maxVal) * plotH;
            var vRect = new Rectangle { Width = barW, Height = Math.Max(3, vh), Fill = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)), RadiusX = 3, RadiusY = 3 };
            Canvas.SetLeft(vRect, baseX);
            Canvas.SetTop(vRect, 14 + plotH - vh);
            canvas.Children.Add(vRect);

            var vLbl = new TextBlock { Text = t.Views.ToString(), Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)), FontSize = 10, FontWeight = FontWeights.Bold };
            Canvas.SetLeft(vLbl, baseX);
            Canvas.SetTop(vLbl, Math.Max(0, 14 + plotH - vh - 14));
            canvas.Children.Add(vLbl);

            var ch = (t.Comments / (double)maxVal) * plotH;
            var cRect = new Rectangle { Width = barW, Height = Math.Max(3, ch), Fill = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)), RadiusX = 3, RadiusY = 3 };
            Canvas.SetLeft(cRect, baseX + barW + 6);
            Canvas.SetTop(cRect, 14 + plotH - ch);
            canvas.Children.Add(cRect);

            var cLbl = new TextBlock { Text = t.Comments.ToString(), Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)), FontSize = 10, FontWeight = FontWeights.Bold };
            Canvas.SetLeft(cLbl, baseX + barW + 6);
            Canvas.SetTop(cLbl, Math.Max(0, 14 + plotH - ch - 14));
            canvas.Children.Add(cLbl);

            var catLbl = new TextBlock { Text = t.Label, Foreground = Brushes.LightGray, FontSize = 11, FontWeight = FontWeights.SemiBold };
            Canvas.SetLeft(catLbl, baseX);
            Canvas.SetTop(catLbl, h - 20);
            canvas.Children.Add(catLbl);
        }
    }

    private async void BtnInitWithdraw_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        if (!decimal.TryParse(TxtWithdrawAmount.Text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            MessageBox.Show("Montant brut invalide.", "Retrait", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var account = TxtWithdrawAccount.Text.Trim();
        if (string.IsNullOrWhiteSpace(account))
        {
            MessageBox.Show("Veuillez saisir le numéro ou compte de destination.", "Retrait", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var provider = (CmbWithdrawProvider.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "M-Pesa";
        var currency = (CmbWithdrawCurrency.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "USD";

        try
        {
            TxtDashboardStatus.Text = "Initiation du retrait et envoi OTP…";
            var (id, reference) = await _service.CreateWithdrawalAndSendOtpAsync(
                _session.AccessToken,
                amount,
                currency,
                provider,
                account);
            _pendingWithdrawalId = id;
            TxtWithdrawRef.Text = $"Référence : {reference} (OTP envoyé)";
            PanelWithdrawOtp.Visibility = Visibility.Visible;
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(NetworkErrorHelper.FormatMessage(ex, "Retrait"), "Retrait", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void BtnVerifyWithdrawOtp_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _pendingWithdrawalId == Guid.Empty) return;
        var code = TxtWithdrawOtp.Text.Trim().ToUpperInvariant();
        if (code.Length != 5)
        {
            MessageBox.Show("Le code OTP doit contenir 5 caractères.", "OTP Retrait", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var txRef = await _service.VerifyWithdrawalOtpAsync(_session.AccessToken, _pendingWithdrawalId, code);
            PanelWithdrawOtp.Visibility = Visibility.Collapsed;
            TxtWithdrawOtp.Clear();
            await RefreshAllAsync();
            MessageBox.Show($"Décaissement validé et exécuté.\nRéférence prestataire : {txRef}", "Retrait Confirmé", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(NetworkErrorHelper.FormatMessage(ex, "Validation OTP"), "OTP Retrait", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void BtnSaveTreasurySettings_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        if (!int.TryParse(TxtOtpMinutes.Text.Trim(), out var minutes))
            minutes = 5;

        try
        {
            await _service.SaveSettingsAsync(
                _session.AccessToken,
                _session.UserId,
                new TreasurySettingsDto(
                    TxtSecurityOtpEmail.Text.Trim(),
                    TxtSenderEmail.Text.Trim(),
                    minutes,
                    TxtAndroidStoreUrl.Text.Trim(),
                    TxtIosStoreUrl.Text.Trim(),
                    TxtShareWebUrl.Text.Trim()));

            await RefreshAllAsync();
            MessageBox.Show(
                "Paramètres enregistrés dans Supabase.\nSi un e-mail OTP a été configuré, il sera demandé dès la prochaine connexion.",
                "Paramètres Trésorerie",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(NetworkErrorHelper.FormatMessage(ex, "Paramètres"), "Erreur", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
