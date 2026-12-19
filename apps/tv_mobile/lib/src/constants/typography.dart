import 'package:flutter/material.dart';
import 'package:google_fonts/google_fonts.dart';
import 'colors.dart';

/// Typographie EECC TV (voir docs/design/plan-design-ecosysteme.md).
///
/// - Atkinson Hyperlegible : toute l'interface. Lettres très distinctes,
///   lisibles par les personnes âgées et sur les téléphones modestes.
/// - Literata : l'Écriture uniquement (versets, lecture biblique).
///
/// Échelle : 13 · 15 · 18 · 22 · 28. Deux graisses : 400 et 700.
/// Sans connexion au premier lancement, la police du téléphone prend le relais.
class EeccType {
  static const String uiFamily = 'Atkinson Hyperlegible';
  static const String scriptureFamily = 'Literata';

  static TextStyle ui({
    double size = 15,
    FontWeight weight = FontWeight.w400,
    Color color = EeccColors.textMain,
    double? height,
  }) =>
      _safe(uiFamily, TextStyle(fontSize: size, fontWeight: weight, color: color, height: height));

  /// Texte biblique : corps 18, interligne 1,6 (serif = interligne plus généreux).
  static TextStyle scripture({
    double size = 18,
    FontWeight weight = FontWeight.w400,
    Color color = EeccColors.textMain,
    double height = 1.6,
    FontStyle style = FontStyle.normal,
  }) =>
      _safe(
        scriptureFamily,
        TextStyle(fontSize: size, fontWeight: weight, color: color, height: height, fontStyle: style),
      );

  /// Numéro de verset : petit, or, aligné sur le texte.
  static TextStyle verseNumber({double size = 12}) => _safe(
        scriptureFamily,
        TextStyle(fontSize: size, fontWeight: FontWeight.w700, color: EeccColors.goldLiturgical, height: 1.6),
      );

  static TextStyle title() => ui(size: 22, weight: FontWeight.w700);
  static TextStyle section() => ui(size: 18, weight: FontWeight.w700);
  static TextStyle body() => ui(size: 15, height: 1.45);
  static TextStyle caption() => ui(size: 13, color: EeccColors.textSecondary, height: 1.35);

  static TextTheme textTheme(TextTheme base) {
    try {
      return GoogleFonts.getTextTheme(uiFamily, base).apply(
        bodyColor: EeccColors.textMain,
        displayColor: EeccColors.textMain,
      );
    } catch (_) {
      return base;
    }
  }

  static TextStyle _safe(String family, TextStyle style) {
    try {
      return GoogleFonts.getFont(family, textStyle: style);
    } catch (_) {
      return style;
    }
  }
}
