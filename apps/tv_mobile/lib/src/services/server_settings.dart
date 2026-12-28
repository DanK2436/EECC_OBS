import 'dart:convert';

import 'package:http/http.dart' as http;
import 'package:shared_preferences/shared_preferences.dart';

import '../constants/config.dart';

/// Le serveur que l'application utilise : celui d'origine, ou celui dont l'adresse a été
/// saisie dans les paramètres.
class ServerSettings {
  ServerSettings._();

  static const _urlKey = 'eecc.server.url';
  static const _keyKey = 'eecc.server.key';

  static String _url = EeccConfig.defaultSupabaseUrl;
  static String _key = EeccConfig.defaultSupabaseAnonKey;
  static bool _custom = false;

  static String get url => _url;
  static String get anonKey => _key;

  /// Vrai si une autre adresse que celle d'origine est enregistrée.
  static bool get isCustom => _custom;

  /// À appeler avant de se connecter au serveur.
  static Future<void> load() async {
    final saved = await SharedPreferences.getInstance();
    final url = saved.getString(_urlKey);
    final key = saved.getString(_keyKey);
    _custom = url != null && url.isNotEmpty && key != null && key.isNotEmpty;
    _url = _custom ? url! : EeccConfig.defaultSupabaseUrl;
    _key = _custom ? key! : EeccConfig.defaultSupabaseAnonKey;
  }

  /// Une adresse qui ne désigne quelque chose que sur le réseau local.
  static bool isLocalHost(String host) {
    final parts = host.split('.').map(int.tryParse).toList();
    if (parts.length == 4 && parts.every((p) => p != null && p >= 0 && p <= 255)) {
      final a = parts[0]!, b = parts[1]!;
      return a == 10 || a == 127 || (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168) ||
          (a == 169 && b == 254);
    }
    return !host.contains('.') || host.endsWith('.local') || host.endsWith('.lan');
  }

  /// « 192.168.1.20 » devient « http://192.168.1.20 ». Hors du réseau local, https.
  static String normalize(String text) {
    var typed = text.trim();
    while (typed.endsWith('/')) {
      typed = typed.substring(0, typed.length - 1);
    }
    if (typed.isNotEmpty && !typed.contains('://')) {
      final host = typed.split(RegExp('[/:]')).first;
      typed = '${isLocalHost(host) ? 'http' : 'https'}://$typed';
    }
    final uri = Uri.tryParse(typed);
    if (uri == null ||
        (uri.scheme != 'http' && uri.scheme != 'https') ||
        uri.host.isEmpty ||
        uri.path.isNotEmpty ||
        uri.hasQuery ||
        uri.userInfo.isNotEmpty) {
      throw const FormatException('Adresse attendue : http://192.168.1.20 ou https://api.mon-eglise.org');
    }
    if (uri.scheme == 'http' && !isLocalHost(uri.host)) {
      throw const FormatException('Hors du réseau de l’église, l’adresse doit commencer par https://');
    }
    return uri.origin;
  }

  /// Demande au serveur sa clé publique, puis enregistre. L'adresse suffit.
  static Future<String> save(String address, {http.Client? client}) async {
    final url = normalize(address);
    final sender = client ?? http.Client();
    String? key;
    try {
      final response = await sender.get(Uri.parse('$url/eecc/serveur')).timeout(const Duration(seconds: 8));
      final data = jsonDecode(utf8.decode(response.bodyBytes));
      if (response.statusCode == 200 && data is Map && data['name'] == 'EECC') key = data['anon_key'] as String?;
    } catch (_) {
      // Rien ne répond, ou ce n'est pas un serveur EECC.
    } finally {
      if (client == null) sender.close();
    }
    if (key == null || key.isEmpty) {
      throw FormatException('Aucun serveur EECC ne répond à $url. Vérifiez l’adresse et le réseau.');
    }
    final saved = await SharedPreferences.getInstance();
    await saved.setString(_urlKey, url);
    await saved.setString(_keyKey, key);
    return url;
  }

  /// Revenir au serveur d'origine.
  static Future<void> reset() async {
    final saved = await SharedPreferences.getInstance();
    await saved.remove(_urlKey);
    await saved.remove(_keyKey);
  }
}
