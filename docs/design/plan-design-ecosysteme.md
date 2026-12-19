# Plan de design — écosystème EECC

Ce document fixe la direction visuelle commune avant toute modification de code.
Les couleurs actuelles de chaque application sont **conservées à l'identique** ;
le travail porte sur la typographie, la composition, les états et les textes.

## Sujet, public, rôle

| Application | Qui l'utilise | Rôle principal |
|---|---|---|
| EECC TV (mobile) | Les fidèles, souvent sur des téléphones modestes, parfois âgés | Suivre le culte en direct, lire la Bible, donner |
| EECC CAM (mobile) | Les bénévoles caméra, dans une salle de culte sombre | Filmer et savoir d'un coup d'œil si l'on est à l'antenne |
| EECC Studio (Windows) | L'opérateur de régie, sous pression pendant le culte | Choisir les plans, habiller, diffuser |
| Page de partage (web) | Une personne qui reçoit un lien | Voir le contenu et ouvrir l'application |

## Le fil conducteur : l'anneau

Le logo EECC est un **anneau rouge** qui entoure la colombe, le globe et la Bible ouverte.
C'est l'élément propre à l'église, que personne d'autre n'a. Il devient le seul signe
fort de tout l'écosystème, et il a un sens précis : **l'anneau rouge = en direct / à l'antenne**.

- EECC TV : le badge « En direct » est un petit anneau rouge (pas une pastille pleine) ;
  la vignette du direct sur l'accueil est cerclée du même rouge quand le culte est en cours.
- EECC CAM : le cadre de visée prend un anneau rouge épais quand la caméra est au programme
  (le vert reste pour l'aperçu), lisible à 5 mètres.
- EECC Studio : le moniteur Programme porte le même liseré rouge, l'Aperçu le vert.
- Page de partage : l'anneau signale un lien vers un direct en cours.

Partout ailleurs, on reste sobre : aucune autre décoration rouge.

## Couleurs (inchangées)

| Rôle | EECC TV | EECC CAM | EECC Studio | Page web |
|---|---|---|---|---|
| Fond | `#F8FAFC` | `#000000` | `#202225` / `#18191C` | `#0B1120` |
| Surface | `#FFFFFF` | `#18181B` | `#23272A` | `#111827` |
| Marque / action | `#1E3A8A` · `#2563EB` | `#1E3A8A` · `#3B82F6` | `#2089E6` | `#38BDF8` |
| Texte | `#0F172A` · `#475569` | `#FFFFFF` · `#A1A1AA` | `#DCDDDE` · `#8E9297` | `#F8FAFC` · `#94A3B8` |
| Direct / antenne (l'anneau) | `#B91C1C` | `#E11D48` | `#E03232` | `#DC2626` |
| Or (dons, versets) | `#D97706` | — | — | — |

Seule règle d'usage nouvelle : l'or `#D97706` est réservé à l'Écriture (numéros de versets,
références) et aux dons ; il n'apparaît plus comme simple couleur « d'avertissement ».

## Typographie

- **Atkinson Hyperlegible** — interface d'EECC TV, d'EECC CAM et de la page web.
  Dessinée pour les personnes malvoyantes : lettres très distinctes même en petit,
  sur écran bas de gamme ou en plein soleil. Graisses 400 et 700 seulement.
- **Literata** — texte biblique et versets (EECC TV, page web).
  Dessinée pour la lecture longue sur écran. Corps 18, interligne 1,6, mesure ≤ 70 caractères.
  Numéros de versets en petit, couleur or.
- **Bahnschrift** — EECC Studio (fournie avec Windows, aucun fichier à installer).
  Style DIN, celui des régies et de la signalétique : chiffres nets pour les durées
  et les niveaux, version condensée pour les en-têtes de docks.

Échelle (mobile) : 13 · 15 · 18 · 22 · 28. Titres en casse de phrase, jamais en capitales
espacées. Pas de mot isolé mis en couleur dans un titre.

## Composition

**EECC TV — accueil**
```
┌──────────────────────────────┐
│ [logo] EECC TV          ♥    │
├──────────────────────────────┤
│ ╭──────────────────────────╮ │  ← la vignette du direct, cerclée de rouge
│ │  image du culte          │ │     quand on est en direct
│ ╰──────────────────────────╯ │
│ ◯ En direct · Culte du dim.  │  (anneau + titre, aligné à gauche)
│ Pasteur …                    │
│                              │
│ Verset du jour (Literata)    │
│ « … » — Jean 3:16            │
│                              │
│ Replays  ─────────────────── │  listes simples à filets fins,
│  ▸ titre          45 min     │  pas une grille de cartes identiques
│  ▸ titre          38 min     │
└──────────────────────────────┘
```
Alignement à gauche partout ; centré seulement pour les écrans vides.

**EECC CAM** : la vidéo plein écran, rien d'autre au repos ; les réglages apparaissent
au toucher. L'état (attente / aperçu / antenne) est dit par l'anneau du cadre et un mot.

**EECC Studio** : la disposition en docks reste (l'opérateur la connaît). On allège :
une seule épaisseur de bordure, des en-têtes de docks en Bahnschrift condensé
en casse de phrase, et seuls Aperçu (vert) et Programme (rouge) portent de la couleur.

**Page de partage** : une seule colonne, le contenu partagé d'abord, puis un seul
bouton « Ouvrir dans EECC TV ». Fond uni (le dégradé radial disparaît).

## Principes

1. Un seul signe fort : l'anneau rouge du logo, réservé au direct.
2. Lisible par tous : contrastes AA minimum, cibles tactiles ≥ 48 px, police hyperlisible.
3. L'Écriture a sa propre voix : Literata et or, nulle part ailleurs.
4. Calme pendant le culte : aucune animation automatique, sauf l'apparition du badge
   « En direct » quand le culte commence.
5. Des mots simples : « Regarder le direct », « Donner », « Lire la suite » ;
   les erreurs disent quoi faire (« Pas de connexion. Réessayer »).

## Relecture du plan

- Première idée écartée : un bandeau dégradé bleu nuit avec un gros titre serif — c'est
  la page « église » générique. Remplacé par le cercle du logo, propre à l'EECC.
- Les capitales « EN DIRECT » / « HORS DIRECT » sont remplacées par « En direct »
  précédé de l'anneau : le signe porte l'urgence, pas les capitales.
- Les grilles de cartes arrondies identiques (médiathèque, replays) deviennent des
  listes à filets : moins de bruit, plus de titres visibles par écran.
- Le dégradé radial et le badge en dégradé de la page web sont supprimés (fonds unis,
  comme le reste de l'écosystème, qui revendique « 0 % dégradé »).

## Ordre de mise en œuvre

1. EECC TV (thème, accueil, direct, Bible, médiathèque, dons, profil)
2. EECC CAM
3. EECC Studio (thème XAML commun puis fenêtres)
4. Page de partage web

Rien n'est compilé sur le PC : chaque étape est vérifiée par GitHub Actions.
