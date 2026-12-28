import 'dart:convert';

import 'package:flutter/material.dart';

import '../api.dart';
import '../widgets.dart';

/// Les tables de la base : consulter, et supprimer ce qui peut l'être.
class DataScreen extends StatefulWidget {
  const DataScreen({super.key, required this.api});

  final Api api;

  @override
  State<DataScreen> createState() => _DataScreenState();
}

class _DataScreenState extends State<DataScreen> {
  String _table = 'sermons';
  int _offset = 0;
  static const _page = 50;

  static String cell(Object? value) {
    if (value == null) return '—';
    final text = value is Map || value is List ? jsonEncode(value) : '$value';
    return text.length > 80 ? '${text.substring(0, 80)}…' : text;
  }

  @override
  Widget build(BuildContext context) => Loader<List<dynamic>>(
        load: () async => await widget.api.get('tables') as List<dynamic>,
        builder: (context, tables, reloadTables) => Column(children: [
          DropdownButtonFormField<String>(
            initialValue: _table,
            decoration: const InputDecoration(labelText: 'Table'),
            items: [
              for (final t in tables.cast<Map<String, dynamic>>())
                DropdownMenuItem(value: t['name'] as String, child: Text('${t['name']} (${t['rows']})')),
            ],
            onChanged: (value) => setState(() {
              _table = value!;
              _offset = 0;
            }),
          ),
          const SizedBox(height: 8),
          Expanded(
            child: Loader<Map<String, dynamic>>(
              key: ValueKey('$_table/$_offset'),
              load: () async => await widget.api.get('tables/$_table', {'offset': '$_offset', 'limit': '$_page'})
                  as Map<String, dynamic>,
              builder: (context, data, reload) => _rows(context, data, reload),
            ),
          ),
        ]),
      );

  Widget _rows(BuildContext context, Map<String, dynamic> data, Future<void> Function() reload) {
    final columns = (data['columns'] as List).cast<String>();
    final rows = (data['rows'] as List).cast<Map<String, dynamic>>();
    final total = data['total'] as int;
    final deletable = data['deletable'] == true;
    return Column(children: [
      Expanded(
        child: rows.isEmpty
            ? const Center(child: Text('Aucune ligne.'))
            : SingleChildScrollView(
                child: SingleChildScrollView(
                  scrollDirection: Axis.horizontal,
                  child: DataTable(
                    columns: [
                      if (deletable) const DataColumn(label: Text('')),
                      for (final c in columns) DataColumn(label: Text(c)),
                    ],
                    rows: [
                      for (final row in rows)
                        DataRow(cells: [
                          if (deletable)
                            DataCell(IconButton(
                              tooltip: 'Supprimer',
                              icon: const Icon(Icons.delete_outline),
                              onPressed: () async {
                                final sure = await confirm(context, 'Supprimer cette ligne ?',
                                    'La ligne sera effacée de « $_table ». C’est définitif.', 'Supprimer');
                                if (!sure || !context.mounted) return;
                                await attempt(context,
                                    () => widget.api.call('DELETE', 'tables/$_table/${row['id']}'), 'Supprimée.');
                                await reload();
                              },
                            )),
                          for (final c in columns) DataCell(SelectableText(cell(row[c]))),
                        ]),
                    ],
                  ),
                ),
              ),
      ),
      Row(mainAxisAlignment: MainAxisAlignment.end, children: [
        Text(total == 0 ? '0' : '${_offset + 1}–${_offset + rows.length} sur $total'),
        IconButton(
          onPressed: _offset == 0 ? null : () => setState(() => _offset -= _page),
          icon: const Icon(Icons.chevron_left),
        ),
        IconButton(
          onPressed: _offset + _page >= total ? null : () => setState(() => _offset += _page),
          icon: const Icon(Icons.chevron_right),
        ),
      ]),
    ]);
  }
}
