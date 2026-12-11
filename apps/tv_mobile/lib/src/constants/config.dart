class EeccConfig {
  static const String appName = 'EECC TV';
  static const String appVersion = '1.0.0';

  // Supabase Configuration Réelle
  static const String supabaseUrl = String.fromEnvironment(
    'SUPABASE_URL',
    defaultValue: 'https://rwojdiomftillhsamjal.supabase.co',
  );

  static const String supabaseAnonKey = String.fromEnvironment(
    'SUPABASE_ANON_KEY',
    defaultValue: 'sb_publishable_GjqG64b82uXaDQzGJmo3Aw_pIcpjxKb',
  );

  // Supabase Storage Buckets
  static const String storagePodcastsBucket = 'podcasts';
  static const String storageDocumentsBucket = 'documents';

  // Maishapay Configuration publique (clé publique uniquement ; la clé secrète reste côté Supabase)
  static const String maishapayPublicKey = String.fromEnvironment(
    'MAISHAPAY_PUBLIC_KEY',
    defaultValue:
        r'MP-LIVEPK-Fty0R$voJEFJyR2TDWVpJdnHFa$huLHiWvvezXdVFoHpAuXCi$1vr0w2/2UXVOul1Bve8$1RJmFcbCPYOpt9tfDE1Oo4Rf.I7$rpc52a9s2JoOuwAdM9URY$',
  );

  // Liens officiels
  static const String churchWebsite = 'https://eecc-eglise.org';
}
