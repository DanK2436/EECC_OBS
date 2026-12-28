import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../widgets.dart';

class SecurityScreen extends StatelessWidget {
  const SecurityScreen({super.key, required this.api});

  final Api api;

  Future<Map<String, dynamic>> _load() async {
    final backups = await api.get('backups') as Map<String, dynamic>;
    final audit = await api.get('audit') as List<dynamic>;
    List<dynamic>? bans;
    try {
      bans = await api.get('bans') as List<dynamic>;
    } on ApiFailure catch (failure) {
      if (failure.status != 502) rethrow;
    }
    return {'backups': backups, 'audit': audit, 'bans': bans};
  }

  @override
  Widget build(BuildContext context) => Loader<Map<String, dynamic>>(
        load: _load,
        builder: (context, data, reload) {
          final backups = data['backups'] as Map<String, dynamic>;
          final items = (backups['items'] as List).cast<Map<String, dynamic>>();
          final bans = (data['bans'] as List?)?.cast<Map<String, dynamic>>();
          final audit = (data['audit'] as List).cast<Map<String, dynamic>>();
          return ListView(children: [
            Section(
              title: 'Adresses bloquées',
              action: bans == null || bans.isEmpty
                  ? null
                  : TextButton(
                      onPressed: () async {
                        final sure = await confirm(context, 'Tout débloquer ?',
                            'Les adresses bloquées pour attaque pourront de nouveau se connecter.', 'Débloquer');
                        if (!sure || !context.mounted) return;
                        await attempt(context, () => api.call('DELETE', 'bans'), 'Adresses débloquées.');
                        await reload();
                      },
                      child: const Text('Tout débloquer')),
              children: [
                if (bans == null) const Text('La passerelle ne répond pas.'),
                if (bans != null && bans.isEmpty) const Text('Aucune.'),
                for (final ban in bans ?? const <Map<String, dynamic>>[])
                  Text('${ban['address']} — ${ban['reason']} — jusqu’au ${date(ban['until'])}'),
              ],
            ),
            Section(
              title: 'Copies de sauvegarde',
              action: TextButton(
                  onPressed: () async {
                    await attempt(context, () => api.call('POST', 'backups'), 'Copie créée.');
                    await reload();
                  },
                  child: const Text('Créer une copie')),
              children: [
                if (backups['encrypted'] != true)
                  const Banner_(text: 'Les copies ne sont pas chiffrées : ajoutez la phrase secrète (installation).'),
                if (items.isEmpty) const Text('Aucune copie.'),
                for (final item in items.take(10))
                  Text('${date(item['created_at'])} — ${item['name']} — ${bytes(item['size_bytes'] as num?)}'),
                const SizedBox(height: 4),
                const Text('Elles restent sur le serveur (data/backups) : recopiez-en régulièrement ailleurs.'),
              ],
            ),
            Section(title: 'Journal des actions sensibles', children: [
              if (audit.isEmpty) const Text('Vide.'),
              for (final entry in audit)
                ListTile(
                  dense: true,
                  contentPadding: EdgeInsets.zero,
                  title: Text('${entry['action']} — ${entry['actor'] ?? 'système'}'),
                  subtitle: Text('${date(entry['created_at'])} · ${entry['entity_type']} ${entry['ip'] ?? ''}'),
                ),
            ]),
          ]);
        },
      );
}
