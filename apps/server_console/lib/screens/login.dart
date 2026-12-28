import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../api.dart';
import '../widgets.dart';

class LoginScreen extends StatefulWidget {
  const LoginScreen({super.key, required this.api});

  final Api api;

  @override
  State<LoginScreen> createState() => _LoginScreenState();
}

class _LoginScreenState extends State<LoginScreen> {
  final _email = TextEditingController();
  final _password = TextEditingController();
  final _code = TextEditingController();
  bool _askCode = false;
  bool _busy = false;
  String? _secret;
  String? _error;

  @override
  void dispose() {
    _email.dispose();
    _password.dispose();
    _code.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await widget.api.signIn(_email.text.trim(), _password.text, _code.text.replaceAll(' ', ''));
    } on ApiFailure catch (failure) {
      if (!mounted) return;
      setState(() {
        if (failure.code == 'totp_setup') {
          _askCode = true;
          _secret = failure.data['secret'] as String?;
        } else if (failure.code == 'totp_required') {
          _askCode = true;
        } else {
          _error = failure.message;
          if (failure.code == 'totp_wrong') _code.clear();
        }
      });
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final secret = _secret;
    return Scaffold(
      body: Center(
        child: SingleChildScrollView(
          padding: const EdgeInsets.all(24),
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 420),
            child: AutofillGroup(
              child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                Icon(Icons.dns_rounded, size: 56, color: theme.colorScheme.primary),
                const SizedBox(height: 12),
                Text('Serveur EECC', textAlign: TextAlign.center, style: theme.textTheme.headlineSmall),
                const SizedBox(height: 4),
                const Text('Réservé à l’administration', textAlign: TextAlign.center),
                const SizedBox(height: 24),
                TextField(
                  controller: _email,
                  autofillHints: const [AutofillHints.username],
                  keyboardType: TextInputType.emailAddress,
                  decoration: const InputDecoration(labelText: 'Adresse e-mail'),
                ),
                const SizedBox(height: 12),
                TextField(
                  controller: _password,
                  obscureText: true,
                  autofillHints: const [AutofillHints.password],
                  decoration: const InputDecoration(labelText: 'Mot de passe'),
                  onSubmitted: (_) => _submit(),
                ),
                if (secret != null) ...[
                  const SizedBox(height: 16),
                  const Banner_(
                    warning: false,
                    text: 'Première connexion : dans Microsoft ou Google Authenticator, choisissez '
                        '« Saisir une clé de configuration », recopiez cette clé (type : basé sur l’heure), '
                        'puis saisissez le code affiché.',
                  ),
                  SelectableText(
                    secret.replaceAllMapped(RegExp('.{4}'), (m) => '${m[0]} ').trim(),
                    textAlign: TextAlign.center,
                    style: theme.textTheme.titleLarge?.copyWith(letterSpacing: 2),
                  ),
                  TextButton.icon(
                    onPressed: () => Clipboard.setData(ClipboardData(text: secret)),
                    icon: const Icon(Icons.copy),
                    label: const Text('Copier la clé'),
                  ),
                ],
                if (_askCode) ...[
                  const SizedBox(height: 12),
                  TextField(
                    controller: _code,
                    autofocus: true,
                    keyboardType: TextInputType.number,
                    autofillHints: const [AutofillHints.oneTimeCode],
                    decoration: const InputDecoration(labelText: 'Code Authenticator (6 chiffres)'),
                    onSubmitted: (_) => _submit(),
                  ),
                ],
                if (_error != null) ...[
                  const SizedBox(height: 12),
                  Banner_(text: _error!),
                ],
                const SizedBox(height: 20),
                FilledButton(
                  onPressed: _busy ? null : _submit,
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Text(_busy ? 'Vérification…' : 'Se connecter'),
                  ),
                ),
              ]),
            ),
          ),
        ),
      ),
    );
  }
}
