import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:supabase_flutter/supabase_flutter.dart';
import 'src/constants/colors.dart';
import 'src/constants/config.dart';
import 'src/services/auth_service.dart';
import 'src/views/auth/auth_screen.dart';
import 'src/views/main_navigation_shell.dart';

void main() async {
  WidgetsFlutterBinding.ensureInitialized();

  try {
    await Supabase.initialize(
      url: EeccConfig.supabaseUrl,
      anonKey: EeccConfig.supabaseAnonKey,
    );
  } catch (e) {
    debugPrint('Supabase offline mode: $e');
  }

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
      theme: ThemeData(
        useMaterial3: true,
        scaffoldBackgroundColor: EeccColors.background,
        colorScheme: ColorScheme.fromSeed(
          seedColor: EeccColors.primary,
          primary: EeccColors.primary,
          surface: EeccColors.surface,
          background: EeccColors.background,
        ),
        appBarTheme: const AppBarTheme(
          backgroundColor: EeccColors.surface,
          foregroundColor: EeccColors.textMain,
          centerTitle: false,
          elevation: 0,
        ),
      ),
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
