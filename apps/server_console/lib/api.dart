import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:http/http.dart' as http;

import 'platform.dart';

class ApiFailure implements Exception {
  ApiFailure(this.status, this.message, {this.code, this.data = const {}});

  final int status;
  final String message;
  final String? code;
  final Map<String, dynamic> data;

  @override
  String toString() => message;
}

/// Les appels à /admin/v1, avec la session de l'administrateur.
class Api extends ChangeNotifier {
  Api({required this.base, http.Client? client}) : _client = client ?? http.Client() {
    final saved = readSession(_key);
    if (saved != null) {
      final data = jsonDecode(saved) as Map<String, dynamic>;
      _access = data['access'] as String?;
      _refresh = data['refresh'] as String?;
      email = data['email'] as String?;
    }
  }

  static const _key = 'eecc.console';
  final Uri base;
  final http.Client _client;
  String? _access;
  String? _refresh;
  String? email;
  Future<bool>? _renewing;

  bool get signedIn => _refresh != null;

  Uri _url(String path, [Map<String, String>? query]) =>
      base.resolve('/admin/v1/$path').replace(queryParameters: query);

  void _keep(Map<String, dynamic>? session) {
    _access = session?['access_token'] as String?;
    _refresh = session?['refresh_token'] as String?;
    email = (session?['user'] as Map?)?['email'] as String? ?? (session == null ? null : email);
    writeSession(_key, session == null ? null : jsonEncode({'access': _access, 'refresh': _refresh, 'email': email}));
  }

  static ApiFailure _failure(http.Response response) {
    var data = <String, dynamic>{};
    try {
      data = jsonDecode(utf8.decode(response.bodyBytes)) as Map<String, dynamic>;
    } on Object {
      // Réponse illisible : on garde le message général.
    }
    final message = data['error'] ?? data['message'] ?? data['msg'] ?? 'Erreur ${response.statusCode}';
    return ApiFailure(response.statusCode, '$message', code: data['error_code'] as String?, data: data);
  }

  Future<http.Response> _raw(String method, Uri url, Object? body, {bool authorized = true}) async {
    final request = http.Request(method, url);
    if (authorized && _access != null) request.headers['Authorization'] = 'Bearer $_access';
    if (body != null) {
      request.headers['Content-Type'] = 'application/json';
      request.body = jsonEncode(body);
    }
    try {
      return await http.Response.fromStream(await _client.send(request).timeout(const Duration(seconds: 60)));
    } on Object {
      throw ApiFailure(0, 'Serveur injoignable. Vérifiez la connexion.', code: 'offline');
    }
  }

  /// Les rares appels sans session : la première mise en route.
  Future<dynamic> open(String method, String path, {Object? body}) async {
    final response = await _raw(method, _url(path), body, authorized: false);
    if (response.statusCode >= 300) throw _failure(response);
    return jsonDecode(utf8.decode(response.bodyBytes));
  }

  Future<void> signIn(String address, String password, String code) async {
    final response = await _raw('POST', _url('session'), {'email': address, 'password': password, 'code': code},
        authorized: false);
    if (response.statusCode != 200) throw _failure(response);
    email = address;
    _keep(jsonDecode(utf8.decode(response.bodyBytes)) as Map<String, dynamic>);
    notifyListeners();
  }

  /// Un seul renouvellement à la fois : le jeton ne sert qu'une fois.
  Future<bool> _renew() => _renewing ??= () async {
        final response =
            await _raw('POST', _url('refresh'), {'refresh_token': _refresh}, authorized: false);
        if (response.statusCode != 200) return false;
        _keep(jsonDecode(utf8.decode(response.bodyBytes)) as Map<String, dynamic>);
        return true;
      }()
          .whenComplete(() => _renewing = null);

  Future<dynamic> call(String method, String path, {Object? body, Map<String, String>? query}) async {
    var response = await _raw(method, _url(path, query), body);
    if (response.statusCode == 401 && _refresh != null && await _renew()) {
      response = await _raw(method, _url(path, query), body);
    }
    if (response.statusCode == 401 || response.statusCode == 403) {
      _keep(null);
      notifyListeners();
    }
    if (response.statusCode >= 300) throw _failure(response);
    return jsonDecode(utf8.decode(response.bodyBytes));
  }

  Future<dynamic> get(String path, [Map<String, String>? query]) => call('GET', path, query: query);

  Future<void> signOut() async {
    try {
      await _raw('POST', _url('logout'), null);
    } on ApiFailure {
      // La session locale est effacée de toute façon.
    }
    _keep(null);
    notifyListeners();
  }
}
