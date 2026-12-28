import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../api.dart';
import '../widgets.dart';

const _examples = {
  'Créer une table': '''CREATE TABLE annonces (
  id uuid PRIMARY KEY DEFAULT (gen_random_uuid()),
  titre text NOT NULL,
  visible boolean DEFAULT 1,
  creee_le timestamp DEFAULT (now())
);''',
  'Ajouter une colonne': 'ALTER TABLE annonces ADD COLUMN detail text;',
  'Ajouter une ligne': "INSERT INTO annonces (titre) VALUES ('Culte dimanche à 9 h');",
  'Modifier des lignes': "UPDATE annonces SET visible = 0 WHERE titre LIKE '%dimanche%';",
  'Supprimer des lignes': 'DELETE FROM annonces WHERE visible = 0;',
  'Supprimer une table': 'DROP TABLE annonces;',
};

const _readers = {'admin': 'Administrateurs', 'members': 'Comptes connectés', 'everyone': 'Tout le monde'};
const _writers = {'admin': 'Administrateurs', 'members': 'Comptes connectés'};

/// L'éditeur SQL, à côté des tables de la base.
class SqlScreen extends StatefulWidget {
  const SqlScreen({super.key, required this.api});

  final Api api;

  @override
  State<SqlScreen> createState() => _SqlScreenState();
}

class _SqlScreenState extends State<SqlScreen> {
  final _query = TextEditingController();
  List<Map<String, dynamic>> _tables = [];
  Map<String, dynamic>? _answer;
  String? _error;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _loadTables();
  }

  @override
  void dispose() {
    _query.dispose();
    super.dispose();
  }

  Future<void> _loadTables() async {
    try {
      final data = await widget.api.get('schema') as Map<String, dynamic>;
      if (mounted) setState(() => _tables = (data['tables'] as List).cast<Map<String, dynamic>>());
    } on Object catch (error) {
      if (mounted) setState(() => _error = '$error');
    }
  }

  Future<void> _run({bool confirmed = false}) async {
    if (_busy || _query.text.trim().isEmpty) return;
    setState(() {
      _busy = true;
      _error = null;
      _answer = null;
    });
    try {
      final sent = _query.text;
      final answer = await widget.api.call('POST', 'sql', body: {'query': sent, 'confirm': confirmed})
          as Map<String, dynamic>;
      if (!mounted) return;
      final dangers = (answer['confirm'] as List?)?.cast<String>();
      if (dangers != null) {
        setState(() => _busy = false);
        final rows = [for (final r in answer['results'] as List) (r as Map)['affected'] as int? ?? 0];
        final count = rows.fold(0, (a, b) => a + b);
        final sure = await confirm(
          context,
          'Confirmer ?',
          'Cette requête ${dangers.join(', ')}.${count > 0 ? '\n$count ligne(s) concernée(s).' : ''}\n\n'
              'Rien n’est encore changé. Une copie de la base sera faite juste avant.',
          'Exécuter',
        );
        if (sure && mounted && _query.text == sent) await _run(confirmed: true);
        return;
      }
      setState(() => _answer = answer);
      if (answer['wrote'] == true) await _loadTables();
    } on Object catch (error) {
      if (mounted) setState(() => _error = '$error');
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _access(Map<String, dynamic> table, {String? read, String? write}) async {
    final ok = await attempt(
      context,
      () => widget.api.call('PUT', 'access',
          body: {'table': table['name'], 'read': read ?? table['read'], 'write': write ?? table['write']}),
      'Accès enregistré.',
    );
    if (ok) await _loadTables();
  }

  Widget _access_(Map<String, dynamic> table, String label, String field, Map<String, String> choices) => Padding(
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 4),
        child: DropdownButtonFormField<String>(
          key: ValueKey('${table['name']}/$field/${table[field]}'),
          initialValue: table[field] as String?,
          isExpanded: true,
          decoration: InputDecoration(labelText: label, isDense: true),
          items: [for (final e in choices.entries) DropdownMenuItem(value: e.key, child: Text(e.value))],
          onChanged: (value) => field == 'read' ? _access(table, read: value) : _access(table, write: value),
        ),
      );

  Widget _tableList() => ListView(children: [
        for (final table in _tables)
          ExpansionTile(
            key: PageStorageKey('table-${table['name']}'),
            dense: true,
            leading: Icon(
              switch (table['kind']) {
                'personnelle' => Icons.star_outline,
                'applications' => Icons.apps,
                _ => Icons.settings_outlined,
              },
              size: 18,
            ),
            title: Text(table['name'] as String),
            subtitle: Text('${table['rows']} ligne(s)'),
            childrenPadding: const EdgeInsets.only(bottom: 8),
            expandedCrossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              for (final c in (table['columns'] as List).cast<Map<String, dynamic>>())
                Padding(
                  padding: const EdgeInsets.fromLTRB(16, 0, 16, 2),
                  child: Text('${c['name']}  ${c['type']}${c['key'] == true ? '  (clé)' : ''}'),
                ),
              if (table['kind'] == 'personnelle') ...[
                _access_(table, 'Qui lit depuis les applications', 'read', _readers),
                _access_(table, 'Qui ajoute des lignes', 'write', _writers),
              ],
              Align(
                alignment: Alignment.centerLeft,
                child: TextButton(
                  onPressed: () => _query.text = 'SELECT * FROM ${table['name']} LIMIT 100;',
                  child: const Text('Voir les lignes'),
                ),
              ),
            ],
          ),
      ]);

  Widget _result(Map<String, dynamic> result) {
    final columns = (result['columns'] as List).cast<String>();
    if (columns.isEmpty) {
      final affected = result['affected'];
      return Text(affected == null ? 'Fait.' : '$affected ligne(s) concernée(s).');
    }
    final rows = (result['rows'] as List).cast<List<dynamic>>();
    return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Text('${rows.length} ligne(s)${result['truncated'] == true ? ' (les 1000 premières)' : ''}'),
      SingleChildScrollView(
        scrollDirection: Axis.horizontal,
        child: DataTable(
          columns: [for (final c in columns) DataColumn(label: Text(c))],
          rows: [
            for (final row in rows)
              DataRow(cells: [
                for (final v in row) DataCell(SelectableText(v == null ? '—' : _short('$v'))),
              ]),
          ],
        ),
      ),
    ]);
  }

  static String _short(String text) => text.length > 120 ? '${text.substring(0, 120)}…' : text;

  Widget _editor({required bool narrow}) {
    final answer = _answer;
    return ListView(children: [
      CallbackShortcuts(
        bindings: {const SingleActivator(LogicalKeyboardKey.enter, control: true): _run},
        child: TextField(
          controller: _query,
          minLines: 8,
          maxLines: 18,
          autocorrect: false,
          enableSuggestions: false,
          keyboardType: TextInputType.multiline,
          decoration: const InputDecoration(labelText: 'Requête SQL (Ctrl+Entrée pour exécuter)', alignLabelWithHint: true),
        ),
      ),
      const SizedBox(height: 8),
      Wrap(spacing: 8, runSpacing: 8, crossAxisAlignment: WrapCrossAlignment.center, children: [
        FilledButton.icon(
          onPressed: _busy ? null : _run,
          icon: const Icon(Icons.play_arrow),
          label: Text(_busy ? 'Exécution…' : 'Exécuter'),
        ),
        PopupMenuButton<String>(
          tooltip: 'Exemples',
          onSelected: (sql) => _query.text = sql,
          itemBuilder: (_) => [for (final e in _examples.entries) PopupMenuItem(value: e.value, child: Text(e.key))],
          child: const Padding(
            padding: EdgeInsets.all(8),
            child: Row(mainAxisSize: MainAxisSize.min, children: [Text('Exemples'), Icon(Icons.arrow_drop_down)]),
          ),
        ),
        if (narrow)
          PopupMenuButton<String>(
            tooltip: 'Tables',
            onSelected: (name) => _query.text = 'SELECT * FROM $name LIMIT 100;',
            itemBuilder: (_) =>
                [for (final t in _tables) PopupMenuItem(value: t['name'] as String, child: Text('${t['name']}'))],
            child: const Padding(
              padding: EdgeInsets.all(8),
              child: Row(mainAxisSize: MainAxisSize.min, children: [Text('Tables'), Icon(Icons.arrow_drop_down)]),
            ),
          ),
      ]),
      const SizedBox(height: 8),
      const Text('La base est SQLite. Une valeur par défaut calculée se met entre parenthèses : '
          'DEFAULT (now()). Les identifiants s’écrivent sans tirets.'),
      const SizedBox(height: 12),
      if (_error != null) Banner_(text: _error!),
      if (answer != null) ...[
        if (answer['wrote'] == true)
          Banner_(warning: false, text: 'Enregistré. Copie d’avant : ${answer['backup']}'),
        for (final result in (answer['results'] as List).cast<Map<String, dynamic>>())
          Card(child: Padding(padding: const EdgeInsets.all(12), child: _result(result))),
      ],
    ]);
  }

  @override
  Widget build(BuildContext context) => LayoutBuilder(builder: (context, box) {
        if (box.maxWidth < 800) return _editor(narrow: true);
        return Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          SizedBox(width: 280, child: Card(child: _tableList())),
          const SizedBox(width: 12),
          Expanded(child: _editor(narrow: false)),
        ]);
      });
}
