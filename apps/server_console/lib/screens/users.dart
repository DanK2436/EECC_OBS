import 'package:flutter/material.dart';

import '../api.dart';
import '../format.dart';
import '../widgets.dart';

const roles = {
  'admin': 'Administrateur',
  'treasurer': 'Trésorier',
  'producer': 'Producteur',
  'editor': 'Éditeur',
  'fidele': 'Fidèle',
  'visitor': 'Visiteur',
};

class UsersScreen extends StatefulWidget {
  const UsersScreen({super.key, required this.api});

  final Api api;

  @override
  State<UsersScreen> createState() => _UsersScreenState();
}

class _UsersScreenState extends State<UsersScreen> {
  String _search = '';

  Future<void> _edit(Map<String, dynamic> user) async {
    await showDialog<void>(
      context: context,
      builder: (_) => _UserDialog(api: widget.api, user: user),
    );
  }

  @override
  Widget build(BuildContext context) => Column(children: [
        TextField(
          decoration: const InputDecoration(
              labelText: 'Chercher (nom, e-mail, téléphone) puis Entrée', prefixIcon: Icon(Icons.search)),
          onSubmitted: (value) => setState(() => _search = value.trim()),
        ),
        const SizedBox(height: 8),
        Expanded(
          child: Loader<List<dynamic>>(
            key: ValueKey(_search),
            load: () async => await widget.api.get('users', {'search': _search}) as List<dynamic>,
            builder: (context, users, reload) => ListView.builder(
              itemCount: users.length,
              itemBuilder: (context, i) {
                final user = users[i] as Map<String, dynamic>;
                final own = (user['roles'] as List).map((r) => roles[r] ?? r).join(', ');
                return Card(
                  child: ListTile(
                    leading: Icon(user['banned'] == true ? Icons.block : Icons.person_outline,
                        color: user['banned'] == true ? Colors.redAccent : null),
                    title: Text(user['display_name'] as String? ?? user['email'] as String),
                    subtitle: Text('${user['email']} · $own · créé le ${date(user['created_at'])}'),
                    trailing: const Icon(Icons.edit_outlined),
                    onTap: () async {
                      await _edit(user);
                      await reload();
                    },
                  ),
                );
              },
            ),
          ),
        ),
      ]);
}

class _UserDialog extends StatefulWidget {
  const _UserDialog({required this.api, required this.user});

  final Api api;
  final Map<String, dynamic> user;

  @override
  State<_UserDialog> createState() => _UserDialogState();
}

class _UserDialogState extends State<_UserDialog> {
  late final Set<String> _roles = {...(widget.user['roles'] as List).cast<String>()};
  late bool _banned = widget.user['banned'] == true;

  Future<void> _save(Map<String, Object> changes, String done) async {
    final navigator = Navigator.of(context);
    if (await attempt(context, () => widget.api.call('PATCH', 'users/${widget.user['id']}', body: changes), done)) {
      navigator.pop();
    }
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
        title: Text(widget.user['email'] as String),
        content: SizedBox(
          width: 420,
          child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
            const Text('Rôles'),
            const SizedBox(height: 8),
            Wrap(spacing: 8, runSpacing: 8, children: [
              for (final entry in roles.entries)
                FilterChip(
                  label: Text(entry.value),
                  selected: _roles.contains(entry.key),
                  onSelected: (on) => setState(() => on ? _roles.add(entry.key) : _roles.remove(entry.key)),
                ),
            ]),
            SwitchListTile(
              contentPadding: EdgeInsets.zero,
              title: const Text('Compte bloqué'),
              value: _banned,
              onChanged: (value) => setState(() => _banned = value),
            ),
          ]),
        ),
        actions: [
          TextButton(
              onPressed: () => _save({'sign_out': true}, 'Déconnecté de tous ses appareils.'),
              child: const Text('Déconnecter partout')),
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('Annuler')),
          FilledButton(
              onPressed: () => _save({
                    'roles': _roles.toList(),
                    if (_banned != (widget.user['banned'] == true)) 'banned': _banned,
                  }, 'Compte mis à jour.'),
              child: const Text('Enregistrer')),
        ],
      );
}
