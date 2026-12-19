import 'dart:io';

import 'package:flutter/material.dart';

import '../constants/colors.dart';
import '../constants/typography.dart';
import '../pairing/local_network.dart';
import 'camera_active_screen.dart';
import 'manual_connect_dialog.dart';
import 'qr_scanner_screen.dart';

class CamHomeScreen extends StatefulWidget {
  const CamHomeScreen({super.key});

  @override
  State<CamHomeScreen> createState() => _CamHomeScreenState();
}

class _CamHomeScreenState extends State<CamHomeScreen> {
  String _addressLine = 'Adresse locale non lue. Aucune session Studio n\'est ouverte.';

  @override
  void initState() {
    super.initState();
    _readNetwork();
  }

  Future<void> _readNetwork() async {
    try {
      final interfaces = await NetworkInterface.list(
        includeLoopback: false,
        type: InternetAddressType.IPv4,
      );
      final addresses = interfaces.expand((interface) => interface.addresses.map((address) => address.address));
      if (!mounted) return;
      setState(() => _addressLine = LocalNetworkStatus.fromAddresses(addresses).message);
    } catch (error) {
      if (!mounted) return;
      setState(() => _addressLine = 'Adresse locale illisible. Aucune session Studio n\'est ouverte.');
    }
  }

  @override
  Widget build(BuildContext context) {
    const steps = [
      'Sur le PC, ouvrez EECC Studio.',
      'Cliquez sur « Connecter un téléphone » : un QR s\'affiche.',
      'Scannez-le, puis vérifiez le nom du Studio.',
      'L\'image part seulement quand la régie a confirmé la liaison.',
    ];

    return Scaffold(
      backgroundColor: EeccCamColors.background,
      appBar: AppBar(
        title: Row(
          children: [
            Image.asset('assets/images/logo.png', width: 30, height: 30, errorBuilder: (_, __, ___) => const SizedBox()),
            const SizedBox(width: 10),
            const Text('EECC Caméra'),
          ],
        ),
      ),
      body: SafeArea(
        child: ListView(
          padding: const EdgeInsets.fromLTRB(20, 12, 20, 28),
          children: [
            // État de la liaison : un mot, puis l'adresse du téléphone.
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Container(
                  width: 14,
                  height: 14,
                  margin: const EdgeInsets.only(top: 5),
                  decoration: const BoxDecoration(color: EeccCamColors.tallyStandby, shape: BoxShape.circle),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text('Pas encore relié à la régie', style: CamType.ui(size: 22, weight: FontWeight.w700, height: 1.25)),
                      const SizedBox(height: 6),
                      Text(_addressLine, style: CamType.caption()),
                    ],
                  ),
                ),
              ],
            ),
            const SizedBox(height: 28),
            ElevatedButton.icon(
              style: ElevatedButton.styleFrom(minimumSize: const Size.fromHeight(56)),
              icon: const Icon(Icons.qr_code_scanner_rounded),
              label: const Text('Scanner le QR de la régie'),
              onPressed: () async {
                final proceed = await showDialog<bool>(
                  context: context,
                  builder: (context) => AlertDialog(
                    title: const Text('Avant de scanner'),
                    content: const Text(
                      'Le téléphone va demander l\'accès à la caméra. Il doit être sur le même Wi-Fi que le PC de la régie. '
                      'Si la liaison échoue, le point d\'accès isole peut-être les appareils, ou le pare-feu du PC bloque la connexion.',
                    ),
                    actions: [
                      TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Annuler')),
                      ElevatedButton(onPressed: () => Navigator.pop(context, true), child: const Text('Scanner')),
                    ],
                  ),
                );
                if (proceed == true && context.mounted) {
                  Navigator.push(context, MaterialPageRoute(builder: (context) => const QrScannerScreen()));
                }
              },
            ),
            const SizedBox(height: 12),
            OutlinedButton.icon(
              style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52)),
              icon: const Icon(Icons.content_paste_rounded),
              label: const Text('Coller le code de connexion'),
              onPressed: () {
                ManualConnectDialog.show(context, (config) {
                  Navigator.push(context, MaterialPageRoute(builder: (context) => CameraActiveScreen(config: config)));
                });
              },
            ),
            const SizedBox(height: 32),
            Text('Comment se connecter', style: CamType.ui(size: 15, weight: FontWeight.w700)),
            const SizedBox(height: 12),
            // Une vraie suite d'étapes : la numérotation est justifiée.
            for (var i = 0; i < steps.length; i++)
              Padding(
                padding: const EdgeInsets.only(bottom: 12),
                child: Row(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    SizedBox(
                      width: 28,
                      child: Text('${i + 1}', style: CamType.figures(size: 15, color: EeccCamColors.primaryLight)),
                    ),
                    Expanded(child: Text(steps[i], style: CamType.ui(size: 15, color: EeccCamColors.textSecondary, height: 1.45))),
                  ],
                ),
              ),
          ],
        ),
      ),
    );
  }
}
