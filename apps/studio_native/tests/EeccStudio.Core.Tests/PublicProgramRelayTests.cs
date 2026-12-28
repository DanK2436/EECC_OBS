using EeccStudio.Broadcast;
using Xunit;

namespace EeccStudio.Core.Tests
{
    public class PublicProgramRelayTests
    {
        [Fact]
        public void Arguments_UseWallClockFixedRateAndBoundedBitrate()
        {
            var args = PublicProgramRelay.BuildArguments(8089, "libx264", "C:\\tmp\\eecc-live", "1219101500", 1080, 4500);
            Assert.Contains("-use_wallclock_as_timestamps 1", args);
            Assert.Contains("fps=30", args);
            Assert.Contains("scale=1920:1080", args);
            // Remplissage sans bandes noires : agrandi puis recadré, jamais complété par « pad ».
            Assert.Contains("force_original_aspect_ratio=increase", args);
            Assert.Contains("crop=1920:1080", args);
            Assert.DoesNotContain("pad=", args);
            Assert.Contains("-b:v 4500k -maxrate 4500k -bufsize 9000k", args);
            Assert.Contains("-g 60", args);
            Assert.Contains("expr:gte(t,n_forced*2)", args);
            Assert.Contains("seg_1219101500_%05d.ts", args);
            Assert.DoesNotContain("append_list", args);
            // Refusée sur une entrée par les versions récentes de ffmpeg : le relais ne démarrait pas.
            Assert.DoesNotContain("thread_queue_size", args);
        }

        [Theory]
        [InlineData("h264_nvenc", "-rc cbr")]
        [InlineData("h264_qsv", "format=nv12")]
        [InlineData("h264_amf", "-usage lowlatency")]
        public void Arguments_FitHardwareEncoders(string encoder, string expected)
        {
            var args = PublicProgramRelay.BuildArguments(8089, encoder, "dir", "s", 720, 2500);
            Assert.Contains(expected, args);
            Assert.Contains("scale=1280:720", args);
        }

        [Fact]
        public void ParseSegments_ReadsOnlyMediaLines()
        {
            const string playlist = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:2\n#EXTINF:2.000000,\nseg_a_00001.ts\n#EXTINF:2.000000,\r\nseg_a_00002.ts\r\n";
            Assert.Equal(new[] { "seg_a_00001.ts", "seg_a_00002.ts" }, PublicProgramRelay.ParseSegments(playlist).ToArray());
        }
    }
}
