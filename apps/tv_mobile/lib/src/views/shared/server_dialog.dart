import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../../services/server_settings.dart';

/// Saisir l'adresse du serveur. Le changement prend effet à la réouverture.
Future<void> showServerDialog(BuildContext context) =>
    showDialog<void>(context: context, builder: (_) => const _ServerDialog());

class _ServerDialog extends StatefulWidget {
  const _ServerDialog();

  @override
  State<_ServerDialog> createState() => _ServerDialogState();
}

class _ServerDialogState extends State<_ServerDialog> {
  late final _address = TextEditingController(text: ServerSettings.isCustom ? ServerSettings.url : '');
  bool _busy = false;
  bool _saved = false;
  String? _error;

  @override
  void dispose() {
    _address.dispose();
    super.dispose();
  }

  Future<void> _apply(Future<void> Function() change) async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await change();
      if (mounted) setState(() => _saved = true);
    } on FormatException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_saved) {
      return AlertDialog(
        title: const Text('Enregistré'),
        content: const Text('Fermez l’application puis rouvrez-la pour utiliser ce serveur.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('Plus tard')),
          FilledButton(onPressed: () => SystemNavigator.pop(), child: const Text('Fermer')),
        ],
      );
    }
    return AlertDialog(
      title: const Text('Adresse du serveur'),
      content: SingleChildScrollView(
        child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
          const Text('À changer seulement si votre église vous donne une adresse.'),
          const SizedBox(height: 12),
          TextField(
            controller: _address,
            keyboardType: TextInputType.url,
            autocorrect: false,
            decoration: const InputDecoration(labelText: 'Adresse', hintText: 'https://api.mon-eglise.org'),
          ),
          if (_error != null) ...[
            const SizedBox(height: 8),
            Text(_error!, style: TextStyle(color: Theme.of(context).colorScheme.error)),
          ],
          if (ServerSettings.isCustom)
            TextButton(
              onPressed: _busy ? null : () => _apply(ServerSettings.reset),
              child: const Text('Revenir au serveur d’origine'),
            ),
        ]),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Annuler')),
        FilledButton(
          onPressed: _busy ? null : () => _apply(() => ServerSettings.save(_address.text)),
          child: Text(_busy ? 'Recherche…' : 'Enregistrer'),
        ),
      ],
    );
  }
}
