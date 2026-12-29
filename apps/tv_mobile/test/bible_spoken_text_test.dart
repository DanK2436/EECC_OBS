import 'package:flutter_test/flutter_test.dart';
import 'package:eecc_tv/src/services/bible_audio_service.dart';

void main() {
  test('La voix du téléphone ne lit ni les références ni les crochets', () {
    expect(
      BibleAudioService.spokenText("(7:26) L'Éternel dit à Moïse: Va vers Pharaon."),
      "L'Éternel dit à Moïse: Va vers Pharaon.",
    );
    expect(
      BibleAudioService.spokenText('(63:19b) Oh! si tu déchirais les cieux'),
      'Oh! si tu déchirais les cieux',
    );
    expect(
      BibleAudioService.spokenText('et dit: (5:21 Lorsque quelqu\'un péchera'),
      'et dit: Lorsque quelqu\'un péchera',
    );
    expect(
      BibleAudioService.spokenText('il frappa [cinquante mille] soixante-dix hommes'),
      'il frappa cinquante mille soixante-dix hommes',
    );
  });
}
