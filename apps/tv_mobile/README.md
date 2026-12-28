# EECC TV (Mobile Android)

Application mobile officielle pour les fidèles et le grand public, développée en Flutter / Dart.

## Fonctionnalités principales
- **Direct in-app** : visionnage du culte en streaming direct sans quitter l'application.
- **Replays** : catalogue pointant vers les replays externes (YouTube, Facebook, TikTok) pour préserver le stockage.
- **Médiathèque** : écoute des podcasts audio et téléchargement des documents (PDF, DOCX, TXT), stockés dans **Supabase Storage** (buckets `podcasts` et `documents`). Google Drive n'est pas utilisé : la migration `20261111000003_supabase_storage.sql` l'a remplacé.
- **Bible intégrée** : version Louis Segond avec recherche par livre, chapitre et verset.
- **Dons sécurisés** : participation financière via Maishapay (Mobile Money et Carte bancaire), en $, £, FCFA (XAF) et FC (CDF).
- **Notifications du direct** (sans Firebase) : « Le culte commence en direct », puis les nouveaux messages et images pendant le direct. Un appui ouvre l'onglet Direct. Se coupe dans Profil > « Notifications de culte ». Détails et limites plus bas.

## Plateformes

Seul **Android** est livré (APK construit par la CI, `minSdkVersion 24`, soit Android 7.0 minimum). Le dossier `ios/` n'existe pas dans ce dépôt : aucune application iOS n'est produite. Pour l'ajouter, il faut un Mac avec Xcode, `flutter create --platforms=ios .` dans ce dossier, puis la configuration des permissions et de la signature Apple.

## Notifications du direct (veille, sans Firebase)

### Comment ça marche

1. **Dans Supabase**, la table `live_feed` reçoit une ligne seulement quand il se passe quelque chose :
   - `live_started` : la régie lance le direct (une seule annonce par culte, même si la diffusion est relancée) ;
   - `message` : un message est publié sur le direct (`content_comments`, type `live`) ;
   - `image` : une image est publiée pendant le direct (`album_photos`) ;
   - `live_ended` : la régie termine le direct.

   Ces lignes sont écrites par la base elle-même (déclencheurs de la migration `supabase/migrations/20261222000000_live_feed.sql`). Rien à changer dans EECC Studio.
2. **Sur le téléphone**, un service Android reste actif en permanence, avec une petite notification discrète « EECC TV veille les directs ». Il :
   - écoute `live_feed` en temps réel (Supabase Realtime), avec reconnexion automatique (5 s, 10 s, 30 s… jusqu'à 5 min) ;
   - si le temps réel ne marche pas, interroge Supabase toutes les 2 minutes ; sinon une fois par quart d'heure par sécurité, et à chaque reconnexion pour rattraper ce qui a été manqué ;
   - redémarre seul quand le téléphone redémarre et après une mise à jour d'EECC TV.
3. **Les notifications** :
   - « Le culte commence en direct » : alerte avec son ;
   - « Nouveau message » / « 3 nouveaux messages sur le direct » et « Nouvelle image du direct » : une seule notification par type, qui se met à jour en silence (le téléphone ne sonne qu'une fois) ;
   - pas d'alerte de message ou d'image quand EECC TV est déjà ouverte à l'écran ;
   - un appui ouvre l'onglet Direct.

L'interrupteur Profil > « Notifications de culte » démarre ou arrête le service. Le choix est gardé, même après un redémarrage du téléphone.

### À faire une seule fois dans Supabase

Sans cette étape, l'application fonctionne normalement mais ne prévient de rien.

- Supabase > **SQL Editor** > nouvelle requête.
- Coller le contenu de `supabase/migrations/20261222000000_live_feed.sql` puis « Run ».

C'est tout : pas de compte Firebase, pas de clé, pas de fonction à déployer.

### Limites d'Android (à connaître)

Sans Firebase, la seule façon d'être prévenu à tout moment est un service qui reste allumé. Android l'encadre :

- **Autorisation des notifications (Android 13 et plus)** : demandée au premier lancement. Si elle est refusée, la veille tourne mais rien ne s'affiche. Pour corriger : Réglages > Applications > EECC TV > Notifications.
- **Type du service (Android 14 et plus)** : Android exige d'en déclarer le type. EECC TV utilise `specialUse` :
  - `dataSync` aurait été limité à **6 heures par jour sur Android 15**, puis arrêté de force, et Android 15 interdit de le relancer au démarrage du téléphone ;
  - `specialUse` n'a pas de limite de durée et peut démarrer avec le téléphone.
- **Batterie** : pour garder la connexion ouverte écran éteint, le service empêche le processeur de s'endormir complètement (verrou « wake lock »). C'est le prix d'une veille permanente sans Firebase : comptez quelques pour cent de batterie par jour selon le téléphone. Couper l'interrupteur arrête tout.
- **Optimisation de batterie des fabricants** : Tecno, Infinix, itel, Xiaomi, Huawei, Oppo, Samsung… arrêtent souvent les applications en arrière-plan. Dans Profil, la ligne « Garder la veille active » ouvre la demande Android pour exclure EECC TV de l'optimisation de batterie. Sur certains téléphones, il faut aussi autoriser le « démarrage automatique » dans les réglages du fabricant (voir <https://dontkillmyapp.com>, par marque). Si EECC TV est arrêtée de force depuis les réglages (« Forcer l'arrêt »), Android ne la relance plus, même au redémarrage du téléphone, tant que l'utilisateur ne l'a pas rouverte.
- **Notification « EECC TV veille les directs »** : elle est obligatoire pour un service de premier plan. On peut la masquer (appui long > désactiver le canal « Veille des directs ») sans arrêter la veille.
- **Retard possible** : en mode « Doze » profond (téléphone immobile, écran éteint longtemps) ou sans réseau, l'alerte peut arriver avec du retard. Elle n'est pas perdue : la veille rattrape à la reconnexion. Une annonce de début de direct de plus de 3 heures, ou un message de plus de 10 minutes, n'est plus affiché.

### Si EECC TV est publiée un jour sur le Play Store

L'APK est aujourd'hui distribué hors Play Store (CI GitHub). Pour le Play Store, il faudrait :

- **déclarer le service `specialUse`** dans la Play Console, avec une justification (et parfois une vidéo) : Google peut la refuser et demander Firebase Cloud Messaging à la place ;
- **justifier la permission `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`**, réservée par Google aux applications qui ne peuvent pas fonctionner autrement ;
- **s'attendre à un avertissement** dans les statistiques Android vitals : un wake lock permanent est compté comme « excessif » et peut réduire la visibilité de l'application.

### Coût côté Supabase

Chaque téléphone garde **une connexion Realtime ouverte en permanence**. Les offres Supabase limitent le nombre de connexions simultanées (environ 200 en offre gratuite, 500 en offre Pro au moment de l'écriture ; vérifier la page Tarifs). Au-delà, les téléphones en trop passent automatiquement à l'interrogation toutes les 2 minutes : ça marche encore, avec un peu de retard et un peu plus de trafic. Les messages Realtime, eux, sont peu nombreux : un par événement (début du direct, message, image), pas de battement de cœur de la régie.

### Vérifier que tout marche

1. Installer le nouvel APK, ouvrir EECC TV et **autoriser les notifications**.
2. La notification « EECC TV veille les directs » apparaît.
3. Dans Profil, toucher « Garder la veille active » si la ligne est affichée.
4. Fermer EECC TV, puis lancer le direct dans EECC Studio : « Le culte commence en direct » arrive en quelques secondes. Un appui ouvre l'onglet Direct.
5. Pendant le direct, publier un message depuis un autre téléphone : « Nouveau message sur le direct » apparaît.

### En cas de problème

- Rien n'arrive : vérifier que la migration `live_feed` a bien été appliquée (SQL Editor : `select * from public.live_feed order by id desc limit 10;`). Une ligne `live_started` doit apparaître quand la régie lance le direct.
- Une ligne apparaît mais pas la notification : autorisation des notifications refusée, ou téléphone qui a coupé EECC TV (optimisation de batterie, voir plus haut).
- Pour refaire un essai d'annonce tout de suite (une seule annonce par culte) : terminer le direct dans Studio, attendre 15 minutes, ou vider le fil avec `delete from public.live_feed;`.
