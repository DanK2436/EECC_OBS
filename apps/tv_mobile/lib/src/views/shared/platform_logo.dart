import 'package:flutter/material.dart';
import '../../constants/colors.dart';
import '../../constants/typography.dart';
import '../../models/replay_model.dart';

/// Plateforme qui héberge un replay (YouTube, Facebook, TikTok, Vimeo…).
enum ReplayPlatform { youtube, facebook, tiktok, vimeo, other }

ReplayPlatform replayPlatformOf(String raw, {String url = ''}) {
  final value = raw.toLowerCase();
  final link = url.toLowerCase();
  if (value == 'youtube' || link.contains('youtube.com') || link.contains('youtu.be')) {
    return ReplayPlatform.youtube;
  }
  if (value == 'facebook' || link.contains('facebook.com') || link.contains('fb.watch')) {
    return ReplayPlatform.facebook;
  }
  if (value == 'tiktok' || link.contains('tiktok.com')) return ReplayPlatform.tiktok;
  if (value == 'vimeo' || link.contains('vimeo.com')) return ReplayPlatform.vimeo;
  return ReplayPlatform.other;
}

String replayPlatformLabel(ReplayPlatform platform) => switch (platform) {
      ReplayPlatform.youtube => 'YouTube',
      ReplayPlatform.facebook => 'Facebook',
      ReplayPlatform.tiktok => 'TikTok',
      ReplayPlatform.vimeo => 'Vimeo',
      ReplayPlatform.other => 'Replay',
    };

/// Logo de la plateforme, dessiné (net à toutes les tailles, sans fichier image).
class PlatformLogo extends StatelessWidget {
  const PlatformLogo({super.key, required this.platform, this.size = 44});

  final ReplayPlatform platform;
  final double size;

  @override
  Widget build(BuildContext context) {
    return Semantics(
      label: replayPlatformLabel(platform),
      child: SizedBox(
        width: size,
        height: size,
        child: switch (platform) {
          ReplayPlatform.youtube => _tile(
              const Color(0xFFFFFFFF),
              CustomPaint(painter: _YouTubePainter(), size: Size.square(size)),
              border: true,
            ),
          ReplayPlatform.facebook => _tile(
              const Color(0xFF1877F2),
              Padding(
                padding: EdgeInsets.only(top: size * 0.16),
                child: Text(
                  'f',
                  style: TextStyle(
                    fontFamily: 'Arial',
                    fontSize: size * 0.82,
                    height: 1,
                    fontWeight: FontWeight.w900,
                    color: Colors.white,
                  ),
                ),
              ),
              circle: true,
            ),
          ReplayPlatform.tiktok => _tile(const Color(0xFF010101), _tikTokNote()),
          ReplayPlatform.vimeo => _tile(
              const Color(0xFF1AB7EA),
              Text(
                'v',
                style: TextStyle(
                  fontFamily: 'Arial',
                  fontSize: size * 0.7,
                  height: 1,
                  fontStyle: FontStyle.italic,
                  fontWeight: FontWeight.w900,
                  color: Colors.white,
                ),
              ),
            ),
          ReplayPlatform.other => _tile(
              EeccColors.primary,
              Icon(Icons.play_arrow_rounded, color: Colors.white, size: size * 0.62),
            ),
        },
      ),
    );
  }

  Widget _tile(Color color, Widget child, {bool circle = false, bool border = false}) {
    return DecoratedBox(
      decoration: BoxDecoration(
        color: color,
        shape: circle ? BoxShape.circle : BoxShape.rectangle,
        borderRadius: circle ? null : BorderRadius.circular(size * 0.24),
        border: border ? Border.all(color: EeccColors.border) : null,
      ),
      child: Center(child: child),
    );
  }

  /// La note de TikTok : blanche, avec ses reflets cyan et rose décalés.
  Widget _tikTokNote() {
    final glyph = size * 0.6;
    final shift = size * 0.035;
    return Stack(
      alignment: Alignment.center,
      children: [
        Transform.translate(
          offset: Offset(-shift, -shift),
          child: Icon(Icons.music_note_rounded, size: glyph, color: const Color(0xFF25F4EE)),
        ),
        Transform.translate(
          offset: Offset(shift, shift),
          child: Icon(Icons.music_note_rounded, size: glyph, color: const Color(0xFFFE2C55)),
        ),
        Icon(Icons.music_note_rounded, size: glyph, color: Colors.white),
      ],
    );
  }
}

/// Bouton « lecture » rouge de YouTube : rectangle arrondi et triangle blanc.
class _YouTubePainter extends CustomPainter {
  @override
  void paint(Canvas canvas, Size size) {
    final w = size.width;
    final h = size.height;
    final body = RRect.fromRectAndRadius(
      Rect.fromCenter(center: Offset(w / 2, h / 2), width: w * 0.74, height: h * 0.52),
      Radius.circular(w * 0.14),
    );
    canvas.drawRRect(body, Paint()..color = const Color(0xFFFF0000));
    final triangle = Path()
      ..moveTo(w * 0.43, h * 0.37)
      ..lineTo(w * 0.64, h * 0.5)
      ..lineTo(w * 0.43, h * 0.63)
      ..close();
    canvas.drawPath(triangle, Paint()..color = Colors.white);
  }

  @override
  bool shouldRepaint(covariant CustomPainter oldDelegate) => false;
}

const _months = [
  'janv.', 'févr.', 'mars', 'avr.', 'mai', 'juin',
  'juil.', 'août', 'sept.', 'oct.', 'nov.', 'déc.',
];

String _frenchDate(DateTime date) => '${date.day} ${_months[date.month - 1]} ${date.year}';

/// Ligne de replay : logo de la plateforme, titre, date et orateur.
/// Le replay s'ouvre dans l'application de la plateforme (EECC TV n'héberge pas la vidéo).
class ReplayTile extends StatelessWidget {
  const ReplayTile({super.key, required this.replay, required this.onOpen});

  final ReplayItem replay;
  final VoidCallback onOpen;

  @override
  Widget build(BuildContext context) {
    final platform = replayPlatformOf(replay.platform, url: replay.url);
    final meta = [
      'Sur ${replayPlatformLabel(platform)}',
      _frenchDate(replay.date.toLocal()),
      if ((replay.speaker ?? '').isNotEmpty) replay.speaker!,
    ].join(' · ');

    return ListTile(
      contentPadding: EdgeInsets.zero,
      minVerticalPadding: 10,
      onTap: onOpen,
      leading: PlatformLogo(platform: platform),
      title: Text(
        replay.title,
        maxLines: 2,
        overflow: TextOverflow.ellipsis,
        style: EeccType.ui(size: 15, weight: FontWeight.w700),
      ),
      subtitle: Text(meta, maxLines: 1, overflow: TextOverflow.ellipsis, style: EeccType.caption()),
      trailing: Tooltip(
        message: 'Ouvrir sur ${replayPlatformLabel(platform)}',
        child: const Icon(Icons.open_in_new_rounded, size: 18, color: EeccColors.textMuted),
      ),
    );
  }
}
