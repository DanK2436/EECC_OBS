import 'package:web/web.dart' as web;

// « sessionStorage » : la session disparaît à la fermeture de l'onglet.
String? readSession(String key) => web.window.sessionStorage.getItem(key);

void writeSession(String key, String? value) => value == null
    ? web.window.sessionStorage.removeItem(key)
    : web.window.sessionStorage.setItem(key, value);

void openInNewTab(String url) => web.window.open(url, '_blank', 'noopener');
