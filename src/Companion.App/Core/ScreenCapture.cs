using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Companion.Core;

/// <summary>Готовый снимок экрана: JPEG для зрячей модели и размеры для журнала.</summary>
public sealed record ScreenShot(byte[] Jpeg, int Width, int Height, int SourceWidth, int SourceHeight);

/// <summary>
/// Снимок рабочего стола через GDI (BitBlt) и WPF-кодировщик JPEG - без внешних библиотек.
/// Захватывает весь виртуальный экран (все мониторы), уменьшает до разумной ширины
/// (зрячей модели не нужны 4K-пиксели) и сжимает в JPEG. В полноэкранном эксклюзивном
/// режиме Windows может не отдать картинку - тогда нужен оконный без рамки.
/// </summary>
public static class ScreenCapture
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const int SrcCopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height,
        IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    /// <summary>Снимает весь рабочий стол и возвращает JPEG, уменьшенный до <paramref name="maxWidth"/>.</summary>
    public static ScreenShot CaptureJpeg(int maxWidth = 1280, int jpegQuality = 75)
    {
        maxWidth = Compat.Clamp(maxWidth, 320, 4096);
        jpegQuality = Compat.Clamp(jpegQuality, 10, 100);

        var left = GetSystemMetrics(SmXVirtualScreen);
        var top = GetSystemMetrics(SmYVirtualScreen);
        var width = GetSystemMetrics(SmCxVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Не удалось определить размер экрана.");

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            throw new InvalidOperationException("Не удалось получить доступ к экрану.");

        IntPtr memDc = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memDc == IntPtr.Zero || bitmap == IntPtr.Zero)
                throw new InvalidOperationException("Не удалось выделить буфер для снимка экрана.");

            old = SelectObject(memDc, bitmap);
            if (!BitBlt(memDc, 0, 0, width, height, screenDc, left, top, SrcCopy | CaptureBlt))
                throw new InvalidOperationException("Windows не отдала изображение экрана (если игра идёт в полноэкранном режиме - переключи её в оконный без рамки).");

            SelectObject(memDc, old);
            old = IntPtr.Zero;

            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();

            BitmapSource frame = source;
            var outWidth = width;
            var outHeight = height;
            if (width > maxWidth)
            {
                var scale = (double)maxWidth / width;
                outWidth = maxWidth;
                outHeight = Math.Max(1, (int)Math.Round(height * scale));
                var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
                scaled.Freeze();
                frame = scaled;
            }

            var encoder = new JpegBitmapEncoder { QualityLevel = jpegQuality };
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return new ScreenShot(stream.ToArray(), outWidth, outHeight, width, height);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memDc, old);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
