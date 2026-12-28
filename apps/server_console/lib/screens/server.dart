import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../api.dart';
import '../format.dart';
import '../widgets.dart';

/// L'adresse du serveur, la régie, les disques et la phrase des copies.
class ServerScreen extends StatelessWidget {
  const ServerScreen({super.key, required this.api});

  final Api api;

  @override
  Widget build(BuildContext context) => Loader<Map<String, dynamic>>(
        load: () async => await api.get('server') as Map<String, dynamic>,
        builder: (context, data, reload) {
          Future<bool> save(String name, String value, String done) async {
            final ok = await attempt(context, () => api.call('PUT', 'server', body: {name: value}), done);
            if (ok) await reload();
            return ok;
          }

          final storage = data['storage'] as Map<String, dynamic>;
          final archives = (storage['archives'] as List).cast<Map<String, dynamic>>();
          final drives = (storage['drives'] as List).cast<Map<String, dynamic>>();
          final extras = archives.length > 1 ? archives.sublist(1) : const <Map<String, dynamic>>[];
          return ListView(children: [
            Section(title: 'Adresse du serveur', children: [
              const Text('C’est l’adresse à saisir dans EECC Studio et EECC TV. Sur le réseau de l’église, '
                  'prenez une adresse de ce PC ; depuis internet, votre nom de domaine.'),
              const SizedBox(height: 12),
              _Field(
                key: ValueKey('url/${data['public_url']}'),
                label: 'Adresse',
                initial: data['public_url'] as String,
                suggestions: (data['addresses'] as List).cast<String>(),
                onSave: (v) => save('public_url', v, 'Adresse enregistrée.'),
              ),
              const SizedBox(height: 8),
              Align(
                alignment: Alignment.centerLeft,
                child: TextButton.icon(
                  onPressed: () {
                    Clipboard.setData(ClipboardData(text: data['anon_key'] as String));
                    say(context, 'Clé publique copiée.');
                  },
                  icon: const Icon(Icons.key),
                  label: const Text('Copier la clé publique (pour compiler une application)'),
                ),
              ),
            ]),
            Section(title: 'Régie (EECC Studio)', children: [
              Text(data['studio_secret_set'] == true
                  ? 'Une régie est reliée. Saisissez un autre code pour la remplacer.'
                  : 'Aucune régie reliée : le direct et les envois de fichiers sont refusés. Dans EECC Studio, '
                      'ouvrez Paramètres → Serveur → « Copier le code de la régie ».'),
              const SizedBox(height: 12),
              _Field(label: 'Code de la régie', hidden: true, onSave: (v) => save('studio_secret', v, 'Régie reliée.')),
            ]),
            Section(title: 'Disques', children: [
              _Folder(title: 'Fichiers de l’application', state: storage['files'] as Map<String, dynamic>),
              _Folder(title: 'Directs (dossier principal)', state: archives.first),
              for (final extra in extras)
                _Folder(
                  title: 'Directs (autre dossier)',
                  state: extra,
                  onRemove: () async {
                    if (await confirm(context, 'Retirer ce dossier ?', extra['path'] as String, 'Retirer') &&
                        context.mounted) {
                      await save('remove_archive', extra['path'] as String, 'Dossier retiré.');
                    }
                  },
                ),
              const SizedBox(height: 12),
              const Text('Disques branchés :'),
              for (final d in drives)
                Text('${d['root']} ${d['label']} — ${bytes(d['free_bytes'])} libres sur ${bytes(d['total_bytes'])}'),
              const SizedBox(height: 12),
              const Text('Quand le premier disque est plein, les directs suivants vont sur le suivant.'),
              const SizedBox(height: 8),
              _Field(
                label: 'Ajouter un dossier de directs sur un autre disque',
                suggestions: [for (final d in drives) '${d['root']}EECC\\directs'],
                onSave: (v) => save('add_archive', v, 'Dossier ajouté.'),
              ),
            ]),
            Section(title: 'Copies de sauvegarde', children: [
              Text(data['backup_encrypted'] == true
                  ? 'Les copies sont chiffrées. Gardez la phrase ailleurs : sans elle, une copie ne se rouvre pas.'
                  : 'Les copies ne sont pas chiffrées. Saisissez une phrase (12 caractères au moins) et notez-la.'),
              const SizedBox(height: 4),
              Text('Dossier : ${(storage['backups'] as Map)['path']}'),
              const SizedBox(height: 12),
              _Field(
                  label: 'Phrase secrète des copies',
                  hidden: true,
                  onSave: (v) => save('backup_phrase', v, 'Phrase enregistrée.')),
            ]),
          ]);
        },
      );
}

class _Folder extends StatelessWidget {
  const _Folder({required this.title, required this.state, this.onRemove});

  final String title;
  final Map<String, dynamic> state;
  final VoidCallback? onRemove;

  @override
  Widget build(BuildContext context) {
    final available = state['available'] == true;
    return ListTile(
      contentPadding: EdgeInsets.zero,
      leading: Icon(available ? Icons.storage : Icons.warning_amber_rounded,
          color: available ? null : Colors.orangeAccent),
      title: Text('$title : ${state['path']}'),
      subtitle: Text(available
          ? '${bytes(state['free_bytes'])} libres sur ${bytes(state['total_bytes'])}'
          : 'Disque absent : rebranchez-le.'),
      trailing: onRemove == null
          ? null
          : IconButton(tooltip: 'Retirer', icon: const Icon(Icons.delete_outline), onPressed: onRemove),
    );
  }
}

/// Un champ, ses propositions et son bouton d'enregistrement.
class _Field extends StatefulWidget {
  const _Field(
      {super.key, required this.label, required this.onSave, this.initial = '', this.suggestions = const [], this.hidden = false});

  final String label;
  final String initial;
  final List<String> suggestions;
  final bool hidden;
  final Future<bool> Function(String value) onSave;

  @override
  State<_Field> createState() => _FieldState();
}

class _FieldState extends State<_Field> {
  late final _value = TextEditingController(text: widget.initial);

  @override
  void dispose() {
    _value.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Expanded(
            child: TextField(
              controller: _value,
              obscureText: widget.hidden,
              decoration: InputDecoration(labelText: widget.label),
            ),
          ),
          const SizedBox(width: 8),
          FilledButton(
            onPressed: () async {
              final text = _value.text.trim();
              if (text.isEmpty) return say(context, 'Saisissez une valeur.');
              if (await widget.onSave(text) && widget.hidden && mounted) _value.clear();
            },
            child: const Text('Enregistrer'),
          ),
        ]),
        if (widget.suggestions.isNotEmpty)
          Wrap(spacing: 8, children: [
            for (final s in widget.suggestions) ActionChip(label: Text(s), onPressed: () => _value.text = s),
          ]),
      ]);
}
