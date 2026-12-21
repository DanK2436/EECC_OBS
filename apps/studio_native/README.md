# EECC Studio natif — téléphones sur le réseau local

La régie Windows qui parle à EECC Caméra est `apps/studio_native`. Transport : WebSocket sur le port **8089**, chemin `/camera/control`, vidéo binaire, télémétrie, tally et commandes texte. L'interface Electron de `apps/studio` n'écoute pas le réseau.

### Vidéo des téléphones

- Un téléphone récent annonce `video_codecs: ["h264", "jpeg"]`. Si ffmpeg est présent (livré par l'installateur), la régie répond `video_transport: "h264"` et le téléphone envoie un flux H.264 continu : en-tête de 12 octets (`EV`, version, nature, horodatage) puis unités NAL Annex-B (`CameraVideoPacket`).
- Pour chaque téléphone en H.264, un processus ffmpeg (`-fflags nobuffer -flags low_delay -probesize 32 -analyzeduration 0 -f h264 -i pipe:0`) rend des images JPEG (`-f image2pipe -c:v mjpeg -q:v 3`), réinjectées là où arrivaient les JPEG : aperçu, programme, flux MJPEG local et relais EECC TV ne changent pas.
- Rien n'entre dans ffmpeg avant une image clé avec ses paramètres ; en cas de retard (plus de 0,7 s), les images intermédiaires sont sautées jusqu'à l'image clé suivante et la régie en demande une (`key_frame_request`).
- Si ffmpeg manque ou échoue plusieurs fois, la régie demande au téléphone de repasser en JPEG (`video_transport: "jpeg"`). Un ancien téléphone, ou un message qui commence par `FF D8`, reste traité comme une image JPEG.

## Appairer un téléphone

1. Lancer EECC Studio. Le serveur doit indiquer qu'il écoute. S'il ne peut pas ouvrir le port, le message le dit.
2. Ouvrir **Connecter un téléphone**.
3. Choisir l'adresse IPv4 privée réellement détectée. S'il n'y en a aucune, aucun QR n'est affiché et aucune adresse n'est inventée.
4. Sur le téléphone, ouvrir EECC Caméra, scanner le QR et confirmer **Se connecter à EECC Studio**.
5. Le téléphone envoie sa vidéo seulement après `handshake_ack`. Dans Studio, choisir cette source : l'aperçu montre les images reçues (décodées du H.264 ou JPEG). **Couper** les place à l'antenne.
6. Chaque QR est à usage unique et expire au bout de **3 minutes**. **Renouveler** ou **Annuler** révoque le code encore inutilisé. Après un téléphone accepté, un nouveau QR s'affiche pour le suivant.
7. Un téléphone coupé par le réseau peut reprendre sa place pendant **45 secondes** avec l'identifiant de session reçu à l'appairage. Quitter l'écran caméra libère la place. Ce n'est pas un secret permanent : il n'est pas dans le QR.

Jusqu'à **15 téléphones** en même temps. Le 16e reçoit un refus explicite. Les caméras physiques ajoutées dans les scènes ne prennent pas ces places.

La batterie, le tally et la commande `toggle_torch` passent dans le même WebSocket.

**Son des téléphones** : un téléphone qui annonce `audio_codecs: ["pcm_s16le"]` reçoit `audio_transport: "pcm_s16le"` et envoie son micro (48 kHz mono, blocs de 20 ms). La régie le convertit au format du bus (44,1 kHz stéréo) et le verse dans la piste **Audio Caméra Mobile N** du mélangeur (`CameraAudioRouter`) : chaîne DSP, vumètre, enregistrement multipiste et bus programme (direct EECC TV, enregistrement, plateformes). La tranche d'un 2e, 3e… téléphone apparaît à son premier son. Le retard de ces pistes est plafonné à 250 ms pour rester calé sur l'image ; le réglage de retard (lipsync) de la piste permet d'affiner. Tous les téléphones reliés sont mélangés : baisser les tranches inutiles.

## Ce que « le même Wi-Fi » ne garantit pas

- Le pare-feu Windows peut bloquer le port 8089 en entrée.
- Un réseau invité ou une isolation des clients empêche le téléphone de joindre le PC.
- Un VPN sur le téléphone ou le PC sort du réseau local.
- Seules les adresses IPv4 privées (10/8, 172.16/12, 192.168/16) sont proposées.
- La vidéo circule en `ws://` clair sur le LAN. Le jeton limite qui peut s'appairer ; il ne chiffre pas les images.
- Le projet iOS n'est pas dans ce dépôt (pas de dossier `ios/`). Le code Flutter est partagé, mais aucun projet Xcode n'est généré ici.

## Tests

`dotnet test apps/studio_native/tests/EeccStudio.Core.Tests/EeccStudio.Core.Tests.csproj`

Les clients sont des WebSocket synthétiques, marqués `SYNTHETIC_TEST_CLIENT`. Ils ne mesurent pas 15 flux réels et ne remplacent pas un téléphone.
