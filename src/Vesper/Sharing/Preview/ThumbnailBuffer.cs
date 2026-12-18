using System.IO;
using System.Runtime.InteropServices;

namespace Vesper;

/// <summary>One reusable, top-down 32-bit DIB. Pixels are valid only until the next scale or disposal.</summary>
internal sealed class ThumbnailBuffer : IDisposable
{
    private nint bitmap;
    private nint original;
    public nint Context { get; private set; }
    public nint Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;

    public ThumbnailBuffer(nint display, int width, int height)
    {
        Width = width;
        Height = height;
        var header = new BitmapInfo
        {
            Size = Marshal.SizeOf<BitmapInfo>(),
            Width = width,
            Height = -height,
            Planes = 1,
            BitsPerPixel = 32
        };
        try
        {
            Context = CreateCompatibleDC(display);
            if (Context == 0) throw new IOException("Windows couldn’t prepare the preview.");
            bitmap = CreateDIBSection(Context, ref header, 0, out nint pixels, 0, 0);
            if (bitmap == 0 || pixels == 0) throw new IOException("Windows couldn’t allocate the preview image.");
            Pixels = pixels;
            original = SelectObject(Context, bitmap);
            if (original == 0) throw new IOException("Windows couldn’t select the preview image.");
            const int halftone = 4;
            SetStretchBltMode(Context, halftone);
            SetBrushOrgEx(Context, 0, 0, 0);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void ScaleFrom(nint source, int width, int height)
    {
        const uint sourceCopy = 0x00CC0020;
        if (!StretchBlt(Context, 0, 0, Width, Height, source, 0, 0, width, height, sourceCopy) || !GdiFlush())
            throw new IOException("Windows stopped supplying preview frames.");
    }

    public void Dispose()
    {
        if (original != 0) SelectObject(Context, original);
        if (bitmap != 0) DeleteObject(bitmap);
        if (Context != 0) DeleteDC(Context);
        original = bitmap = Context = 0;
    }

    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, BitsPerPixel;
    }

    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(nint dc, int x, int y, nint previous);
    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(nint destination, int x, int y, int width, int height, nint source,
        int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint operation);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
