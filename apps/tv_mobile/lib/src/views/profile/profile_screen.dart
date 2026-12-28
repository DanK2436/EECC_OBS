import 'package:flutter/material.dart';
import '../../constants/colors.dart';
import '../../constants/config.dart';
import '../../services/auth_service.dart';
import '../../services/live_watch_service.dart';
import '../../services/server_settings.dart';
import '../auth/auth_screen.dart';
import '../donation/donation_modal.dart';
import '../shared/server_dialog.dart';

class ProfileScreen extends StatefulWidget {
  const ProfileScreen({super.key});

  @override
  State<ProfileScreen> createState() => _ProfileScreenState();
}

class _ProfileScreenState extends State<ProfileScreen> with WidgetsBindingObserver {
  final AuthService _auth = AuthService();
  final LiveWatchService _liveWatch = LiveWatchService.instance;
  bool _notificationsEnabled = true;
  bool _notificationsBusy = false;
  bool _batteryIgnored = true;
  bool _otpVerified = false;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _loadStatus();
    _loadLiveWatchState();
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  // Retour depuis les réglages Android (batterie, notifications) : relire l'état.
  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed) _loadLiveWatchState();
  }

  Future<void> _loadStatus() async {
    final verified = await _auth.isUserOtpVerified();
    if (mounted) setState(() => _otpVerified = verified);
  }

  Future<void> _loadLiveWatchState() async {
    final enabled = await _liveWatch.isEnabled();
    final batteryIgnored = await _liveWatch.isBatteryOptimizationIgnored();
    if (!mounted) return;
    setState(() {
      _notificationsEnabled = enabled;
      _batteryIgnored = batteryIgnored;
    });
  }

  /// Interrupteur « Notifications de culte » : démarre ou arrête la veille
  /// des directs. Android garde le choix, même après un redémarrage.
  Future<void> _setNotifications(bool enabled) async {
    if (_notificationsBusy) return;
    setState(() {
      _notificationsEnabled = enabled;
      _notificationsBusy = true;
    });
    final result = await _liveWatch.setEnabled(enabled);
    if (!mounted) return;
    setState(() => _notificationsBusy = false);

    final message = switch (result) {
      LiveWatchResult.enabled => 'Vous serez prévenu quand le culte commence, puis des messages et images du direct.',
      LiveWatchResult.disabled => 'Veille arrêtée : vous ne recevrez plus d\'alerte de direct.',
      LiveWatchResult.permissionDenied =>
        'Android bloque les notifications d\'EECC TV. Autorisez-les dans Réglages > Applications > EECC TV > Notifications.',
      LiveWatchResult.unavailable => _liveWatch.isSupported
          ? 'La veille n\'a pas pu démarrer. Rouvrez EECC TV pour réessayer.'
          : 'Les alertes de direct ne fonctionnent que sur Android.',
    };
    ScaffoldMessenger.of(context)
      ..hideCurrentSnackBar()
      ..showSnackBar(SnackBar(content: Text(message)));
  }

  @override
  Widget build(BuildContext context) {
    final user = _auth.currentUser;
    final displayName = user?.userMetadata?['display_name']?.toString() ??
        (user != null ? (user.email?.split('@').first ?? 'Fidèle EECC') : 'Visiteur EECC');
    final email = user?.email ?? 'Compte non connecté';

    return Scaffold(
      backgroundColor: EeccColors.background,
      appBar: AppBar(
        backgroundColor: EeccColors.surface,
        elevation: 0,
        title: const Text(
          'Mon Profil & Église',
          style: TextStyle(fontWeight: FontWeight.bold, color: EeccColors.textMain),
        ),
      ),
      body: SingleChildScrollView(
        padding: const EdgeInsets.all(16),
        child: Column(
          children: [
            Container(
              padding: const EdgeInsets.all(16),
              decoration: BoxDecoration(
                color: EeccColors.surface,
                borderRadius: BorderRadius.circular(16),
                border: Border.all(color: EeccColors.border),
              ),
              child: Row(
                children: [
                  CircleAvatar(
                    radius: 30,
                    backgroundColor: EeccColors.primary.withOpacity(0.1),
                    child: const Icon(Icons.person_rounded, size: 36, color: EeccColors.primary),
                  ),
                  const SizedBox(width: 16),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Row(
                          children: [
                            Expanded(
                              child: Text(
                                displayName,
                                style: const TextStyle(fontSize: 18, fontWeight: FontWeight.bold, color: EeccColors.textMain),
                              ),
                            ),
                            if (_otpVerified)
                              const Icon(Icons.verified_rounded, color: Colors.green, size: 18),
                          ],
                        ),
                        const SizedBox(height: 4),
                        Text(email, style: const TextStyle(fontSize: 13, color: EeccColors.textSecondary)),
                      ],
                    ),
                  ),
                ],
              ),
            ),
            const SizedBox(height: 12),

            if (user == null)
              SizedBox(
                width: double.infinity,
                child: ElevatedButton.icon(
                  style: ElevatedButton.styleFrom(
                    backgroundColor: EeccColors.primary,
                    foregroundColor: Colors.white,
                    padding: const EdgeInsets.symmetric(vertical: 12),
                    shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
                  ),
                  icon: const Icon(Icons.login_rounded),
                  label: const Text('Se connecter ou créer un compte'),
                  onPressed: () {
                    Navigator.of(context).push(
                      MaterialPageRoute(
                        builder: (_) => AuthScreen(
                          onAuthenticated: () {
                            Navigator.of(context).pop();
                            _loadStatus();
                          },
                        ),
                      ),
                    );
                  },
                ),
              ),
            const SizedBox(height: 16),

            _buildSectionTitle('Générosité'),
            _buildMenuTile(
              icon: Icons.volunteer_activism_rounded,
              title: 'Faire un don ou payer sa dîme',
              subtitle: 'Maishapay (\$ · £ · FCFA · FC)',
              onTap: () => DonationModal.show(context),
            ),

            const SizedBox(height: 16),
            _buildSectionTitle('Paramètres & Compte'),
            _buildMenuTile(
              icon: Icons.notifications_active_outlined,
              title: 'Notifications de culte',
              subtitle: _liveWatch.isSupported
                  ? 'Début du direct, puis messages et images pendant le culte'
                  : 'Disponible sur Android',
              trailing: Switch(
                value: _notificationsEnabled,
                activeColor: EeccColors.primary,
                onChanged: _notificationsBusy ? null : _setNotifications,
              ),
              onTap: () => _setNotifications(!_notificationsEnabled),
            ),
            // Les fabricants (Tecno, Infinix, Xiaomi, Samsung…) coupent souvent les
            // applications en arrière-plan pour économiser la batterie.
            if (_liveWatch.isSupported && _notificationsEnabled && !_batteryIgnored)
              _buildMenuTile(
                icon: Icons.battery_alert_rounded,
                title: 'Garder la veille active',
                subtitle: 'Autoriser EECC TV à rester active en arrière-plan (batterie)',
                onTap: () => _liveWatch.requestBatteryExclusion(),
              ),
            _buildMenuTile(
              icon: Icons.dns_outlined,
              title: 'Adresse du serveur',
              subtitle: ServerSettings.isCustom ? ServerSettings.url : 'Serveur d’origine',
              onTap: () async {
                await showServerDialog(context);
                if (mounted) setState(() {});
              },
            ),
            if (user != null)
              _buildMenuTile(
                icon: Icons.logout_rounded,
                title: 'Se déconnecter',
                subtitle: 'Votre validation OTP reste mémorisée à la reconnexion',
                onTap: () async {
                  await _auth.signOut();
                  if (mounted) setState(() => _otpVerified = false);
                },
              ),

            const SizedBox(height: 24),
            Text(
              '${EeccConfig.appName} v${EeccConfig.appVersion}',
              style: const TextStyle(fontSize: 13, color: EeccColors.textSecondary),
            ),
          ],
        ),
      ),
    );
  }

  Widget _buildSectionTitle(String title) => Align(
        alignment: Alignment.centerLeft,
        child: Padding(
          padding: const EdgeInsets.only(left: 4, bottom: 8),
          child: Text(title, style: const TextStyle(fontSize: 13, fontWeight: FontWeight.bold, color: EeccColors.slate)),
        ),
      );

  Widget _buildMenuTile({
    required IconData icon,
    required String title,
    required String subtitle,
    Widget? trailing,
    required VoidCallback onTap,
  }) {
    return Container(
      margin: const EdgeInsets.only(bottom: 8),
      decoration: BoxDecoration(
        color: EeccColors.surface,
        borderRadius: BorderRadius.circular(12),
        border: Border.all(color: EeccColors.border),
      ),
      child: ListTile(
        leading: Icon(icon, color: EeccColors.primary),
        title: Text(title, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 14)),
        subtitle: Text(subtitle, style: const TextStyle(fontSize: 12, color: EeccColors.textSecondary)),
        trailing: trailing ?? const Icon(Icons.chevron_right_rounded, color: EeccColors.slateLight),
        onTap: onTap,
      ),
    );
  }
}
