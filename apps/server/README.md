# Serveur EECC

Le serveur et la base de données de l'écosystème EECC (EECC Studio, EECC TV, EECC Caméra),
sur un PC Windows avec ses disques. Il répond comme Supabase : les applications changent
seulement d'adresse.

```
Téléphones, régie ──► passerelle Rust (port 80/443) ──► Django (ce PC seulement) ──► base SQLite
                         sécurité, HTTPS, direct,          comptes, données, SQL,
                         temps réel, fichiers, console     dons, trésorerie
                               └──► ffmpeg : 3 qualités, rediffusion, archive sur les disques
```

## Installer sur le PC

Il faut Windows 10 ou 11 (ou Windows Server), et un disque pour les directs.

1. Lancer **EECC-Serveur-Installateur.exe** (rien d'autre à installer : Python, Django et
   ffmpeg sont dedans). Windows peut avertir que l'éditeur est inconnu : le programme n'est
   pas signé.
2. Choisir le **disque de stockage**, puis l'**adresse du serveur** (celle du PC est proposée).
3. À la fin, la console s'ouvre : créer le compte administrateur, puis brancher
   Authenticator. Cela ne se fait que sur ce PC (`http://127.0.0.1/console/`).

Ensuite, dans la console :

- **Serveur** : l'adresse, le code de la régie, les disques, la phrase des copies.
- **SQL** : créer, modifier, supprimer des tables et des lignes.
- **Directs, Comptes, Données, Réglages, Sécurité** : le reste.

Réservez l'adresse du PC dans votre box (« réservation DHCP ») pour qu'elle ne change pas.
Le serveur démarre avec Windows, sans ouvrir de session, et se relance seul après une panne.

## Brancher les applications

| Application | Où saisir l'adresse |
|---|---|
| EECC Studio | Paramètres → Serveur → saisir, « Tester et enregistrer » |
| EECC TV | Profil → Adresse du serveur (ou en bas de l'écran de connexion), puis rouvrir |
| EECC Caméra | rien : l'adresse arrive avec le QR code de la régie |

L'adresse suffit : l'application demande elle-même la clé publique au serveur.

**La régie** doit en plus être reliée : dans Studio, « Copier le code de la régie », puis le
coller dans la console, page Serveur.

Pour que les téléphones aient la bonne adresse sans rien saisir, compilez EECC TV avec :
`flutter build apk --dart-define=SUPABASE_URL=https://api.mon-eglise.org --dart-define=SUPABASE_ANON_KEY=eecc_public_…`
(la clé se copie dans la console, page Serveur).

## Les disques

- Au choix du disque, l'installateur y crée `fichiers`, `directs` et `sauvegardes`. La base
  reste sur le disque de Windows (`C:\ProgramData\EECC\Serveur`).
- Console → Serveur → Disques : ajouter un dossier de directs sur un autre disque. Quand le
  premier a moins de 10 Go libres, les directs suivants vont sur le suivant.
- Compter environ 1,2 Go par heure de direct.
- Disque débranché : le serveur continue, ses directs réapparaissent au rebranchement.
- Donnez toujours la même lettre à chaque disque (Gestion des disques de Windows).
- Déplacer les fichiers ou le dossier principal vers un autre disque : arrêter la tâche
  « EECC Serveur », copier les dossiers, puis `eecc configure files_dir=… archive_dir=…`.

## L'éditeur SQL

La base est **SQLite**, pas PostgreSQL : la plupart des requêtes sont les mêmes, avec ces
différences :

- une valeur par défaut calculée se met entre parenthèses : `DEFAULT (now())`,
  `DEFAULT (gen_random_uuid())` ;
- les identifiants s'écrivent sans tirets ;
- les règles d'accès ne s'écrivent pas en SQL : pour une table que vous créez, choisissez
  dans la liste à gauche qui la lit et qui y ajoute (administrateurs seuls au départ).

Une table créée, ou une colonne ajoutée, est aussitôt accessible aux applications par
`/rest/v1/<table>`. Avant chaque écriture, une copie de la base est faite ; ce qui supprime
ou remplace des données demande confirmation, avec le nombre de lignes concernées.

Supprimer ou renommer une table ou une colonne qu'utilisent les applications les empêche de
fonctionner : la console le signale. Revenir en arrière : restaurer la copie `avant-sql-…`.

## Depuis internet

Sur le réseau de l'église, rien à faire. Pour les téléphones à l'extérieur :

- un nom de domaine qui pointe vers votre connexion, et dans la box une redirection des
  ports 80 et 443 vers le PC. Avec une connexion par réseau mobile, ce n'est souvent pas
  possible ;
- **le débit montant limite le nombre de spectateurs** : environ 2,7 Mbit/s chacun en 720p,
  0,7 en 360p. Avec 3 Mbit/s montants, un seul spectateur extérieur en 720p. Pour toucher
  plus de monde, rediffusez vers YouTube ou Facebook (console → Réglages), ou placez le
  serveur là où le débit est suffisant.

### HTTPS

Obligatoire depuis internet (les applications refusent d'envoyer un mot de passe en clair
hors du réseau local). Avec [win-acme](https://www.win-acme.com/), à télécharger sur son
site officiel :

```powershell
.\wacs.exe --source manual --host api.mon-eglise.org --validation filesystem --webroot C:\ProgramData\EECC\Serveur\webroot --store pfxfile --pfxfilepath C:\ProgramData\EECC\Serveur\tls --csr rsa
```

Puis, en PowerShell administrateur :

```powershell
$env:EECC_DATA = 'C:\ProgramData\EECC\Serveur'; & 'C:\Program Files\EECC Serveur\runtime\python.exe' 'C:\Program Files\EECC Serveur\api\manage.py' eecc configure https_port=443 tls_cert=C:\ProgramData\EECC\Serveur\tls\api.mon-eglise.org.pfx
```

Redémarrer le PC (ou la tâche « EECC Serveur »), puis saisir `https://api.mon-eglise.org`
dans la console, page Serveur. Le certificat renouvelé est rechargé sans redémarrage.

## Reprendre les données de Supabase

Lecture seule côté Supabase, en PowerShell administrateur :

```powershell
$env:EECC_DATA = 'C:\ProgramData\EECC\Serveur'; & 'C:\Program Files\EECC Serveur\runtime\python.exe' 'C:\Program Files\EECC Serveur\api\manage.py' eecc import-supabase https://xxxx.supabase.co --anon-key sb_publishable_xxxx
```

La clé `service_role` est demandée au clavier et n'est pas enregistrée. Chaque ancien mot de
passe est vérifié chez Supabase à la première connexion, puis gardé ici : ne fermez le projet
Supabase qu'une fois tout le monde reconnecté.

## Entretien

- **Copies** : toutes les heures dans `…\sauvegardes` (48 gardées), plus une avant chaque
  écriture en SQL (30 gardées). Saisissez la phrase secrète pour les chiffrer, et recopiez-en
  ailleurs : une panne du disque les emporterait.
- **Restaurer** : arrêter la tâche « EECC Serveur », puis `eecc restore <fichier>`.
- **Mise à jour** : lancer le nouvel installateur. Réglages et données restent.
- **Mot de passe oublié** : `eecc admin vous@exemple.org --reset-totp`.
- **Journaux** : `C:\ProgramData\EECC\Serveur\logs`.
- **Désinstaller** : par Windows. Les données et les disques ne sont pas touchés.

(`eecc …` désigne la commande `runtime\python.exe api\manage.py eecc …` ci-dessus.)

## Fabriquer l'installateur

Sur le PC de développement (Rust `stable-x86_64-pc-windows-gnu`, Flutter, Inno Setup 6) :

```powershell
powershell -ExecutionPolicy Bypass -File apps\server\windows\build.ps1
```

## Essais

```powershell
cd apps\server\api ; python manage.py test core
cd apps\server\gateway ; cargo +stable-x86_64-pc-windows-gnu test --release
cd apps\server_console ; flutter test
```

(Pour Rust, ajouter au `PATH` le dossier `self-contained` de la chaîne GNU, comme dans
`build.ps1`.)

## Limites

- Un seul serveur, base SQLite : suffisant pour une église, pas pour des dizaines de milliers
  de comptes actifs en même temps.
- Au-delà du débit de la connexion, il faudrait un réseau de distribution (CDN) devant
  `/live/` et `/archive/`.
- Les dons et retraits réels n'ont pas été essayés avec MaishaPay ni Brevo depuis ce serveur.
