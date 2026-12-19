import 'package:flutter/material.dart';
import '../../constants/colors.dart';
import '../../constants/typography.dart';

/// L'anneau rouge du logo EECC : le seul signe fort de l'application.
/// Il veut dire une seule chose : « en direct ».
class LiveRing extends StatelessWidget {
  const LiveRing({super.key, this.size = 12, this.color = EeccColors.liveRed, this.stroke});

  final double size;
  final Color color;
  final double? stroke;

  @override
  Widget build(BuildContext context) {
    return Container(
      width: size,
      height: size,
      decoration: BoxDecoration(
        shape: BoxShape.circle,
        border: Border.all(color: color, width: stroke ?? (size / 4.5).clamp(2.0, 4.0).toDouble()),
      ),
    );
  }
}

/// « ◯ En direct » — ou l'état hors direct, sans anneau.
/// À l'arrivée du direct, l'anneau se dessine une fois (seule animation automatique de l'appli).
class LiveStatusLabel extends StatelessWidget {
  const LiveStatusLabel({
    super.key,
    required this.isLive,
    this.offLabel = 'Prochain culte',
    this.onDark = false,
  });

  final bool isLive;
  final String offLabel;
  final bool onDark;

  @override
  Widget build(BuildContext context) {
    final textColor = onDark ? Colors.white : (isLive ? EeccColors.liveRed : EeccColors.textSecondary);
    return Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        if (isLive) ...[
          _RingAppear(child: LiveRing(size: 12, color: onDark ? Colors.white : EeccColors.liveRed)),
          const SizedBox(width: 8),
        ],
        Text(
          isLive ? 'En direct' : offLabel,
          style: EeccType.ui(size: 13, weight: FontWeight.w700, color: textColor),
        ),
      ],
    );
  }
}

/// Cadre arrondi qui prend l'anneau rouge quand le culte est en direct.
class LiveRingFrame extends StatelessWidget {
  const LiveRingFrame({super.key, required this.isLive, required this.child, this.radius = 14});

  final bool isLive;
  final Widget child;
  final double radius;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: EdgeInsets.all(isLive ? 3 : 0),
      decoration: BoxDecoration(
        borderRadius: BorderRadius.circular(radius + 3),
        border: isLive ? Border.all(color: EeccColors.liveRed, width: 3) : null,
      ),
      child: ClipRRect(
        borderRadius: BorderRadius.circular(radius),
        child: child,
      ),
    );
  }
}

class _RingAppear extends StatelessWidget {
  const _RingAppear({required this.child});
  final Widget child;

  @override
  Widget build(BuildContext context) {
    // Respecte « réduire les animations » du téléphone.
    if (MediaQuery.maybeDisableAnimationsOf(context) == true) return child;
    return TweenAnimationBuilder<double>(
      tween: Tween<double>(begin: 0.4, end: 1.0),
      duration: const Duration(milliseconds: 600),
      curve: Curves.easeOutBack,
      builder: (_, value, c) => Transform.scale(scale: value, child: Opacity(opacity: value.clamp(0.0, 1.0).toDouble(), child: c)),
      child: child,
    );
  }
}
