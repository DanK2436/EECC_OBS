import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../widgets.dart';

class DashboardScreen extends StatelessWidget {
  const DashboardScreen({super.key, required this.api});

  final Api api;

  /// Ce qui demande une action.
  static List<String> warnings(Map<String, dynamic> data) => [
        if (data['gateway'] == null) 'La passerelle ne répond pas : le direct et les applications sont coupés.',
        if (data['https'] != true)
          'HTTPS n’est pas activé : les mots de passe circuleraient en clair sur internet.',
        if (data['studio_secret_set'] != true)
          'Le secret de régie n’est pas enregistré : EECC Studio ne peut rien envoyer.',
        if ((data['disk_free_bytes'] as num? ?? 0) < 20 * 1024 * 1024 * 1024)
          'Moins de 20 Go libres : supprimez d’anciens directs ou agrandissez le disque.',
        if (data['last_backup'] == null) 'Aucune copie de sauvegarde pour le moment.',
      ];

  @override
  Widget build(BuildContext context) => Loader<Map<String, dynamic>>(
        load: () async => await api.get('overview') as Map<String, dynamic>,
        every: const Duration(seconds: 10),
        builder: (context, data, _) {
          final live = data['live'] as Map<String, dynamic>?;
          final gateway = data['gateway'] as Map<String, dynamic>?;
          final engine = gateway?['live'] as Map<String, dynamic>?;
          final restreams = (engine?['restreams'] as Map<String, dynamic>?) ?? const {};
          final onAir = live?['is_live'] == true;
          final total = (data['disk_total_bytes'] as num? ?? 0).toDouble();
          final free = (data['disk_free_bytes'] as num? ?? 0).toDouble();
          final donations = (data['donations'] as List? ?? const []).cast<Map<String, dynamic>>();
          return ListView(children: [
            for (final warning in warnings(data)) Banner_(text: warning),
            Wrap(spacing: 12, runSpacing: 12, children: [
              _Stat(
                icon: onAir ? Icons.sensors : Icons.sensors_off,
                color: onAir ? Colors.redAccent : null,
                title: onAir ? 'EN DIRECT' : 'Hors antenne',
                value: onAir ? '${live?['title'] ?? ''}' : '—',
                detail: onAir
                    ? (engine?['encoding'] == true ? 'Encodage en 3 qualités' : 'Flux de la régie sans conversion')
                    : null,
              ),
              _Stat(
                icon: Icons.devices,
                title: 'Applications connectées',
                value: '${gateway?['viewers_connected'] ?? '—'}',
                detail: 'en temps réel',
              ),
              _Stat(
                icon: Icons.people,
                title: 'Comptes',
                value: '${data['users']}',
                detail: '+${data['new_users_24h']} en 24 h',
              ),
              _Stat(icon: Icons.visibility, title: 'Vues en 24 h', value: '${data['views_24h']}'),
              _Stat(icon: Icons.chat_bubble_outline, title: 'Commentaires 24 h', value: '${data['comments_24h']}'),
              _Stat(
                icon: Icons.video_library,
                title: 'Directs archivés',
                value: '${data['lives_count']}',
                detail: bytes(data['archive_bytes'] as num?),
              ),
              for (final d in donations)
                _Stat(
                  icon: Icons.volunteer_activism,
                  title: 'Dons confirmés (${d['currency']})',
                  value: '${d['total']}',
                  detail: '${d['count']} don(s)',
                ),
            ]),
            const SizedBox(height: 16),
            if (restreams.isNotEmpty)
              Section(title: 'Rediffusion en cours', children: [
                for (final entry in restreams.entries)
                  ListTile(
                    leading: Icon(
                      (entry.value as Map)['running'] == true ? Icons.check_circle : Icons.error_outline,
                      color: (entry.value as Map)['running'] == true ? Colors.greenAccent : Colors.orangeAccent,
                    ),
                    title: Text(entry.key),
                    subtitle: Text('Relances : ${(entry.value as Map)['restarts']}'),
                  ),
              ]),
            Section(title: 'Serveur', children: [
              LinearProgressIndicator(value: total == 0 ? 0 : (total - free) / total, minHeight: 8),
              const SizedBox(height: 6),
              Text('Disque : ${bytes(free)} libres sur ${bytes(total)}'),
              const SizedBox(height: 8),
              SelectableText('Adresse publique : ${data['public_url']}'),
              Text('Dernière copie : ${date((data['last_backup'] as Map?)?['created_at'])}'),
              if (gateway != null) Text('Adresses bloquées : ${gateway['banned']}'),
            ]),
          ]);
        },
      );
}

class _Stat extends StatelessWidget {
  const _Stat({required this.icon, required this.title, required this.value, this.detail, this.color});

  final IconData icon;
  final String title;
  final String value;
  final String? detail;
  final Color? color;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return SizedBox(
      width: 220,
      child: Card(
        margin: EdgeInsets.zero,
        child: Padding(
          padding: const EdgeInsets.all(14),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              Icon(icon, size: 18, color: color ?? theme.colorScheme.primary),
              const SizedBox(width: 8),
              Expanded(child: Text(title, maxLines: 1, overflow: TextOverflow.ellipsis)),
            ]),
            const SizedBox(height: 8),
            Text(value, maxLines: 1, overflow: TextOverflow.ellipsis, style: theme.textTheme.headlineSmall),
            Text(detail ?? '', maxLines: 1, overflow: TextOverflow.ellipsis, style: theme.textTheme.bodySmall),
          ]),
        ),
      ),
    );
  }
}
