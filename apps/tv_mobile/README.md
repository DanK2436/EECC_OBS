# EECC TV (Mobile Android)

Application mobile officielle pour les fidèles et le grand public, développée en Flutter / Dart.

## Fonctionnalités principales
- **Direct in-app** : visionnage du culte en streaming direct sans quitter l'application.
- **Replays** : catalogue pointant vers les replays externes (YouTube, Facebook, TikTok) pour préserver le stockage.
- **Médiathèque** : écoute des podcasts audio et téléchargement des documents (PDF, DOCX, TXT), stockés dans **Supabase Storage** (buckets `podcasts` et `documents`). Google Drive n'est pas utilisé : la migration `20261111000003_supabase_storage.sql` l'a remplacé.
- **Bible intégrée** : version Louis Segond avec recherche par livre, chapitre et verset.
- **Dons sécurisés** : participation financière via Maishapay (Mobile Money et Carte bancaire), en $, £, FCFA (XAF) et FC (CDF).

## Plateformes

Seul **Android** est livré (APK construit par la CI, `minSdkVersion 24`, soit Android 7.0 minimum). Le dossier `ios/` n'existe pas dans ce dépôt : aucune application iOS n'est produite. Pour l'ajouter, il faut un Mac avec Xcode, `flutter create --platforms=ios .` dans ce dossier, puis la configuration des permissions et de la signature Apple.
