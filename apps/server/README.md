# Serveur EECC

Le serveur et la base de données de l'écosystème EECC (EECC Studio, EECC TV, EECC Caméra, la
page de partage), sur Windows. Il répond comme Supabase : les applications changent seulement
d'adresse et de clé.

```
Internet ──► passerelle Rust (ports 80/443) ──► Django (127.0.0.1) ──► base SQLite
              sécurité, HTTPS, direct,           comptes, données,
              temps réel, fichiers, console      procédures, dons, trésorerie
                        │
                        └──► ffmpeg : 3 qualités, rediffusion, archive de chaque direct
```

## Ce qu'il fait

- **Comptes, données, procédures** utilisés par les applications, avec les mêmes droits d'accès.
- **Codes par e-mail, dons, retraits** (Brevo, MaishaPay) : les clés restent sur le serveur.
- **Direct** : la régie envoie un flux ; le serveur sert 720p, 480p et 360p, renvoie vers
  YouTube, Facebook ou TikTok, garde la vidéo entière et la publie comme replay.
- **Temps réel** : direct, annonces et contenus arrivent sans recharger.
- **Console** (`/console/`) : directs, comptes, données, réglages, blocages, copies, journal.
- **Sécurité** : seule la passerelle est exposée ; HTTPS ; blocage des attaques ; mots de passe
  hachés (scrypt) ; console avec code Authenticator ; copies chiffrées (AES-256).

## La machine à louer

- Windows Server 2022 ou plus récent, 4 cœurs, 8 Go de mémoire.
- **Débit** : environ 2,7 Mbit/s par spectateur en 720p (0,7 en 360p). 100 spectateurs en
  720p demandent donc à peu près 270 Mbit/s.
- **Disque** : environ 1,2 Go par heure de direct archivé.
- Un nom de domaine qui pointe vers le serveur (par exemple `api.mon-eglise.org`).

## Installation

Sur le PC de développement (Rust `stable-x86_64-pc-windows-gnu` et Flutter) :

```powershell
powershell -ExecutionPolicy Bypass -File apps\server\windows\build.ps1
```

Copier `apps\server\dist\eecc-server` sur le serveur. Y installer Python 3.12+ « pour tous les
utilisateurs » et ffmpeg, puis dans un PowerShell administrateur :

```powershell
.\installer.ps1 -Domaine api.mon-eglise.org
```

Le script demande l'adresse et le mot de passe de l'administrateur, le secret de la régie et la
phrase des copies. Ouvrir ensuite `http://127.0.0.1/console/` **sur le serveur** pour brancher
Authenticator (ce n'est possible que depuis le serveur).

### HTTPS

Obtenir un certificat gratuit avec [win-acme](https://www.win-acme.com/) (à télécharger sur
son site officiel) :

```powershell
.\wacs.exe --source manual --host api.mon-eglise.org --validation filesystem --webroot C:\EECC\data\webroot --store pfxfile --pfxfilepath C:\EECC\data\tls --csr rsa
```

Choisir un mot de passe pour le fichier, puis :

```powershell
.\installer.ps1 -Domaine api.mon-eglise.org -Certificat C:\EECC\data\tls\api.mon-eglise.org.pfx
```

Le certificat renouvelé par win-acme est rechargé sans redémarrage (si le mot de passe et le
nom du fichier ne changent pas).

## Reprendre les données de Supabase

Lecture seule côté Supabase. Dans le dossier du serveur (`C:\EECC\server`) :

```powershell
$env:EECC_DATA = 'C:\EECC\data'; .\venv\Scripts\python.exe api\manage.py eecc import-supabase https://xxxx.supabase.co --anon-key sb_publishable_xxxx
```

La clé `service_role` est demandée au clavier et n'est pas enregistrée. Les mots de passe ne
sortent pas de Supabase : chacun est vérifié là-bas à la première connexion, puis gardé ici.
Ne fermez le projet Supabase qu'une fois tout le monde reconnecté, ou les autres devront
redemander un mot de passe.

## Brancher les applications

La clé publique s'affiche avec `manage.py eecc info`.

| Application | Réglage |
|---|---|
| EECC TV | `flutter build apk --dart-define=SUPABASE_URL=https://api.mon-eglise.org --dart-define=SUPABASE_ANON_KEY=eecc_public_…` |
| EECC Studio | variables Windows `EECC_SUPABASE_URL` et `EECC_SUPABASE_ANON_KEY` |
| EECC Caméra | rien : l'adresse arrive avec le QR code de la régie |
| Page de partage | définir `window.EECC_CONFIG = { url, key }` avant `app.js` |

Les rediffusions (YouTube…) se règlent dans la console : retirez-les alors d'EECC Studio, pour
que la connexion de l'église n'envoie qu'un seul flux.

## Entretien

- **Copies** : toutes les heures dans `C:\EECC\data\backups` (48 gardées). Recopiez-en
  ailleurs : une panne du disque emporterait aussi les copies.
- **Restaurer** : arrêter les tâches `EECC-*`, puis `manage.py eecc restore <fichier>`.
- **Mise à jour** : relancer `build.ps1`, copier, relancer `installer.ps1`. Les données restent.
- **Mot de passe administrateur oublié** : `manage.py eecc admin vous@exemple.org --reset-totp`.
- **Journaux** : `C:\EECC\data\logs`.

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
- La diffusion vers les spectateurs part de ce serveur ; au-delà de son débit, il faudra un
  réseau de distribution (CDN) devant `/live/` et `/archive/`.
- Les dons et retraits réels n'ont pas été essayés avec MaishaPay ni Brevo depuis ce serveur.
