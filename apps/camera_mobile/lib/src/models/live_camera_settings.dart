import 'package:flutter/material.dart';

/// Modèle des 13 paramètres vidéo/audio modifiables en direct sur EECC Caméra
/// avec aperçu temps réel et sans aucune coupure de connexion.
class LiveCameraSettings {
  double brightness;   // 1. Luminosité (-1.0 .. +1.0)
  double tint;         // 2. Teint (-1.0 .. +1.0)
  bool isMuted;        // 3. Couper le son
  double clarity;      // 4. Clarté (0.0 .. 1.0)
  double exposure;     // 5. Exposition (-2.0 .. +2.0 EV)
  double shadows;      // 6. Ombre (-1.0 .. +1.0)
  double highlights;   // 7. Eclairage (-1.0 .. +1.0)
  double contrast;     // 8. Contraste (0.5 .. 2.0)
  double blackPoint;   // 9. Point Noir (0.0 .. 0.4)
  double saturation;   // 10. Saturation (0.0 .. 2.0)
  double vibrance;     // 11. Couleurs vives (-1.0 .. +1.0)
  double temperature;  // 12. Température de couleurs (-1.0 froid .. +1.0 chaud)
  double sharpness;    // 13. Netteté (0.0 .. 1.0)

  LiveCameraSettings({
    this.brightness = 0.0,
    this.tint = 0.0,
    this.isMuted = false,
    this.clarity = 0.0,
    this.exposure = 0.0,
    this.shadows = 0.0,
    this.highlights = 0.0,
    this.contrast = 1.0,
    this.blackPoint = 0.0,
    this.saturation = 1.0,
    this.vibrance = 0.0,
    this.temperature = 0.0,
    this.sharpness = 0.0,
  });

  void reset() {
    brightness = 0.0;
    tint = 0.0;
    isMuted = false;
    clarity = 0.0;
    exposure = 0.0;
    shadows = 0.0;
    highlights = 0.0;
    contrast = 1.0;
    blackPoint = 0.0;
    saturation = 1.0;
    vibrance = 0.0;
    temperature = 0.0;
    sharpness = 0.0;
  }

  Map<String, dynamic> toJson() => {
        'brightness': brightness,
        'tint': tint,
        'is_muted': isMuted,
        'clarity': clarity,
        'exposure': exposure,
        'shadows': shadows,
        'highlights': highlights,
        'contrast': contrast,
        'black_point': blackPoint,
        'saturation': saturation,
        'vibrance': vibrance,
        'temperature': temperature,
        'sharpness': sharpness,
      };

  /// Génère une matrice ColorFilter 4x5 combinant tous les réglages colorimétriques
  /// pour un aperçu temps réel fluide sur CameraPreview sans redémarrer la caméra.
  ColorFilter buildPreviewColorFilter() {
    final c = (contrast + clarity * 0.25 + sharpness * 0.12).clamp(0.4, 2.5);
    final sat = (saturation + vibrance * 0.45).clamp(0.0, 2.6);
    final offset = (brightness * 70.0) +
        (shadows * 22.0) +
        (highlights * 18.0) -
        (blackPoint * 90.0) +
        (exposure * 12.0) +
        (1.0 - c) * 128.0;

    final tempR = 1.0 + (temperature * 0.16);
    final tempB = 1.0 - (temperature * 0.16);
    final tintG = 1.0 + (tint * 0.14);

    // Matrice de saturation luminance standard Rec.709
    const lumR = 0.2126;
    const lumG = 0.7152;
    const lumB = 0.0722;
    final invSat = 1.0 - sat;

    final r0 = (invSat * lumR + sat) * c * tempR;
    final r1 = (invSat * lumG) * c * tempR;
    final r2 = (invSat * lumB) * c * tempR;

    final g0 = (invSat * lumR) * c * tintG;
    final g1 = (invSat * lumG + sat) * c * tintG;
    final g2 = (invSat * lumB) * c * tintG;

    final b0 = (invSat * lumR) * c * tempB;
    final b1 = (invSat * lumG) * c * tempB;
    final b2 = (invSat * lumB + sat) * c * tempB;

    return ColorFilter.matrix([
      r0, r1, r2, 0, offset,
      g0, g1, g2, 0, offset,
      b0, b1, b2, 0, offset,
      0,  0,  0,  1, 0,
    ]);
  }
}
