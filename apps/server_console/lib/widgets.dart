import 'dart:async';

import 'package:flutter/material.dart';

/// Charge, affiche, et permet de réessayer. `every` : rafraîchit sans clignoter.
class Loader<T> extends StatefulWidget {
  const Loader({super.key, required this.load, required this.builder, this.every});

  final Future<T> Function() load;
  final Widget Function(BuildContext context, T data, Future<void> Function() reload) builder;
  final Duration? every;

  @override
  State<Loader<T>> createState() => _LoaderState<T>();
}

class _LoaderState<T> extends State<Loader<T>> {
  T? _data;
  Object? _error;
  Timer? _timer;
  int _turn = 0;

  @override
  void initState() {
    super.initState();
    _reload();
    final every = widget.every;
    if (every != null) _timer = Timer.periodic(every, (_) => _reload());
  }

  @override
  void dispose() {
    _timer?.cancel();
    super.dispose();
  }

  Future<void> _reload() async {
    // Seule la dernière demande compte : une réponse en retard n'écrase rien.
    final turn = ++_turn;
    try {
      final data = await widget.load();
      if (mounted && turn == _turn) {
        setState(() {
          _data = data;
          _error = null;
        });
      }
    } on Object catch (error) {
      if (mounted && turn == _turn) setState(() => _error = error);
    }
  }

  @override
  Widget build(BuildContext context) {
    final data = _data;
    if (data != null) {
      return Column(children: [
        if (_error != null) Banner_(text: '$_error'),
        Expanded(child: widget.builder(context, data, _reload)),
      ]);
    }
    if (_error != null) {
      return Center(
        child: Column(mainAxisSize: MainAxisSize.min, children: [
          Text('$_error', textAlign: TextAlign.center),
          const SizedBox(height: 12),
          FilledButton(onPressed: _reload, child: const Text('Réessayer')),
        ]),
      );
    }
    return const Center(child: CircularProgressIndicator());
  }
}

class Banner_ extends StatelessWidget {
  const Banner_({super.key, required this.text, this.warning = true});

  final String text;
  final bool warning;

  @override
  Widget build(BuildContext context) {
    final color = warning ? Colors.orangeAccent : Theme.of(context).colorScheme.primary;
    return Container(
      width: double.infinity,
      margin: const EdgeInsets.only(bottom: 8),
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(
        color: color.withValues(alpha: .12),
        borderRadius: BorderRadius.circular(10),
        border: Border.all(color: color.withValues(alpha: .5)),
      ),
      child: Row(children: [
        Icon(warning ? Icons.warning_amber_rounded : Icons.info_outline, color: color),
        const SizedBox(width: 10),
        Expanded(child: Text(text)),
      ]),
    );
  }
}

/// Un bloc titré.
class Section extends StatelessWidget {
  const Section({super.key, required this.title, required this.children, this.action});

  final String title;
  final Widget? action;
  final List<Widget> children;

  @override
  Widget build(BuildContext context) => Card(
        margin: const EdgeInsets.only(bottom: 16),
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            Row(children: [
              Expanded(child: Text(title, style: Theme.of(context).textTheme.titleMedium)),
              ?action,
            ]),
            const SizedBox(height: 8),
            ...children,
          ]),
        ),
      );
}

void say(BuildContext context, String message) =>
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(message)));

/// Fait une action et dit ce qui s'est passé.
Future<bool> attempt(BuildContext context, Future<Object?> Function() action, [String? done]) async {
  final messenger = ScaffoldMessenger.of(context);
  try {
    await action();
    if (done != null) messenger.showSnackBar(SnackBar(content: Text(done)));
    return true;
  } on Object catch (error) {
    messenger.showSnackBar(SnackBar(content: Text('$error')));
    return false;
  }
}

Future<bool> confirm(BuildContext context, String title, String message, String action) async =>
    await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text(title),
        content: Text(message),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Annuler')),
          FilledButton(
            style: FilledButton.styleFrom(backgroundColor: Colors.redAccent, foregroundColor: Colors.white),
            onPressed: () => Navigator.pop(context, true),
            child: Text(action),
          ),
        ],
      ),
    ) ??
    false;
