import '../pairing/pairing_payload.dart';

enum TallyState {
  standby,
  preview,
  program,
}

class StudioSessionConfig {
  final String studioIp;
  final int port;
  final String token;
  final String studioName;
  final String displayName;
  final DateTime expiresAt;
  final String path;
  final String codec;
  final int bitrateKbps;
  final int fps;
  final String targetResolution;
  final String? routerGateway;
  final String? sessionCode;
  final String? supabaseUrl;
  final String? supabaseAnonKey;

  const StudioSessionConfig({
    required this.studioIp,
    required this.port,
    required this.token,
    required this.studioName,
    required this.displayName,
    required this.expiresAt,
    this.path = '/camera/control',
    this.codec = 'h264_webrtc_stream',
    this.bitrateKbps = 25000,
    this.fps = 300,
    this.targetResolution = '16K Ultra-HD',
    this.routerGateway,
    this.sessionCode,
    this.supabaseUrl,
    this.supabaseAnonKey,
  });

  String get controlWebSocketUrl => 'ws://$studioIp:$port$path';

  factory StudioSessionConfig.parseQr(String raw, {DateTime? now}) {
    final payload = PairingPayload.parse(raw, now: now);
    return StudioSessionConfig(
      studioIp: payload.studioIp,
      port: payload.port,
      token: payload.token,
      studioName: payload.studioName,
      displayName: 'Caméra Mobile HD',
      expiresAt: payload.expiresAt,
      path: payload.path,
      routerGateway: payload.routerGateway,
      sessionCode: payload.sessionCode,
      supabaseUrl: payload.supabaseUrl,
      supabaseAnonKey: payload.supabaseAnonKey,
    );
  }

  StudioSessionConfig withDisplayName(String name) {
    final trimmed = name.trim();
    final safe = trimmed.isEmpty
        ? 'Caméra Mobile HD'
        : (trimmed.length <= 40 ? trimmed : trimmed.substring(0, 40));
    return copyWith(displayName: safe);
  }

  StudioSessionConfig copyWith({
    String? studioIp,
    int? port,
    String? token,
    String? studioName,
    String? displayName,
    DateTime? expiresAt,
    String? path,
    String? codec,
    int? bitrateKbps,
    int? fps,
    String? targetResolution,
    String? routerGateway,
    String? sessionCode,
    String? supabaseUrl,
    String? supabaseAnonKey,
  }) {
    return StudioSessionConfig(
      studioIp: studioIp ?? this.studioIp,
      port: port ?? this.port,
      token: token ?? this.token,
      studioName: studioName ?? this.studioName,
      displayName: displayName ?? this.displayName,
      expiresAt: expiresAt ?? this.expiresAt,
      path: path ?? this.path,
      codec: codec ?? this.codec,
      bitrateKbps: bitrateKbps ?? this.bitrateKbps,
      fps: fps ?? this.fps,
      targetResolution: targetResolution ?? this.targetResolution,
      routerGateway: routerGateway ?? this.routerGateway,
      sessionCode: sessionCode ?? this.sessionCode,
      supabaseUrl: supabaseUrl ?? this.supabaseUrl,
      supabaseAnonKey: supabaseAnonKey ?? this.supabaseAnonKey,
    );
  }
}
