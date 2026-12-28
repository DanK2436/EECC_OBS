import 'dart:convert';

import 'package:eecc_tv/src/constants/config.dart';
import 'package:eecc_tv/src/services/server_settings.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:shared_preferences/shared_preferences.dart';

void main() {
  setUp(() => SharedPreferences.setMockInitialValues({}));

  test('une adresse est complétée, et refusée en clair hors du réseau local', () {
    expect(ServerSettings.normalize('192.168.1.20'), 'http://192.168.1.20');
    expect(ServerSettings.normalize(' http://10.0.0.5:8080/ '), 'http://10.0.0.5:8080');
    expect(ServerSettings.normalize('api.mon-eglise.org'), 'https://api.mon-eglise.org');
    for (final bad in ['', 'http://api.mon-eglise.org', 'http://8.8.8.8', 'https://a.org/chemin', 'ftp://10.0.0.1']) {
      expect(() => ServerSettings.normalize(bad), throwsFormatException, reason: bad);
    }
  });

  test('l’adresse suffit : la clé est demandée au serveur puis gardée', () async {
    await ServerSettings.load();
    expect(EeccConfig.supabaseUrl, EeccConfig.defaultSupabaseUrl);
    final server = MockClient((request) async {
      expect(request.url.toString(), 'http://192.168.1.20/eecc/serveur');
      return http.Response(jsonEncode({'name': 'EECC', 'anon_key': 'eecc_public_essai'}), 200);
    });
    await ServerSettings.save('192.168.1.20', client: server);
    await ServerSettings.load();
    expect((EeccConfig.supabaseUrl, EeccConfig.supabaseAnonKey), ('http://192.168.1.20', 'eecc_public_essai'));
    await ServerSettings.reset();
    await ServerSettings.load();
    expect(EeccConfig.supabaseUrl, EeccConfig.defaultSupabaseUrl);
  });

  test('autre chose qu’un serveur EECC n’est pas enregistré', () async {
    final box = MockClient((_) async => http.Response('<html>une box</html>', 200));
    await expectLater(ServerSettings.save('192.168.1.1', client: box), throwsFormatException);
    await ServerSettings.load();
    expect(ServerSettings.isCustom, isFalse);
  });
}
