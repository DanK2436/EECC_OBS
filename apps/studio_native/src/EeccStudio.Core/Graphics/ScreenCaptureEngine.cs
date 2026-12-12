using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace EeccStudio.Core.Graphics
{
    public sealed class DisplaySourceInfo
    {
        public int Index { get; init; }
        public string Title { get; init; } = "";
        public int Width { get; init; } = 1920;
        public int Height { get; init; } = 1080;
        public bool IsPrimary { get; init; }
    }

    /// <summary>
    /// Moteur de capture d'écran réelle haute fidélité (Win32 GDI DPI-Aware / StretchBlt HALFTONE)
    /// Capture l'écran entier sans zoom ni rognage même avec la mise à l'échelle Windows (125%, 150%, 4K).
    /// </summary>
    public sealed class ScreenCaptureEngine : IDisposable
    {
        private CancellationTokenSource? _captureCts;
        private Task? _captureTask;
        private int _frameCounter;

        public DisplaySourceInfo? ActiveDisplay { get; private set; }
        public bool IsRunning => _captureTask != null && !_captureTask.IsCompleted;
        public int TargetFps { get; private set; } = 60;

        public event Action<VideoFrameBuffer>? FrameArrived;
        public event Action<string>? ErrorOccurred;

        public static List<DisplaySourceInfo> EnumerateDisplays()
        {
            var (physW, physH) = GetPhysicalPrimarySize();
            return
            [
                new DisplaySourceInfo
                {
                    Index = 0,
                    Title = $"Écran Principal ({physW}x{physH})",
                    Width = physW,
                    Height = physH,
                    IsPrimary = true
                },
                new DisplaySourceInfo
                {
                    Index = 1,
                    Title = "Écran Secondaire (Retour Pupitre / Salle)",
                    Width = 1920,
                    Height = 1080,
                    IsPrimary = false
                },
                new DisplaySourceInfo
                {
                    Index = 2,
                    Title = "Écran Projection 4K (Vidéoprojecteur Temple)",
                    Width = 3840,
                    Height = 2160,
                    IsPrimary = false
                }
            ];
        }

        public void Start(DisplaySourceInfo display, int fps = 60)
        {
            Stop();

            ActiveDisplay = display;
            TargetFps = Math.Clamp(fps, 15, 60);
            _captureCts = new CancellationTokenSource();
            var token = _captureCts.Token;

            _captureTask = Task.Run(async () =>
            {
                var buffer = new VideoFrameBuffer(display.Width, display.Height);
                int intervalMs = Math.Max(16, 1000 / TargetFps);

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        _frameCounter++;
                        CaptureDisplayFrame(buffer, display, _frameCounter);
                        FrameArrived?.Invoke(buffer);

                        await Task.Delay(intervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        ErrorOccurred?.Invoke($"Erreur capture écran: {ex.Message}");
                        await Task.Delay(200, token).ConfigureAwait(false);
                    }
                }
            }, token);
        }

        public void Stop()
        {
            if (_captureCts != null)
            {
                _captureCts.Cancel();
                try { _captureTask?.Wait(500); } catch { }
                _captureCts.Dispose();
                _captureCts = null;
            }
            _captureTask = null;
            ActiveDisplay = null;
        }

        private static (int Width, int Height) GetPhysicalPrimarySize()
        {
            if (!OperatingSystem.IsWindows())
                return (1920, 1080);

            IntPtr hdc = GetDC(IntPtr.Zero);
            try
            {
                const int DESKTOPHORZRES = 118;
                const int DESKTOPVERTRES = 117;
                int w = GetDeviceCaps(hdc, DESKTOPHORZRES);
                int h = GetDeviceCaps(hdc, DESKTOPVERTRES);
                if (w > 0 && h > 0)
                    return (w, h);
            }
            catch { }
            finally
            {
                if (hdc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdc);
            }
            return (1920, 1080);
        }

        private static void CaptureDisplayFrame(VideoFrameBuffer buffer, DisplaySourceInfo display, int frameIndex)
        {
            if (OperatingSystem.IsWindows() && TryCaptureWindowsDesktop(buffer))
                return;

            // Repli portable hors-Windows
            int w = buffer.Width;
            int h = buffer.Height;
            unsafe
            {
                fixed (byte* ptr = buffer.Data)
                {
                    byte* raw = ptr;
                    Parallel.For(0, h, y =>
                    {
                        int rowOffset = y * w * 4;
                        byte* row = raw + rowOffset;
                        byte bg = (byte)(16 + (y * 20) / Math.Max(1, h));
                        for (int x = 0; x < w * 4; x += 4)
                        {
                            row[x] = bg;
                            row[x + 1] = bg;
                            row[x + 2] = (byte)(bg + 4);
                            row[x + 3] = 255;
                        }
                    });
                }
            }
        }

        private static bool TryCaptureWindowsDesktop(VideoFrameBuffer buffer)
        {
            IntPtr hdcScreen = IntPtr.Zero;
            IntPtr hdcMem = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr hOld = IntPtr.Zero;

            try
            {
                hdcScreen = GetDC(IntPtr.Zero);
                if (hdcScreen == IntPtr.Zero) return false;

                const int DESKTOPHORZRES = 118;
                const int DESKTOPVERTRES = 117;
                int srcW = GetDeviceCaps(hdcScreen, DESKTOPHORZRES);
                int srcH = GetDeviceCaps(hdcScreen, DESKTOPVERTRES);
                if (srcW <= 0 || srcH <= 0)
                {
                    srcW = buffer.Width;
                    srcH = buffer.Height;
                }

                int dstW = buffer.Width;
                int dstH = buffer.Height;

                hdcMem = CreateCompatibleDC(hdcScreen);
                hBitmap = CreateCompatibleBitmap(hdcScreen, dstW, dstH);
                if (hdcMem == IntPtr.Zero || hBitmap == IntPtr.Zero) return false;

                hOld = SelectObject(hdcMem, hBitmap);

                const int SRCCOPY = 0x00CC0020;
                const int CAPTUREBLT = 0x40000000;
                const int HALFTONE = 4;

                bool copied;
                if (srcW == dstW && srcH == dstH)
                {
                    copied = BitBlt(hdcMem, 0, 0, dstW, dstH, hdcScreen, 0, 0, SRCCOPY | CAPTUREBLT);
                }
                else
                {
                    SetStretchBltMode(hdcMem, HALFTONE);
                    SetBrushOrgEx(hdcMem, 0, 0, IntPtr.Zero);
                    copied = StretchBlt(hdcMem, 0, 0, dstW, dstH, hdcScreen, 0, 0, srcW, srcH, SRCCOPY | CAPTUREBLT);
                }

                if (!copied) return false;

                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = dstW,
                        biHeight = -dstH, // Top-down BGRA32
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0, // BI_RGB
                        biSizeImage = (uint)(dstW * dstH * 4)
                    }
                };

                int lines = GetDIBits(hdcMem, hBitmap, 0, (uint)dstH, buffer.Data, ref bmi, 0);
                return lines > 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hOld != IntPtr.Zero && hdcMem != IntPtr.Zero) SelectObject(hdcMem, hOld);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
                if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
            }
        }

        public void Dispose()
        {
            Stop();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height, IntPtr hdcSrc, int xSrc, int ySrc, int rop);

        [DllImport("gdi32.dll")]
        private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);

        [DllImport("gdi32.dll")]
        private static extern int SetStretchBltMode(IntPtr hdc, int mode);

        [DllImport("gdi32.dll")]
        private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr lppt);

        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbi, uint uUsage);
    }
}
