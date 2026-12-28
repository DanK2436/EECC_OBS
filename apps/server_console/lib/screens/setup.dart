import 'package:flutter/material.dart';

import '../api.dart';
import '../widgets.dart';

/// La toute première ouverture, sur le PC du serveur : créer l'administrateur.
class SetupScreen extends StatefulWidget {
  const SetupScreen(
      {super.key, required this.api, required this.address, required this.addresses, required this.onDone});

  final Api api;
  final String address;
  final List<String> addresses;
  final void Function(String email) onDone;

  @override
  State<SetupScreen> createState() => _SetupScreenState();
}

class _SetupScreenState extends State<SetupScreen> {
  final _email = TextEditingController();
  final _password = TextEditingController();
  final _again = TextEditingController();
  late final _address = TextEditingController(text: _proposed());
  bool _busy = false;
  String? _error;

  // « 127.0.0.1 » ne sert qu'à ce PC : on propose plutôt son adresse sur le réseau.
  String _proposed() => widget.address.contains('127.0.0.1') && widget.addresses.isNotEmpty
      ? widget.addresses.first
      : widget.address;

  @override
  void dispose() {
    for (final c in [_email, _password, _again, _address]) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _submit() async {
    if (_busy) return;
    if (_password.text != _again.text) return setState(() => _error = 'Les deux mots de passe diffèrent.');
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await widget.api.open('POST', 'setup', body: {
        'email': _email.text.trim(),
        'password': _password.text,
        'public_url': _address.text.trim(),
      });
      widget.onDone(_email.text.trim());
    } on ApiFailure catch (failure) {
      if (mounted) setState(() => _error = failure.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => Scaffold(
        body: Center(
          child: SingleChildScrollView(
            padding: const EdgeInsets.all(24),
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 480),
              child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                Text('Première mise en route', textAlign: TextAlign.center,
                    style: Theme.of(context).textTheme.headlineSmall),
                const SizedBox(height: 8),
                const Text('Créez le compte qui administrera le serveur.', textAlign: TextAlign.center),
                const SizedBox(height: 20),
                TextField(
                    controller: _email,
                    keyboardType: TextInputType.emailAddress,
                    decoration: const InputDecoration(labelText: 'Votre adresse e-mail')),
                const SizedBox(height: 12),
                TextField(
                    controller: _password,
                    obscureText: true,
                    decoration: const InputDecoration(labelText: 'Mot de passe (10 caractères au moins)')),
                const SizedBox(height: 12),
                TextField(
                    controller: _again,
                    obscureText: true,
                    decoration: const InputDecoration(labelText: 'Le même mot de passe')),
                const SizedBox(height: 12),
                TextField(controller: _address, decoration: const InputDecoration(labelText: 'Adresse du serveur')),
                Wrap(spacing: 8, children: [
                  for (final a in widget.addresses) ActionChip(label: Text(a), onPressed: () => _address.text = a),
                ]),
                const SizedBox(height: 4),
                const Text('L’adresse que les téléphones et la régie utiliseront. Modifiable ensuite.'),
                if (_error != null) ...[const SizedBox(height: 12), Banner_(text: _error!)],
                const SizedBox(height: 20),
                FilledButton(
                  onPressed: _busy ? null : _submit,
                  child: Padding(
                      padding: const EdgeInsets.all(12), child: Text(_busy ? 'Création…' : 'Créer le compte')),
                ),
              ]),
            ),
          ),
        ),
      );
}
