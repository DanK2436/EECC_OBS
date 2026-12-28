import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:server_console/api.dart';
import 'package:server_console/format.dart';
import 'package:server_console/main.dart';

http.Response json(Object body, [int status = 200]) => http.Response.bytes(utf8.encode(jsonEncode(body)), status);

void main() {
  test('tailles et durées lisibles', () {
    expect(bytes(1536), '1,5 Ko');
    expect(duration(3900), '1 h 05');
    expect(duration(75), '1 min 15');
    expect(date(null), '—');
  });

  testWidgets('connexion avec Authenticator, puis toutes les pages', (tester) async {
    final overview = {
      'disk_total_bytes': 500e9, 'disk_free_bytes': 400e9, 'archive_bytes': 2e9, 'lives_count': 1,
      'live': {'is_live': true, 'title': 'Culte', 'speaker': 'Pasteur'},
      'gateway': {'viewers_connected': 12, 'banned': 0, 'live': {'encoding': true, 'restreams': {
        'YouTube': {'running': true, 'restarts': 0}}}},
      'users': 3, 'new_users_24h': 1, 'views_24h': 10, 'comments_24h': 2,
      'donations': [{'currency': 'USD', 'total': '20.00', 'count': 2}],
      'public_url': 'https://essai.org', 'https': true, 'studio_secret_set': true, 'last_backup': null,
    };
    final pages = <String, Object>{
      'overview': overview,
      'lives': [{'id': 'a', 'title': 'Culte', 'speaker': 'P', 'started_at': '2026-12-27T09:00:00Z',
        'duration_seconds': 3600, 'size_bytes': 100, 'status': 'ready', 'published': true, 'url': 'x'}],
      'users': [{'id': 'u', 'email': 'a@b.org', 'display_name': 'A', 'roles': ['admin'], 'banned': false,
        'created_at': '2026-12-01T00:00:00Z'}],
      'tables': [{'name': 'sermons', 'rows': 1}],
      'tables/sermons': {'total': 1, 'columns': ['id', 'title'], 'deletable': true,
        'rows': [{'id': '1', 'title': 'T'}]},
      'settings': {'partners': {'BREVO_API_KEY': true}, 'restream': [
        {'name': 'YouTube', 'url': 'rtmps://x', 'key_set': true, 'vertical': false, 'enabled': true}],
        'auto_publish_replay': true,
        'renditions': [{'name': '720p', 'width': 1280, 'height': 720, 'video_kbps': 2500}]},
      'backups': {'items': [], 'encrypted': false},
      'audit': [{'action': 'CONSOLE_LOGIN', 'actor': 'a@b.org', 'created_at': null, 'entity_type': 'auth_users'}],
      'bans': [],
      'setup': {'needs_setup': false, 'here': false, 'addresses': [], 'public_url': ''},
      'schema': {'tables': [
        {'name': 'annonces', 'rows': 1, 'kind': 'personnelle', 'read': 'admin', 'write': 'admin',
          'columns': [{'name': 'id', 'type': 'uuid', 'key': true}]}]},
      'server': {'public_url': 'http://192.168.1.20', 'addresses': ['http://192.168.1.20'], 'anon_key': 'k',
        'studio_secret_set': false, 'backup_encrypted': false, 'storage': {
          'drives': [{'root': 'D:\\', 'label': 'Archives', 'total_bytes': 1e12, 'free_bytes': 9e11}],
          'files': {'path': 'D:\\EECC\\files', 'available': true, 'total_bytes': 1e12, 'free_bytes': 9e11},
          'archives': [{'path': 'D:\\EECC\\archive', 'available': true, 'total_bytes': 1e12, 'free_bytes': 9e11},
            {'path': 'E:\\directs', 'available': false, 'total_bytes': null, 'free_bytes': null}],
          'backups': {'path': 'D:\\EECC\\sauvegardes'}}},
    };
    final api = Api(
      base: Uri.parse('http://serveur/console/'),
      client: MockClient((request) async {
        final path = request.url.path.replaceFirst('/admin/v1/', '');
        if (path == 'session') {
          final body = jsonDecode(request.body) as Map<String, dynamic>;
          if (body['code'] == '') return json({'error': 'Ajoutez', 'error_code': 'totp_setup', 'secret': 'ABCDEFGH'}, 401);
          return json({'access_token': 'a', 'refresh_token': 'r', 'user': {'email': body['email']}});
        }
        if (path == 'logout') return json({'ok': true});
        if (path == 'setup') return json(pages['setup']!);
        if (path == 'sql') {
          final body = jsonDecode(request.body) as Map<String, dynamic>;
          return json(body['confirm'] == true
              ? {'wrote': true, 'backup': 'avant-sql-1.eecc', 'results': [{'columns': [], 'rows': [], 'affected': 2}]}
              : {'wrote': false, 'confirm': ['supprime des lignes de « annonces »'],
                  'results': [{'columns': [], 'rows': [], 'affected': 2}]});
        }
        expect(request.headers['Authorization'], 'Bearer a');
        return json(pages[path] ?? {'error': 'inconnu $path'}, pages.containsKey(path) ? 200 : 404);
      }),
    );
    for (final size in const [Size(1400, 900), Size(390, 800)]) {
      tester.view.physicalSize = size;
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      await tester.pumpWidget(ConsoleApp(api: api));
      await tester.pumpAndSettle();
      await tester.enterText(find.byType(TextField).at(0), 'a@b.org');
      await tester.enterText(find.byType(TextField).at(1), 'motdepasse');
      await tester.tap(find.text('Se connecter'));
      await tester.pumpAndSettle();
      expect(find.text('ABCD EFGH'), findsOneWidget);
      await tester.enterText(find.byType(TextField).at(2), '123456');
      await tester.ensureVisible(find.text('Se connecter'));
      await tester.tap(find.text('Se connecter'));
      await tester.pumpAndSettle();
      expect(find.text('EN DIRECT'), findsOneWidget);
      for (final (icon, expected) in [
        (Icons.video_library_outlined, 'Visible dans EECC TV'),
        (Icons.people_outline, 'A'),
        (Icons.table_chart_outlined, 'Table'),
        (Icons.terminal, 'Exécuter'),
        (Icons.dns_outlined, 'Adresse du serveur'),
        (Icons.tune, 'Rediffusion du direct vers d’autres plateformes'),
        (Icons.shield_outlined, 'Adresses bloquées'),
      ]) {
        if (size.width < 720) {
          await tester.tap(find.byTooltip('Open navigation menu'));
          await tester.pumpAndSettle();
        }
        await tester.tap(find.byIcon(icon).first);
        await tester.pumpAndSettle();
        expect(find.text(expected), findsWidgets, reason: '$size $expected');
        expect(tester.takeException(), isNull, reason: '$size $expected');
        if (icon == Icons.terminal) {
          // Ce qui supprime est d'abord annoncé, puis exécuté seulement après accord.
          await tester.enterText(find.byType(TextField).first, 'DELETE FROM annonces');
          await tester.tap(find.text('Exécuter'));
          await tester.pumpAndSettle();
          expect(find.textContaining('2 ligne(s) concernée(s)'), findsOneWidget);
          await tester.tap(find.widgetWithText(FilledButton, 'Exécuter').last);
          await tester.pumpAndSettle();
          expect(find.textContaining('avant-sql-1.eecc'), findsOneWidget);
          expect(tester.takeException(), isNull, reason: '$size confirmation');
        }
      }
      await tester.tap(find.byIcon(Icons.logout));
      await tester.pumpAndSettle();
    }
  });
}
