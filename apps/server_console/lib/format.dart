String bytes(num? value) {
  if (value == null) return '—';
  var size = value.toDouble();
  var unit = 0;
  const units = ['o', 'Ko', 'Mo', 'Go', 'To'];
  while (size >= 1024 && unit < units.length - 1) {
    size /= 1024;
    unit++;
  }
  final text = unit == 0 ? size.round().toString() : size.toStringAsFixed(1).replaceAll('.', ',');
  return '$text ${units[unit]}';
}

String duration(num? seconds) {
  if (seconds == null) return '—';
  final total = seconds.round();
  final hours = total ~/ 3600;
  final minutes = total % 3600 ~/ 60;
  if (hours > 0) return '$hours h ${minutes.toString().padLeft(2, '0')}';
  if (minutes > 0) return '$minutes min ${(total % 60).toString().padLeft(2, '0')}';
  return '$total s';
}

/// Date ISO du serveur, affichée à l'heure de ce PC.
String date(Object? iso) {
  final parsed = iso == null ? null : DateTime.tryParse(iso.toString())?.toLocal();
  if (parsed == null) return '—';
  String two(int n) => n.toString().padLeft(2, '0');
  return '${two(parsed.day)}/${two(parsed.month)}/${parsed.year} ${two(parsed.hour)}:${two(parsed.minute)}';
}
