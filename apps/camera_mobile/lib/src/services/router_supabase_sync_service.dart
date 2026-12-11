import 'dart:convert';
import 'dart:io';
import 'package:flutter/foundation.dart';
import 'package:http/http.dart' as http;
import '../models/live_camera_settings.dart';
import '../models/session_config.dart';

/// Maintient l'appairage QR entre EECC Caméra, le routeur et la table Supabase `camera_router_sessions`.
class RouterSupabaseSyncService {
  static const String _defaultSupabaseUrl = 'https://rwojdiomftillhsamjal.supabase.co';
  static const String _defaultAnonKey = 'sb_publishable_GjqG64b82uXaDQzGJmo3Aw_pIcpjxKb';

  static Future<String?> _detectLocalIp() async {
    try {
      final ifaces = await NetworkInterface.list(type: InternetAddressType.IPv4);
      for (final iface in ifaces) {
        for (final addr in iface.addresses) {
          if (!addr.isLoopback) return addr.address;
        }
      }
    } catch (_) {}
    return null;
  }

  static Future<bool> syncCameraSession({
    required StudioSessionConfig config,
    required String deviceId,
    required LiveCameraSettings settings,
  }) async {
    final sessionCode = config.sessionCode;
    if (sessionCode == null || sessionCode.isEmpty) return false;

    final url = (config.supabaseUrl?.isNotEmpty == true ? config.supabaseUrl! : _defaultSupabaseUrl);
    final key = (config.supabaseAnonKey?.isNotEmpty == true ? config.supabaseAnonKey! : _defaultAnonKey);
    final localIp = await _detectLocalIp();

    try {
      final resp = await http
          .post(
            Uri.parse('$url/rest/v1/rpc/camera_join_router_session'),
            headers: {
              'Content-Type': 'application/json',
              'apikey': key,
              'Authorization': 'Bearer $key',
            },
            body: jsonEncode({
              'p_session_code': sessionCode,
              'p_session_token': config.token,
              'p_device_id': deviceId,
              'p_device_name': config.displayName,
              'p_platform': Platform.operatingSystem,
              'p_local_ip': localIp,
              'p_stream_url': config.controlWebSocketUrl,
              'p_video_settings': settings.toJson(),
              'p_is_muted': settings.isMuted,
            }),
          )
          .timeout(const Duration(seconds: 6));

      return resp.statusCode >= 200 && resp.statusCode < 300;
    } catch (e) {
      debugPrint('Supabase router sync notice: $e');
      return false;
    }
  }
}
