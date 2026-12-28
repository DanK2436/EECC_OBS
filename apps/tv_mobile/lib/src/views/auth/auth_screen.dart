import 'package:flutter/material.dart';
import '../../constants/colors.dart';
import '../../services/auth_service.dart';
import '../shared/server_dialog.dart';

class AuthScreen extends StatefulWidget {
  final VoidCallback onAuthenticated;
  final VoidCallback? onContinueAsGuest;

  const AuthScreen({
    super.key,
    required this.onAuthenticated,
    this.onContinueAsGuest,
  });

  @override
  State<AuthScreen> createState() => _AuthScreenState();
}

class _AuthScreenState extends State<AuthScreen> {
  final AuthService _auth = AuthService();

  bool _isSignUp = true;
  bool _awaitingOtp = false;
  bool _loading = false;
  String? _maskedEmail;
  String? _error;

  final _nameCtrl = TextEditingController();
  final _emailCtrl = TextEditingController();
  final _phoneCtrl = TextEditingController();
  final _passwordCtrl = TextEditingController();
  final _otpCtrl = TextEditingController();

  @override
  void dispose() {
    _nameCtrl.dispose();
    _emailCtrl.dispose();
    _phoneCtrl.dispose();
    _passwordCtrl.dispose();
    _otpCtrl.dispose();
    super.dispose();
  }

  Future<void> _submitAuth() async {
    final email = _emailCtrl.text.trim();
    final pass = _passwordCtrl.text;
    if (email.isEmpty || pass.length < 6) {
      setState(() => _error = 'Saisissez un e-mail valide et un mot de passe (6+ caractères).');
      return;
    }
    if (_isSignUp && _nameCtrl.text.trim().isEmpty) {
      setState(() => _error = 'Veuillez saisir votre nom complet.');
      return;
    }

    setState(() {
      _loading = true;
      _error = null;
    });

    try {
      if (_isSignUp) {
        final masked = await _auth.signUpAndSendOtp(
          fullName: _nameCtrl.text.trim(),
          email: email,
          password: pass,
          phone: _phoneCtrl.text.trim(),
        );
        if (mounted) {
          setState(() {
            _awaitingOtp = true;
            _maskedEmail = masked;
            _loading = false;
          });
        }
      } else {
        final alreadyVerified = await _auth.signIn(email: email, password: pass);
        if (alreadyVerified) {
          // Compte déjà validé : aucune demande de code OTP supplémentaire !
          widget.onAuthenticated();
        } else {
          final masked = await _auth.sendRegistrationOtp(email: email);
          if (mounted) {
            setState(() {
              _awaitingOtp = true;
              _maskedEmail = masked;
              _loading = false;
            });
          }
        }
      }
    } catch (e) {
      if (mounted) {
        setState(() {
          _loading = false;
          _error = e.toString().replaceFirst('Exception: ', '');
        });
      }
    }
  }

  Future<void> _verifyOtp() async {
    final code = _otpCtrl.text.trim().toUpperCase();
    if (code.length != 5) {
      setState(() => _error = 'Le code OTP comporte exactement 5 caractères.');
      return;
    }

    setState(() {
      _loading = true;
      _error = null;
    });

    try {
      await _auth.verifyRegistrationOtp(code);
      widget.onAuthenticated();
    } catch (e) {
      if (mounted) {
        setState(() {
          _loading = false;
          _error = e.toString().replaceFirst('Exception: ', '');
        });
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      backgroundColor: EeccColors.background,
      body: SafeArea(
        child: SingleChildScrollView(
          padding: const EdgeInsets.all(24),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              const SizedBox(height: 16),
              Center(
                child: ClipRRect(
                  borderRadius: BorderRadius.circular(18),
                  child: Image.asset('assets/images/logo_official.png', width: 76, height: 76),
                ),
              ),
              const SizedBox(height: 16),
              Text(
                _awaitingOtp
                    ? 'Confirmez votre adresse'
                    : (_isSignUp ? 'Créer un compte' : 'Se connecter'),
                textAlign: TextAlign.center,
                style: const TextStyle(fontSize: 22, fontWeight: FontWeight.bold, color: EeccColors.textMain),
              ),
              const SizedBox(height: 6),
              Text(
                _awaitingOtp
                    ? 'Saisissez le code reçu par e-mail à $_maskedEmail. Il ne vous sera demandé qu\'une fois.'
                    : (_isSignUp
                        ? 'Rejoignez la communauté, commentez les cultes et sauvegardez vos versets.'
                        : 'Retrouvez vos versets, favoris et commentaires.'),
                textAlign: TextAlign.center,
                style: const TextStyle(fontSize: 13, color: EeccColors.textSecondary),
              ),
              const SizedBox(height: 24),

              if (_awaitingOtp) ...[
                TextField(
                  controller: _otpCtrl,
                  maxLength: 5,
                  textCapitalization: TextCapitalization.characters,
                  textAlign: TextAlign.center,
                  style: const TextStyle(fontSize: 24, fontWeight: FontWeight.bold, letterSpacing: 8),
                  decoration: InputDecoration(
                    labelText: 'Code OTP (5 caractères)',
                    border: OutlineInputBorder(borderRadius: BorderRadius.circular(14)),
                  ),
                ),
                const SizedBox(height: 12),
                ElevatedButton(
                  style: ElevatedButton.styleFrom(
                    backgroundColor: EeccColors.primary,
                    foregroundColor: Colors.white,
                    padding: const EdgeInsets.symmetric(vertical: 15),
                    shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
                  ),
                  onPressed: _loading ? null : _verifyOtp,
                  child: _loading
                      ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(color: Colors.white, strokeWidth: 2))
                      : const Text('Valider mon compte', style: TextStyle(fontWeight: FontWeight.bold, fontSize: 16)),
                ),
                TextButton(
                  onPressed: _loading ? null : () => _auth.sendRegistrationOtp(),
                  child: const Text('Renvoyer le code'),
                ),
              ] else ...[
                if (_isSignUp) ...[
                  TextField(
                    controller: _nameCtrl,
                    decoration: InputDecoration(
                      labelText: 'Nom complet',
                      prefixIcon: const Icon(Icons.person_outline_rounded),
                      border: OutlineInputBorder(borderRadius: BorderRadius.circular(12)),
                    ),
                  ),
                  const SizedBox(height: 12),
                  TextField(
                    controller: _phoneCtrl,
                    keyboardType: TextInputType.phone,
                    decoration: InputDecoration(
                      labelText: 'Téléphone (optionnel)',
                      prefixIcon: const Icon(Icons.phone_outlined),
                      border: OutlineInputBorder(borderRadius: BorderRadius.circular(12)),
                    ),
                  ),
                  const SizedBox(height: 12),
                ],
                TextField(
                  controller: _emailCtrl,
                  keyboardType: TextInputType.emailAddress,
                  decoration: InputDecoration(
                    labelText: 'Adresse e-mail',
                    prefixIcon: const Icon(Icons.email_outlined),
                    border: OutlineInputBorder(borderRadius: BorderRadius.circular(12)),
                  ),
                ),
                const SizedBox(height: 12),
                TextField(
                  controller: _passwordCtrl,
                  obscureText: true,
                  decoration: InputDecoration(
                    labelText: 'Mot de passe (6+ caractères)',
                    prefixIcon: const Icon(Icons.lock_outline_rounded),
                    border: OutlineInputBorder(borderRadius: BorderRadius.circular(12)),
                  ),
                ),
                const SizedBox(height: 18),
                ElevatedButton(
                  style: ElevatedButton.styleFrom(
                    backgroundColor: EeccColors.primary,
                    foregroundColor: Colors.white,
                    padding: const EdgeInsets.symmetric(vertical: 15),
                    shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
                  ),
                  onPressed: _loading ? null : _submitAuth,
                  child: _loading
                      ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(color: Colors.white, strokeWidth: 2))
                      : Text(
                          _isSignUp ? 'Créer mon compte' : 'Se connecter',
                          style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 15),
                        ),
                ),
                const SizedBox(height: 10),
                TextButton(
                  onPressed: () => setState(() {
                    _isSignUp = !_isSignUp;
                    _error = null;
                  }),
                  child: Text(
                    _isSignUp
                        ? 'Déjà un compte ? Se connecter'
                        : 'Nouveau sur EECC TV ? Créer un compte',
                  ),
                ),
              ],

              if (_error != null) ...[
                const SizedBox(height: 12),
                Container(
                  padding: const EdgeInsets.all(12),
                  decoration: BoxDecoration(
                    color: EeccColors.danger.withOpacity(0.1),
                    borderRadius: BorderRadius.circular(10),
                  ),
                  child: Text(
                    _error!,
                    textAlign: TextAlign.center,
                    style: const TextStyle(color: EeccColors.danger, fontSize: 13),
                  ),
                ),
              ],

              if (widget.onContinueAsGuest != null && !_awaitingOtp) ...[
                const SizedBox(height: 16),
                OutlinedButton(
                  onPressed: () async {
                    await _auth.setGuestSkipped(true);
                    widget.onContinueAsGuest?.call();
                  },
                  child: const Text('Explorer d\'abord sans compte'),
                ),
              ],
              // Si le serveur a changé d'adresse, on ne peut pas se connecter pour la saisir.
              if (!_awaitingOtp)
                TextButton(
                  onPressed: () => showServerDialog(context),
                  child: const Text('Adresse du serveur'),
                ),
            ],
          ),
        ),
      ),
    );
  }
}
