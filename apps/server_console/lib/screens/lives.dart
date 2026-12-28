import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../platform.dart';
import '../widgets.dart';

class LivesScreen extends StatelessWidget {
  const LivesScreen({super.key, required this.api});

  final Api api;

  static const _states = {
    'recording': 'En cours d’enregistrement',
    'processing': 'Assemblage de la vidéo…',
    'ready': 'Prêt',
    'failed': 'Vidéo non assemblée (morceaux conservés)',
  };

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        load: () async => await api.get('lives') as List<dynamic>,
        every: const Duration(seconds: 15),
        builder: (context, lives, reload) {
          if (lives.isEmpty) {
            return const Center(child: Text('Aucun direct enregistré. Le prochain apparaîtra ici.'));
          }
          return ListView.builder(
            itemCount: lives.length,
            itemBuilder: (context, i) {
              final live = lives[i] as Map<String, dynamic>;
              final url = live['url'] as String?;
              final title = (live['title'] as String? ?? '').isEmpty ? 'Culte sans titre' : live['title'] as String;
              return Card(
                child: Padding(
                  padding: const EdgeInsets.all(12),
                  child: Wrap(
                    alignment: WrapAlignment.spaceBetween,
                    crossAxisAlignment: WrapCrossAlignment.center,
                    spacing: 16,
                    runSpacing: 8,
                    children: [
                      SizedBox(
                        width: 360,
                        child: ListTile(
                          contentPadding: EdgeInsets.zero,
                          title: Text(title),
                          subtitle: Text([
                            date(live['started_at']),
                            if ((live['speaker'] as String? ?? '').isNotEmpty) live['speaker'],
                            duration(live['duration_seconds'] as num?),
                            bytes(live['size_bytes'] as num?),
                            _states[live['status']] ?? '${live['status']}',
                          ].join(' · ')),
                        ),
                      ),
                      Wrap(crossAxisAlignment: WrapCrossAlignment.center, children: [
                        const Text('Visible dans EECC TV'),
                        Switch(
                          value: live['published'] == true,
                          onChanged: url == null
                              ? null
                              : (value) async {
                                  await attempt(context,
                                      () => api.call('PATCH', 'lives/${live['id']}', body: {'published': value}));
                                  await reload();
                                },
                        ),
                        IconButton(
                          tooltip: 'Regarder',
                          // Un direct masqué n'a plus d'adresse publique.
                          onPressed: url != null && live['published'] == true ? () => openInNewTab(url) : null,
                          icon: const Icon(Icons.play_circle_outline),
                        ),
                        IconButton(
                          tooltip: 'Supprimer',
                          onPressed: live['status'] == 'recording'
                              ? null
                              : () async {
                                  final sure = await confirm(
                                      context,
                                      'Supprimer ce direct ?',
                                      '« $title » et sa vidéo seront effacés du serveur. C’est définitif.',
                                      'Supprimer');
                                  if (!sure || !context.mounted) return;
                                  await attempt(
                                      context, () => api.call('DELETE', 'lives/${live['id']}'), 'Direct supprimé.');
                                  await reload();
                                },
                          icon: const Icon(Icons.delete_outline),
                        ),
                      ]),
                    ],
                  ),
                ),
              );
            },
          );
        },
      );
}
