import 'package:flutter/material.dart';

import '../api.dart';
import '../widgets.dart';

const partnerLabels = {
  'BREVO_API_KEY': 'Brevo : clé API (envoi des codes par e-mail)',
  'BREVO_SENDER_EMAIL': 'Brevo : adresse d’expédition validée',
  'BREVO_SENDER_NAME': 'Brevo : nom de l’expéditeur',
  'MAISHAPAY_PUBLIC_KEY': 'MaishaPay : clé publique',
  'MAISHAPAY_SECRET_KEY': 'MaishaPay : clé secrète',
  'MAISHAPAY_WEBHOOK_SECRET': 'MaishaPay : secret des notifications',
  'MAISHAPAY_REST_URL': 'MaishaPay : adresse Mobile Money (facultatif)',
  'MAISHAPAY_CHECKOUT_URL': 'MaishaPay : page de paiement (facultatif)',
  'MAISHAPAY_API_URL': 'MaishaPay : adresse des décaissements (facultatif)',
};

class SettingsScreen extends StatelessWidget {
  const SettingsScreen({super.key, required this.api});

  final Api api;

  @override
  Widget build(BuildContext context) => Loader<Map<String, dynamic>>(
        load: () async => await api.get('settings') as Map<String, dynamic>,
        builder: (context, data, reload) {
          final partners = data['partners'] as Map<String, dynamic>;
          final renditions = (data['renditions'] as List).cast<Map<String, dynamic>>();
          Future<void> save(Map<String, Object> changes, String done) async {
            if (await attempt(context, () => api.call('PUT', 'settings', body: changes), done)) await reload();
          }

          return ListView(children: [
            _Restream(
              key: ValueKey('${data['restream']}'),
              initial: (data['restream'] as List).cast<Map<String, dynamic>>(),
              onSave: (entries) => save({'restream': entries}, 'Rediffusion enregistrée (au prochain direct).'),
            ),
            Section(title: 'Replays', children: [
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('Publier automatiquement chaque direct dans EECC TV'),
                value: data['auto_publish_replay'] == true,
                onChanged: (value) => save({'auto_publish_replay': value}, 'Enregistré.'),
              ),
            ]),
            Section(title: 'Qualités envoyées aux spectateurs', children: [
              for (final r in renditions)
                Text('${r['name']} — ${r['width']}×${r['height']}, ${r['video_kbps']} kbit/s'),
              const SizedBox(height: 4),
              const Text('Modifiables dans data/config.json, puis redémarrage du serveur.'),
            ]),
            Section(title: 'Clés des services extérieurs', children: [
              const Text('Une clé enregistrée n’est plus jamais affichée.'),
              for (final name in partners.keys)
                _KeyField(
                  key: ValueKey(name),
                  label: partnerLabels[name] ?? name,
                  isSet: partners[name] == true,
                  secret: name.contains('KEY') || name.contains('SECRET'),
                  onSave: (value) => save({'partners': {name: value}}, value.isEmpty ? 'Effacée.' : 'Enregistrée.'),
                ),
            ]),
          ]);
        },
      );
}

class _KeyField extends StatefulWidget {
  const _KeyField({super.key, required this.label, required this.isSet, required this.secret, required this.onSave});

  final String label;
  final bool isSet;
  final bool secret;
  final Future<void> Function(String value) onSave;

  @override
  State<_KeyField> createState() => _KeyFieldState();
}

class _KeyFieldState extends State<_KeyField> {
  final _value = TextEditingController();

  @override
  void dispose() {
    _value.dispose();
    super.dispose();
  }

  Future<void> _send(String value) async {
    await widget.onSave(value);
    _value.clear();
  }

  @override
  Widget build(BuildContext context) => Padding(
        padding: const EdgeInsets.only(top: 12),
        child: Row(children: [
          Icon(widget.isSet ? Icons.check_circle : Icons.circle_outlined,
              color: widget.isSet ? Colors.greenAccent : Colors.white38),
          const SizedBox(width: 10),
          Expanded(
            child: TextField(
              controller: _value,
              obscureText: widget.secret,
              decoration: InputDecoration(labelText: widget.label, hintText: widget.isSet ? 'Saisie' : 'Vide'),
            ),
          ),
          IconButton(
            tooltip: 'Enregistrer',
            onPressed: () => _value.text.trim().isEmpty ? say(context, 'Saisissez une valeur.') : _send(_value.text.trim()),
            icon: const Icon(Icons.save_outlined),
          ),
          IconButton(
            tooltip: 'Effacer',
            onPressed: widget.isSet
                ? () async {
                    if (await confirm(context, 'Effacer cette clé ?', widget.label, 'Effacer')) await _send('');
                  }
                : null,
            icon: const Icon(Icons.delete_outline),
          ),
        ]),
      );
}

class _Destination {
  _Destination(Map<String, dynamic> from)
      : name = TextEditingController(text: from['name'] as String? ?? ''),
        url = TextEditingController(text: from['url'] as String? ?? ''),
        secret = TextEditingController(),
        keySet = from['key_set'] == true,
        vertical = from['vertical'] == true,
        enabled = from['enabled'] != false;

  final TextEditingController name, url, secret;
  final bool keySet;
  bool vertical, enabled;

  Map<String, Object> toJson() => {
        'name': name.text.trim(),
        'url': url.text.trim(),
        'key': secret.text.trim(),
        'vertical': vertical,
        'enabled': enabled,
      };

  void dispose() {
    name.dispose();
    url.dispose();
    secret.dispose();
  }
}

class _Restream extends StatefulWidget {
  const _Restream({super.key, required this.initial, required this.onSave});

  final List<Map<String, dynamic>> initial;
  final Future<void> Function(List<Map<String, Object>> entries) onSave;

  @override
  State<_Restream> createState() => _RestreamState();
}

class _RestreamState extends State<_Restream> {
  late final List<_Destination> _items = [for (final item in widget.initial) _Destination(item)];

  // Adresses publiques de réception des plateformes.
  static const _presets = {
    'YouTube': 'rtmps://a.rtmps.youtube.com/live2',
    'Facebook': 'rtmps://live-api-s.facebook.com:443/rtmp',
    'TikTok': '',
    'Autre': '',
  };

  @override
  void dispose() {
    for (final item in _items) {
      item.dispose();
    }
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Section(
        title: 'Rediffusion du direct vers d’autres plateformes',
        action: PopupMenuButton<String>(
          tooltip: 'Ajouter',
          icon: const Icon(Icons.add),
          onSelected: (name) => setState(() => _items.add(_Destination(
              {'name': name, 'url': _presets[name], 'vertical': name == 'TikTok'}))),
          itemBuilder: (_) => [for (final name in _presets.keys) PopupMenuItem(value: name, child: Text(name))],
        ),
        children: [
          const Text('Le serveur renvoie le direct lui-même : la connexion de l’église n’envoie qu’un seul flux.'),
          for (final item in _items)
            Padding(
              padding: const EdgeInsets.only(top: 12),
              child: Column(children: [
                Row(children: [
                  Expanded(child: TextField(controller: item.name, decoration: const InputDecoration(labelText: 'Nom'))),
                  const SizedBox(width: 8),
                  Expanded(
                    flex: 3,
                    child: TextField(
                        controller: item.url, decoration: const InputDecoration(labelText: 'Adresse rtmp(s)://')),
                  ),
                ]),
                const SizedBox(height: 8),
                TextField(
                  controller: item.secret,
                  obscureText: true,
                  decoration: InputDecoration(
                      labelText: 'Clé de diffusion', hintText: item.keySet ? 'Saisie (vide : inchangée)' : 'Vide'),
                ),
                Wrap(spacing: 8, crossAxisAlignment: WrapCrossAlignment.center, children: [
                  FilterChip(
                      label: const Text('Activée'),
                      selected: item.enabled,
                      onSelected: (v) => setState(() => item.enabled = v)),
                  FilterChip(
                      label: const Text('Image verticale (recadrée)'),
                      selected: item.vertical,
                      onSelected: (v) => setState(() => item.vertical = v)),
                  TextButton.icon(
                    onPressed: () => setState(() => _items.remove(item)),
                    icon: const Icon(Icons.delete_outline),
                    label: const Text('Retirer'),
                  ),
                ]),
              ]),
            ),
          const SizedBox(height: 12),
          Align(
            alignment: Alignment.centerRight,
            child: FilledButton(
              onPressed: () => widget.onSave([for (final item in _items) item.toJson()]),
              child: const Text('Enregistrer la rediffusion'),
            ),
          ),
        ],
      );
}
