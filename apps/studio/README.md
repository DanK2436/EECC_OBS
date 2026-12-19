# EECC Studio — maquette d'interface (Electron)

> **Ce n'est pas la régie livrée.** La régie installée sur les PC de l'église est **`apps/studio_native`** (.NET / WPF) : c'est elle que la CI compile en installateur et publie dans les Releases. Ce dossier contient une maquette d'interface en React + Electron, compilée et testée par la CI mais jamais distribuée.

## Ce que cette maquette fait réellement
- Disposition de la régie : scènes, sources, aperçu / programme, mixeur, barre d'état.
- Envoi de fichiers vers Supabase Storage (`src/lib/storage.ts`).
- Charte graphique : console anthracite, aperçu vert, programme rouge.

## Ce qu'elle ne fait pas
- Elle n'écoute pas le réseau local : aucun téléphone EECC Caméra ne peut s'y connecter (l'appairage QR est dans `apps/studio_native`).
- Elle ne diffuse rien : il n'y a pas de sortie RTMP vers YouTube, Facebook ou TikTok.
- Le mixeur n'applique aucun traitement audio réel (pas de Web Audio).
- Les fenêtres **Postproduction** et **Retrait de trésorerie** sont simulées (minuteries) : elles n'appellent ni les fonctions Supabase, ni Brevo, ni Maishapay.

## Commandes
- `npm run dev` : interface dans le navigateur (Vite).
- `npm test` : tests Vitest.
- `npm run build` : compilation TypeScript + Vite.
