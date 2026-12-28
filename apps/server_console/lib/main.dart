import 'package:flutter/material.dart';

import 'api.dart';
import 'screens/dashboard.dart';
import 'screens/data.dart';
import 'screens/lives.dart';
import 'screens/login.dart';
import 'screens/security.dart';
import 'screens/server.dart';
import 'screens/settings.dart';
import 'screens/sql.dart';
import 'screens/users.dart';

void main() => runApp(ConsoleApp(api: Api(base: Uri.base)));

const gold = Color(0xFFE6B84C);
const navy = Color(0xFF0E1424);

ThemeData consoleTheme() {
  final colors = ColorScheme.fromSeed(seedColor: gold, brightness: Brightness.dark)
      .copyWith(primary: gold, onPrimary: navy, surface: navy);
  return ThemeData(
    colorScheme: colors,
    fontFamily: 'Roboto',
    scaffoldBackgroundColor: navy,
    cardTheme: const CardThemeData(color: Color(0xFF161E33), elevation: 0),
    inputDecorationTheme: const InputDecorationTheme(border: OutlineInputBorder()),
  );
}

class ConsoleApp extends StatelessWidget {
  const ConsoleApp({super.key, required this.api});

  final Api api;

  @override
  Widget build(BuildContext context) => MaterialApp(
        title: 'EECC Serveur',
        debugShowCheckedModeBanner: false,
        theme: consoleTheme(),
        home: ListenableBuilder(
          listenable: api,
          builder: (context, _) => api.signedIn ? Shell(api: api) : LoginScreen(api: api),
        ),
      );
}

class Shell extends StatefulWidget {
  const Shell({super.key, required this.api});

  final Api api;

  @override
  State<Shell> createState() => _ShellState();
}

class _ShellState extends State<Shell> {
  int _index = 0;

  static const _pages = [
    (Icons.dashboard_outlined, 'Accueil'),
    (Icons.video_library_outlined, 'Directs'),
    (Icons.people_outline, 'Comptes'),
    (Icons.table_chart_outlined, 'Données'),
    (Icons.terminal, 'SQL'),
    (Icons.dns_outlined, 'Serveur'),
    (Icons.tune, 'Réglages'),
    (Icons.shield_outlined, 'Sécurité'),
  ];

  Widget _page() => switch (_index) {
        0 => DashboardScreen(api: widget.api),
        1 => LivesScreen(api: widget.api),
        2 => UsersScreen(api: widget.api),
        3 => DataScreen(api: widget.api),
        4 => SqlScreen(api: widget.api),
        5 => ServerScreen(api: widget.api),
        6 => SettingsScreen(api: widget.api),
        _ => SecurityScreen(api: widget.api),
      };

  @override
  Widget build(BuildContext context) {
    final width = MediaQuery.sizeOf(context).width;
    final narrow = width < 720;
    final content = Padding(
      padding: const EdgeInsets.all(16),
      // La clé vide l'écran précédent quand on change de page.
      child: KeyedSubtree(key: ValueKey(_index), child: _page()),
    );
    return Scaffold(
      appBar: AppBar(
        title: Text('EECC Serveur — ${_pages[_index].$2}'),
        actions: [
          if (!narrow && widget.api.email != null) Center(child: Text(widget.api.email!)),
          IconButton(tooltip: 'Se déconnecter', onPressed: widget.api.signOut, icon: const Icon(Icons.logout)),
        ],
      ),
      // Huit pages ne tiennent pas en bas d'un téléphone : elles sont dans un volet.
      drawer: narrow
          ? NavigationDrawer(
              selectedIndex: _index,
              onDestinationSelected: (i) {
                setState(() => _index = i);
                Navigator.pop(context);
              },
              children: [
                const SizedBox(height: 16),
                for (final (icon, label) in _pages) NavigationDrawerDestination(icon: Icon(icon), label: Text(label)),
              ],
            )
          : null,
      body: narrow
          ? content
          : Row(children: [
              SingleChildScrollView(
                child: ConstrainedBox(
                  constraints: BoxConstraints(minHeight: MediaQuery.sizeOf(context).height - 56),
                  child: IntrinsicHeight(
                    child: NavigationRail(
                extended: width >= 1100,
                labelType: width >= 1100 ? null : NavigationRailLabelType.all,
                selectedIndex: _index,
                onDestinationSelected: (i) => setState(() => _index = i),
                destinations: [
                  for (final (icon, label) in _pages)
                    NavigationRailDestination(icon: Icon(icon), label: Text(label)),
                ],
                    ),
                  ),
                ),
              ),
              const VerticalDivider(width: 1),
              Expanded(child: content),
            ]),
    );
  }
}
