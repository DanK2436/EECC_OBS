import 'dart:ui' show FontFeature;

import 'package:flutter/material.dart';
import 'package:google_fonts/google_fonts.dart';
import 'colors.dart';

/// Typographie EECC CAM (voir docs/design/plan-design-ecosysteme.md).
///
/// Atkinson Hyperlegible : lettres très distinctes, lisibles d'un coup d'œil
/// pendant qu'on cadre. Les chiffres (cadence, débit, réglages) sont à chasse fixe
/// pour ne pas « sauter » quand ils changent. Échelle : 11 · 13 · 15 · 18 · 22.
/// Sans Internet au premier lancement (Wi-Fi local de l'église), la police du
/// téléphone prend le relais : l'appli reste entièrement utilisable.
class CamType {
  static const String family = 'Atkinson Hyperlegible';

  static TextStyle ui({
    double size = 15,
    FontWeight weight = FontWeight.w400,
    Color color = EeccCamColors.textMain,
    double? height,
  }) =>
      _safe(TextStyle(fontSize: size, fontWeight: weight, color: color, height: height));

  /// Chiffres alignés (FPS, kbit/s, valeurs des curseurs).
  static TextStyle figures({double size = 13, Color color = EeccCamColors.textMain, FontWeight weight = FontWeight.w700}) =>
      ui(size: size, color: color, weight: weight).copyWith(fontFeatures: const [FontFeature.tabularFigures()]);

  static TextStyle caption() => ui(size: 13, color: EeccCamColors.textSecondary, height: 1.4);

  static TextTheme textTheme(TextTheme base) {
    try {
      return GoogleFonts.getTextTheme(family, base).apply(
        bodyColor: EeccCamColors.textMain,
        displayColor: EeccCamColors.textMain,
      );
    } catch (_) {
      return base;
    }
  }

  static TextStyle _safe(TextStyle style) {
    try {
      return GoogleFonts.getFont(family, textStyle: style);
    } catch (_) {
      return style;
    }
  }
}
