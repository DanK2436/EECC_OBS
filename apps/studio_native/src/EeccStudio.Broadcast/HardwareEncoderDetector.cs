using System;
using System.Diagnostics;

namespace EeccStudio.Broadcast
{
    public enum GpuEncoderType
    {
        NvidiaNvenc,
        IntelQuickSync,
        AmdAmf,
        SoftwareCpu
    }

    public sealed class GpuEncoderCapabilities
    {
        public GpuEncoderType PreferredEncoder { get; set; } = GpuEncoderType.SoftwareCpu;
        public string H264EncoderName { get; set; } = "libx264";
        public string HevcEncoderName { get; set; } = "libx265";
        public bool HasHardwareAcceleration => PreferredEncoder != GpuEncoderType.SoftwareCpu;
        public string Description { get; set; } = "CPU Logiciel (libx264)";
    }

    /// <summary>
    /// Choisit l'encodeur vidéo en l'essayant réellement avec ffmpeg (NVIDIA NVENC, Intel
    /// QuickSync, AMD AMF), pour soulager le processeur. La présence d'un pilote ne suffit pas :
    /// Intel n'était jamais détecté et tout était encodé par le processeur.
    /// </summary>
    public static class HardwareEncoderDetector
    {
        private static readonly object Gate = new();
        private static GpuEncoderCapabilities? _cachedCapabilities;

        /// <summary>Format d'image à donner à l'encodeur.</summary>
        public static string PixelFormat(string encoder) =>
            encoder.Contains("qsv", StringComparison.OrdinalIgnoreCase) ? "nv12" : "yuv420p";

        public static GpuEncoderCapabilities Detect(string? ffmpegPath = null)
        {
            lock (Gate)
            {
                if (_cachedCapabilities != null)
                    return _cachedCapabilities;

                var ffmpeg = ffmpegPath ?? FfmpegLocator.Find();
                // Sans ffmpeg, rien n'est mémorisé : il pourra être installé ensuite.
                if (ffmpeg == null)
                    return new GpuEncoderCapabilities();

                return _cachedCapabilities = Select(encoder => Works(ffmpeg, encoder));
            }
        }

        /// <summary>Premier encodeur matériel qui fonctionne, sinon le processeur (libx264).</summary>
        public static GpuEncoderCapabilities Select(Func<string, bool> works)
        {
            if (works("h264_nvenc"))
                return Hardware(GpuEncoderType.NvidiaNvenc, "h264_nvenc", "hevc_nvenc", "NVIDIA NVENC (carte graphique)");
            if (works("h264_qsv"))
                return Hardware(GpuEncoderType.IntelQuickSync, "h264_qsv", "hevc_qsv", "Intel QuickSync (puce graphique Intel)");
            if (works("h264_amf"))
                return Hardware(GpuEncoderType.AmdAmf, "h264_amf", "hevc_amf", "AMD AMF (carte graphique)");
            return new GpuEncoderCapabilities();
        }

        private static GpuEncoderCapabilities Hardware(GpuEncoderType type, string h264, string hevc, string description) =>
            new() { PreferredEncoder = type, H264EncoderName = h264, HevcEncoderName = hevc, Description = description };

        /// <summary>Encode quelques images d'essai : réussi seulement si le matériel répond vraiment.</summary>
        private static bool Works(string ffmpeg, string encoder)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = "-hide_banner -loglevel quiet -f lavfi -i color=c=black:s=1280x720:r=30 " +
                                $"-frames:v 5 -pix_fmt {PixelFormat(encoder)} -c:v {encoder} -b:v 2000k -f null -",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                if (process == null)
                    return false;
                if (!process.WaitForExit(10000))
                {
                    process.Kill(entireProcessTree: true);
                    return false;
                }
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
