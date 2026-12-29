-- ==============================================================================
-- EECC — Chapitres audio de la Bible en M4A
-- Les chapitres passent du WAV au M4A (AAC 64 kbit/s) : environ six fois plus
-- légers, soit 2 à 2,5 Go pour la Bible entière.
-- Chemin des fichiers : <voice_id>/<book_key>/<chapitre>.m4a
-- Le WAV reste accepté pour les fichiers déjà envoyés.
-- ==============================================================================

UPDATE storage.buckets
SET allowed_mime_types = ARRAY['audio/mp4', 'audio/x-m4a', 'audio/wav', 'audio/x-wav', 'audio/wave']
WHERE id = 'bible-audio';
