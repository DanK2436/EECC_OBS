import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:supabase_flutter/supabase_flutter.dart';
import 'src/constants/colors.dart';
import 'src/constants/config.dart';
import 'src/constants/typography.dart';
import 'src/services/auth_service.dart';
import 'src/services/live_watch_service.dart';
import 'src/services/server_settings.dart';
import 'src/views/auth/auth_screen.dart';
import 'src/views/main_navigation_shell.dart';

void main() async {
  WidgetsFlutterBinding.ensureInitialized();

  try {
    await ServerSettings.load();
    await Supabase.initialize(
      url: EeccConfig.supabaseUrl,
      anonKey: EeccConfig.supabaseAnonKey,
    );
  } catch (e) {
    debugPrint('Supabase offline mode: $e');
  }

  // Veille des directs : savoir si l'application a été ouverte par un appui
  // sur une notification du direct (le service lui-même tourne côté Android).
  await LiveWatchService.instance.initialize();

  SystemChrome.setSystemUIOverlayStyle(
    const SystemUiOverlayStyle(
      statusBarColor: Colors.transparent,
      statusBarIconBrightness: Brightness.dark,
      systemNavigationBarColor: EeccColors.surface,
      systemNavigationBarIconBrightness: Brightness.dark,
    ),
  );

  runApp(const EeccTvApp());
}

class EeccTvApp extends StatelessWidget {
  const EeccTvApp({super.key});

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: EeccConfig.appName,
      debugShowCheckedModeBanner: false,
      theme: _eeccTheme(),
      home: const _AuthGate(),
    );
  }
}

class _AuthGate extends StatefulWidget {
  const _AuthGate();

  @override
  State<_AuthGate> createState() => _AuthGateState();
}

class _AuthGateState extends State<_AuthGate> {
  final AuthService _auth = AuthService();
  bool _checking = true;
  bool _showApp = false;

  @override
  void initState() {
    super.initState();
    _resolveInitialGate();
  }

  Future<void> _resolveInitialGate() async {
    final user = _auth.currentUser;
    final guest = await _auth.isGuestSkipped();
    bool enterApp = false;

    if (user != null) {
      // Si l'utilisateur s'est déjà connecté et a validé son OTP initial,
      // il entre directement sans nouvelle demande de code OTP !
      enterApp = await _auth.isUserOtpVerified();
    } else if (guest) {
      enterApp = true;
    }

    if (mounted) {
      setState(() {
        _showApp = enterApp;
        _checking = false;
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_checking) {
      return const Scaffold(
        body: Center(child: CircularProgressIndicator(color: EeccColors.primary)),
      );
    }

    if (_showApp) {
      return const MainNavigationShell();
    }

    return AuthScreen(
      onAuthenticated: () => setState(() => _showApp = true),
      onContinueAsGuest: () => setState(() => _showApp = true),
    );
  }
}

/// Thème EECC TV : couleurs inchangées, Atkinson Hyperlegible partout,
/// aplats unis, filets fins plutôt qu'ombres, cibles tactiles de 48 px.
ThemeData _eeccTheme() {
  final base = ThemeData(useMaterial3: true);
  final text = EeccType.textTheme(base.textTheme);
  return base.copyWith(
    scaffoldBackgroundColor: EeccColors.background,
    colorScheme: ColorScheme.fromSeed(
      seedColor: EeccColors.primary,
      primary: EeccColors.primary,
      secondary: EeccColors.goldLiturgical,
      error: EeccColors.danger,
      surface: EeccColors.surface,
    ),
    textTheme: text,
    dividerTheme: const DividerThemeData(color: EeccColors.border, thickness: 1, space: 1),
    appBarTheme: AppBarTheme(
      backgroundColor: EeccColors.surface,
      foregroundColor: EeccColors.textMain,
      surfaceTintColor: Colors.transparent,
      centerTitle: false,
      elevation: 0,
      scrolledUnderElevation: 0,
      shape: const Border(bottom: BorderSide(color: EeccColors.border)),
      titleTextStyle: EeccType.ui(size: 18, weight: FontWeight.w700),
    ),
    cardTheme: CardTheme(
      color: EeccColors.surface,
      elevation: 0,
      surfaceTintColor: Colors.transparent,
      margin: EdgeInsets.zero,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(12),
        side: const BorderSide(color: EeccColors.border),
      ),
    ),
    listTileTheme: ListTileThemeData(
      minVerticalPadding: 12,
      iconColor: EeccColors.primary,
      titleTextStyle: EeccType.ui(size: 15, weight: FontWeight.w700),
      subtitleTextStyle: EeccType.caption(),
    ),
    filledButtonTheme: FilledButtonThemeData(
      style: FilledButton.styleFrom(
        backgroundColor: EeccColors.primary,
        foregroundColor: Colors.white,
        minimumSize: const Size(48, 48),
        textStyle: EeccType.ui(size: 15, weight: FontWeight.w700),
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(10)),
      ),
    ),
    elevatedButtonTheme: ElevatedButtonThemeData(
      style: ElevatedButton.styleFrom(
        backgroundColor: EeccColors.primary,
        foregroundColor: Colors.white,
        elevation: 0,
        minimumSize: const Size(48, 48),
        textStyle: EeccType.ui(size: 15, weight: FontWeight.w700),
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(10)),
      ),
    ),
    outlinedButtonTheme: OutlinedButtonThemeData(
      style: OutlinedButton.styleFrom(
        foregroundColor: EeccColors.primary,
        minimumSize: const Size(48, 48),
        side: const BorderSide(color: EeccColors.border),
        textStyle: EeccType.ui(size: 15, weight: FontWeight.w700),
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(10)),
      ),
    ),
    textButtonTheme: TextButtonThemeData(
      style: TextButton.styleFrom(
        foregroundColor: EeccColors.primaryLight,
        minimumSize: const Size(48, 48),
        textStyle: EeccType.ui(size: 15, weight: FontWeight.w700),
      ),
    ),
    inputDecorationTheme: InputDecorationTheme(
      filled: true,
      fillColor: EeccColors.surface,
      labelStyle: EeccType.ui(size: 15, color: EeccColors.textSecondary),
      hintStyle: EeccType.ui(size: 15, color: EeccColors.textMuted),
      border: OutlineInputBorder(
        borderRadius: BorderRadius.circular(10),
        borderSide: const BorderSide(color: EeccColors.border),
      ),
      enabledBorder: OutlineInputBorder(
        borderRadius: BorderRadius.circular(10),
        borderSide: const BorderSide(color: EeccColors.border),
      ),
      focusedBorder: OutlineInputBorder(
        borderRadius: BorderRadius.circular(10),
        borderSide: const BorderSide(color: EeccColors.primaryLight, width: 2),
      ),
    ),
    tabBarTheme: TabBarTheme(
      labelColor: EeccColors.primary,
      unselectedLabelColor: EeccColors.textSecondary,
      indicatorColor: EeccColors.primary,
      dividerColor: EeccColors.border,
      labelStyle: EeccType.ui(size: 15, weight: FontWeight.w700),
      unselectedLabelStyle: EeccType.ui(size: 15),
    ),
    chipTheme: ChipThemeData(
      backgroundColor: EeccColors.surface,
      selectedColor: EeccColors.primary,
      side: const BorderSide(color: EeccColors.border),
      labelStyle: EeccType.ui(size: 13, weight: FontWeight.w700),
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(8)),
    ),
    snackBarTheme: SnackBarThemeData(
      backgroundColor: EeccColors.textMain,
      contentTextStyle: EeccType.ui(size: 15, color: Colors.white),
      behavior: SnackBarBehavior.floating,
    ),
    progressIndicatorTheme: const ProgressIndicatorThemeData(color: EeccColors.primary),
  );
}
