import 'dart:convert';
import 'package:flutter/foundation.dart';
import 'package:http/http.dart' as http;
import 'package:shared_preferences/shared_preferences.dart';
import 'package:supabase_flutter/supabase_flutter.dart';
import '../constants/config.dart';

class AuthService extends ChangeNotifier {
  static final AuthService _instance = AuthService._internal();
  factory AuthService() => _instance;
  AuthService._internal();

  static const _guestSkippedKey = 'eecc_guest_mode_v1';
  static String _verifiedUserPrefKey(String uid) => 'eecc_otp_verified_$uid';

  SupabaseClient get _client => Supabase.instance.client;

  User? get currentUser => _client.auth.currentUser;
  Session? get currentSession => _client.auth.currentSession;

  Future<bool> isUserOtpVerified() async {
    final user = currentUser;
    if (user == null) return false;

    final prefs = await SharedPreferences.getInstance();
    if (prefs.getBool(_verifiedUserPrefKey(user.id)) == true) {
      return true;
    }

    try {
      final profile = await _client
          .from('profiles')
          .select('otp_verified')
          .eq('id', user.id)
          .maybeSingle();
      if (profile?['otp_verified'] == true) {
        await prefs.setBool(_verifiedUserPrefKey(user.id), true);
        return true;
      }
    } catch (_) {}
    return false;
  }

  Future<bool> isGuestSkipped() async {
    final prefs = await SharedPreferences.getInstance();
    return prefs.getBool(_guestSkippedKey) ?? false;
  }

  Future<void> setGuestSkipped(bool skipped) async {
    final prefs = await SharedPreferences.getInstance();
    await prefs.setBool(_guestSkippedKey, skipped);
    notifyListeners();
  }

  /// Création de compte + envoi automatique du code OTP par email via Brevo Edge Function
  Future<String> signUpAndSendOtp({
    required String fullName,
    required String email,
    required String password,
    String? phone,
  }) async {
    final res = await _client.auth.signUp(
      email: email.trim(),
      password: password,
      data: {
        'display_name': fullName.trim(),
        if (phone != null && phone.trim().isNotEmpty) 'phone': phone.trim(),
      },
    );

    if (res.session == null) {
      await _client.auth.signInWithPassword(email: email.trim(), password: password);
    }

    return await sendRegistrationOtp(email: email.trim());
  }

  Future<String> sendRegistrationOtp({String? email}) async {
    final session = currentSession;
    if (session == null) throw Exception('Session utilisateur requise.');

    final uri = Uri.parse('${EeccConfig.supabaseUrl}/functions/v1/brevo-send-otp');
    final resp = await http.post(
      uri,
      headers: {
        'Content-Type': 'application/json',
        'apikey': EeccConfig.supabaseAnonKey,
        'Authorization': 'Bearer ${session.accessToken}',
      },
      body: jsonEncode({
        'purpose': 'registration',
        'email': email ?? currentUser?.email,
      }),
    );

    final body = jsonDecode(resp.body) as Map<String, dynamic>;
    if (resp.statusCode != 200 || body['success'] != true) {
      throw Exception(body['error'] ?? 'Impossible d\'envoyer le code OTP.');
    }
    return body['masked_email']?.toString() ?? '***';
  }

  /// Valide le code OTP initial et enregistre définitivement le compte comme vérifié
  /// afin de ne plus jamais redemander de code lors des prochaines connexions.
  Future<void> verifyRegistrationOtp(String otpCode) async {
    final session = currentSession;
    final user = currentUser;
    if (session == null || user == null) throw Exception('Session expirée.');

    final uri = Uri.parse('${EeccConfig.supabaseUrl}/functions/v1/verify-account-otp');
    final resp = await http.post(
      uri,
      headers: {
        'Content-Type': 'application/json',
        'apikey': EeccConfig.supabaseAnonKey,
        'Authorization': 'Bearer ${session.accessToken}',
      },
      body: jsonEncode({
        'purpose': 'registration',
        'otp_code': otpCode.trim().toUpperCase(),
      }),
    );

    final body = jsonDecode(resp.body) as Map<String, dynamic>;
    if (resp.statusCode != 200 || body['success'] != true) {
      throw Exception(body['error'] ?? 'Code OTP invalide.');
    }

    final prefs = await SharedPreferences.getInstance();
    await prefs.setBool(_verifiedUserPrefKey(user.id), true);
    await prefs.setBool(_guestSkippedKey, false);
    notifyListeners();
  }

  Future<bool> signIn({required String email, required String password}) async {
    await _client.auth.signInWithPassword(email: email.trim(), password: password);
    final verified = await isUserOtpVerified();
    notifyListeners();
    return verified;
  }

  Future<void> signOut() async {
    await _client.auth.signOut();
    await setGuestSkipped(false);
    notifyListeners();
  }
}
