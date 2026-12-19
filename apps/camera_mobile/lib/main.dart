import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'src/constants/colors.dart';
import 'src/constants/typography.dart';
import 'src/views/home_screen.dart';

void main() async {
  WidgetsFlutterBinding.ensureInitialized();

  // Mode immersif sombre pour l'application caméra
  SystemChrome.setSystemUIOverlayStyle(
    const SystemUiOverlayStyle(
      statusBarColor: Colors.transparent,
      statusBarIconBrightness: Brightness.light,
      systemNavigationBarColor: EeccCamColors.background,
      systemNavigationBarIconBrightness: Brightness.light,
    ),
  );

  runApp(const EeccCameraApp());
}

class EeccCameraApp extends StatelessWidget {
  const EeccCameraApp({super.key});

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'EECC Caméra',
      debugShowCheckedModeBanner: false,
      theme: _camTheme(),
      home: const CamHomeScreen(),
    );
  }
}

/// Thème EECC CAM : noir OLED (pixels éteints, aucun reflet dans la salle de culte),
/// couleurs d'origine, Atkinson Hyperlegible, cibles tactiles larges.
ThemeData _camTheme() {
  final base = ThemeData(useMaterial3: true, brightness: Brightness.dark);
  return base.copyWith(
    scaffoldBackgroundColor: EeccCamColors.background,
    colorScheme: ColorScheme.fromSeed(
      seedColor: EeccCamColors.primary,
      brightness: Brightness.dark,
      primary: EeccCamColors.primaryLight,
      surface: EeccCamColors.surface,
      error: EeccCamColors.tallyProgram,
    ),
    textTheme: CamType.textTheme(base.textTheme),
    dividerTheme: const DividerThemeData(color: EeccCamColors.border, thickness: 1, space: 1),
    appBarTheme: AppBarTheme(
      backgroundColor: EeccCamColors.background,
      foregroundColor: EeccCamColors.textMain,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      scrolledUnderElevation: 0,
      titleTextStyle: CamType.ui(size: 18, weight: FontWeight.w700),
    ),
    dialogTheme: DialogTheme(
      backgroundColor: EeccCamColors.surface,
      surfaceTintColor: Colors.transparent,
      titleTextStyle: CamType.ui(size: 18, weight: FontWeight.w700),
      contentTextStyle: CamType.ui(size: 15, color: EeccCamColors.textSecondary, height: 1.45),
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(16),
        side: const BorderSide(color: EeccCamColors.border),
      ),
    ),
    elevatedButtonTheme: ElevatedButtonThemeData(
      style: ElevatedButton.styleFrom(
        backgroundColor: EeccCamColors.primary,
        foregroundColor: Colors.white,
        elevation: 0,
        minimumSize: const Size(48, 52),
        textStyle: CamType.ui(size: 15, weight: FontWeight.w700),
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
      ),
    ),
    outlinedButtonTheme: OutlinedButtonThemeData(
      style: OutlinedButton.styleFrom(
        foregroundColor: EeccCamColors.textMain,
        minimumSize: const Size(48, 52),
        side: const BorderSide(color: EeccCamColors.border),
        textStyle: CamType.ui(size: 15, weight: FontWeight.w700),
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
      ),
    ),
    textButtonTheme: TextButtonThemeData(
      style: TextButton.styleFrom(
        foregroundColor: EeccCamColors.primaryLight,
        minimumSize: const Size(48, 48),
        textStyle: CamType.ui(size: 15, weight: FontWeight.w700),
      ),
    ),
    inputDecorationTheme: InputDecorationTheme(
      filled: true,
      fillColor: EeccCamColors.surfaceLight,
      labelStyle: CamType.ui(size: 15, color: EeccCamColors.textSecondary),
      hintStyle: CamType.ui(size: 15, color: EeccCamColors.textSecondary),
      border: OutlineInputBorder(
        borderRadius: BorderRadius.circular(12),
        borderSide: const BorderSide(color: EeccCamColors.border),
      ),
      enabledBorder: OutlineInputBorder(
        borderRadius: BorderRadius.circular(12),
        borderSide: const BorderSide(color: EeccCamColors.border),
      ),
      focusedBorder: OutlineInputBorder(
        borderRadius: BorderRadius.circular(12),
        borderSide: const BorderSide(color: EeccCamColors.primaryLight, width: 2),
      ),
    ),
    chipTheme: ChipThemeData(
      backgroundColor: EeccCamColors.surfaceLight,
      selectedColor: EeccCamColors.primaryLight,
      side: const BorderSide(color: EeccCamColors.border),
      labelStyle: CamType.ui(size: 13, weight: FontWeight.w700),
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(10)),
    ),
    snackBarTheme: SnackBarThemeData(
      backgroundColor: EeccCamColors.surfaceLight,
      contentTextStyle: CamType.ui(size: 15),
      behavior: SnackBarBehavior.floating,
    ),
  );
}
