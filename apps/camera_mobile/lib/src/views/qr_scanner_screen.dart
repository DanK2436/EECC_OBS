import 'package:flutter/material.dart';
import 'package:mobile_scanner/mobile_scanner.dart';

import '../constants/colors.dart';
import '../constants/typography.dart';
import '../models/session_config.dart';
import 'camera_active_screen.dart';

class QrScannerScreen extends StatefulWidget {
  const QrScannerScreen({super.key});

  @override
  State<QrScannerScreen> createState() => _QrScannerScreenState();
}

class _QrScannerScreenState extends State<QrScannerScreen> {
  final MobileScannerController _controller = MobileScannerController();
  bool _handled = false;

  Future<void> _onDetect(BarcodeCapture capture) async {
    if (_handled) return;
    for (final barcode in capture.barcodes) {
      final rawValue = barcode.rawValue;
      if (rawValue == null || rawValue.isEmpty) continue;
      try {
        final config = StudioSessionConfig.parseQr(rawValue);
        _handled = true;
        await _controller.stop();
        if (!mounted) return;
        final accepted = await _confirm(config);
        if (!mounted) return;
        if (accepted == null) {
          _handled = false;
          await _controller.start();
          return;
        }
        Navigator.pushReplacement(
          context,
          MaterialPageRoute(builder: (context) => CameraActiveScreen(config: accepted)),
        );
        return;
      } on FormatException catch (error) {
        _handled = true;
        if (!mounted) return;
        ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(error.message)));
        _handled = false;
        return;
      }
    }
  }

  Future<StudioSessionConfig?> _confirm(StudioSessionConfig config) {
    final name = TextEditingController();
    return showDialog<StudioSessionConfig>(
      context: context,
      builder: (context) => AlertDialog(
        backgroundColor: EeccCamColors.surface,
        title: Text('Se relier à ${config.studioName} ?'),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              config.routerGateway != null
                  ? 'Régie à l\'adresse ${config.studioIp}:${config.port}, par le routeur ${config.routerGateway}.'
                  : 'Régie à l\'adresse ${config.studioIp}:${config.port}, sur le même Wi-Fi.',
              style: CamType.caption(),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: name,
              style: const TextStyle(color: Colors.white),
              decoration: const InputDecoration(
                labelText: 'Nom de ce téléphone',
                labelStyle: TextStyle(color: EeccCamColors.textSecondary),
              ),
            ),
          ],
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context),
            child: const Text('Annuler'),
          ),
          ElevatedButton(
            onPressed: () => Navigator.pop(context, config.withDisplayName(name.text)),
            child: const Text('Connecter'),
          ),
        ],
      ),
    );
  }

  @override
  void dispose() {
    _controller.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      backgroundColor: Colors.black,
      appBar: AppBar(
        backgroundColor: Colors.transparent,
        foregroundColor: Colors.white,
        title: const Text('Scanner le QR de la régie'),
      ),
      body: Stack(
        alignment: Alignment.center,
        children: [
          MobileScanner(
            controller: _controller,
            onDetect: _onDetect,
            errorBuilder: (context, error, child) {
              final denied = error.errorCode == MobileScannerErrorCode.permissionDenied;
              final message = denied
                  ? 'L\'accès à la caméra est refusé. Autorisez-le dans les réglages du téléphone, puis revenez scanner.'
                  : 'La caméra ne démarre pas (${error.errorCode.name}). Fermez les autres applis photo puis réessayez.';
              return ColoredBox(
                color: Colors.black,
                child: Center(
                  child: Padding(
                    padding: const EdgeInsets.all(24),
                    child: Text(message, textAlign: TextAlign.center, style: const TextStyle(color: Colors.white)),
                  ),
                ),
              );
            },
          ),
          Container(
            width: 260,
            height: 260,
            decoration: BoxDecoration(
              border: Border.all(color: EeccCamColors.primaryLight, width: 3),
              borderRadius: BorderRadius.circular(16),
            ),
          ),
          Positioned(
            left: 24,
            right: 24,
            bottom: 48,
            child: Text(
              'Visez le QR « Connecter un téléphone » affiché sur le PC de la régie.',
              textAlign: TextAlign.center,
              style: CamType.ui(size: 15, weight: FontWeight.w700),
            ),
          ),
        ],
      ),
    );
  }
}
