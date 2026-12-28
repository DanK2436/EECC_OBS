using System;
using EeccStudio.Broadcast;
using Xunit;

namespace EeccStudio.Core.Tests
{
    public sealed class HardwareEncoderDetectorTests
    {
        [Theory]
        [InlineData("h264_nvenc,h264_qsv,h264_amf", "h264_nvenc")]
        [InlineData("h264_qsv", "h264_qsv")]          // PC Intel : n'était jamais détecté
        [InlineData("h264_amf", "h264_amf")]
        [InlineData("", "libx264")]                    // aucun matériel : processeur
        public void Select_TakesTheFirstEncoderThatReallyWorks(string working, string expected)
        {
            var available = working.Split(',');
            var caps = HardwareEncoderDetector.Select(encoder => Array.IndexOf(available, encoder) >= 0);

            Assert.Equal(expected, caps.H264EncoderName);
            Assert.Equal(expected != "libx264", caps.HasHardwareAcceleration);
        }

        [Fact]
        public void Detect_ReturnsValidCapabilities()
        {
            var caps = HardwareEncoderDetector.Detect();

            Assert.NotNull(caps);
            Assert.False(string.IsNullOrWhiteSpace(caps.H264EncoderName));
            Assert.False(string.IsNullOrWhiteSpace(caps.HevcEncoderName));
            Assert.False(string.IsNullOrWhiteSpace(caps.Description));

            // Si hardware détecté, l'encodeur ne doit pas être null
            if (caps.HasHardwareAcceleration)
            {
                Assert.NotEqual(GpuEncoderType.SoftwareCpu, caps.PreferredEncoder);
            }
            else
            {
                Assert.Equal("libx264", caps.H264EncoderName);
                Assert.Equal("libx265", caps.HevcEncoderName);
            }
        }
    }
}
