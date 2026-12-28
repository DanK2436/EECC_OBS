// Ce qui dépend du navigateur, à part pour que les essais tournent sans lui.
export 'platform_stub.dart' if (dart.library.js_interop) 'platform_web.dart';
