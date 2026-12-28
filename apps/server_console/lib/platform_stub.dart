final Map<String, String> _memory = {};

String? readSession(String key) => _memory[key];

void writeSession(String key, String? value) =>
    value == null ? _memory.remove(key) : _memory[key] = value;

void openInNewTab(String url) {}
