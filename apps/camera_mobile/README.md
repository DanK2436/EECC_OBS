# EECC Caméra

Téléphone Android relié à EECC Studio natif sur le réseau local.

## Parcours

1. Studio affiche un QR à usage unique (3 minutes) avec l'adresse privée détectée, le port 8089 et un jeton aléatoire.
2. **Scanner le QR Code EECC Studio**. L'application explique la demande d'autorisation caméra, puis demande de confirmer le Studio.
3. Après l'accusé `handshake_ack`, la vidéo part **en continu** sur `ws://adresse:8089/camera/control` :
   - **Vidéo H.264** (cas normal) : l'encodeur matériel du téléphone (MediaCodec, Android 6 ou plus) compresse le flux du capteur en 720p30 par défaut, 4 à 8 Mbit/s, une image clé par seconde, profil baseline (pas d'images B). Chaque message binaire porte un en-tête de 12 octets (`EV`, version 1, nature, horodatage en µs) suivi des unités NAL Annex-B. Les paramètres SPS/PPS sont replacés devant chaque image clé.
   - **Images JPEG** (repli) : une image par message, comme avant, si le téléphone n'a pas d'encodeur utilisable, si la régie est ancienne ou n'a pas ffmpeg, ou si l'encodeur échoue.

   Le téléphone annonce `video_codecs: ["h264", "jpeg"]` dans le `handshake` ; la régie répond `video_transport: "h264"` ou `"jpeg"` dans `handshake_ack`. Elle peut ensuite demander une image clé (`key_frame_request`) ou le retour au JPEG (`video_transport`). Le bandeau du bas indique « Vidéo H.264 » ou « Images JPEG ».
4. Le nom reçu (`Cam-1` … `Cam-15`) identifie ce téléphone dans la régie.
5. Une coupure réseau retente la session quelques fois. **Reconnecter** reprend la même place tant que les 45 secondes de grâce ne sont pas passées. Un refus (jeton expiré, déjà utilisé, 16e téléphone) est affiché et n'est pas retenté.

**Coller le code copié dans Studio** utilise le même JSON que le QR. Aucune adresse, aucun jeton et aucun mode démo ne sont proposés.

**Son** : le micro (AudioRecord, PCM 16 bits, 48 kHz, mono, blocs de 20 ms) part sur le même WebSocket, dans un paquet du même format que la vidéo (nature 4, horodatage pris sur la même horloge que les images ; contenu : fréquence sur 4 octets, nombre de voies sur 1 octet, puis les échantillons). Le téléphone annonce `audio_codecs: ["pcm_s16le"]` et n'envoie le son que si la régie répond `audio_transport: "pcm_s16le"` (une régie ancienne le prendrait pour une image). Le bouton **Micro / Coupé** ferme vraiment le micro. Un petit vumètre sous ce bouton montre le son envoyé ; le niveau part aussi dans la télémétrie. L'autorisation micro est demandée au premier usage si elle manque.

Le tally et la torche restent sur ce WebSocket.

Il n'y a pas de WebRTC : la vidéo reçue par Studio est uniquement le flux H.264 ou JPEG ci-dessus.

## Limites

Le même Wi-Fi ne suffit pas : pare-feu, isolation des clients, réseau invité ou VPN peuvent bloquer la liaison. Android autorise ici le HTTP clair vers le LAN (`usesCleartextTraffic`), parce que le protocole existant est `ws://`.

Le dossier `ios/` n'existe pas dans ce dépôt. Aucune application iOS n'est livrée par ce changement.

## Tests

`flutter test` vérifie le refus des jetons invalides, expirés ou de démonstration, la politique de reconnexion, le format des paquets vidéo et son (`video_packet_test.dart`, mêmes vecteurs d'octets que les tests de la régie), la cadence d'envoi et la négociation H.264/JPEG et du son avec une régie simulée (`h264_transport_test.dart`). Il ne filme pas un capteur, n'enregistre pas le micro, n'exécute pas l'encodeur MediaCodec et ne mesure pas 15 téléphones : cela demande un essai sur un vrai téléphone.
