// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using QRCoder;

namespace Pfc.Desktop.Services;

/// <summary>Renders a QR code (QRCoder, MIT) into an Avalonia bitmap.</summary>
public static class QrImage
{
    /// <summary>Creates a black-on-white bitmap with a four-module quiet zone.</summary>
    public static WriteableBitmap Create(string payload, int moduleSize = 8)
    {
        ArgumentNullException.ThrowIfNull(payload);
        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;
        int modules = matrix.Count;
        const int quiet = 4;
        int size = (modules + (2 * quiet)) * moduleSize;
        var bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using ILockedFramebuffer fb = bitmap.Lock();
        byte[] row = new byte[size * 4];
        for (int y = 0; y < size; y++)
        {
            int my = (y / moduleSize) - quiet;
            for (int x = 0; x < size; x++)
            {
                int mx = (x / moduleSize) - quiet;
                bool dark = my >= 0 && my < modules && mx >= 0 && mx < modules && matrix[my][mx];
                byte v = dark ? (byte)0 : (byte)255;
                int o = x * 4;
                row[o] = v;
                row[o + 1] = v;
                row[o + 2] = v;
                row[o + 3] = 255;
            }

            System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + (y * fb.RowBytes), row.Length);
        }

        return bitmap;
    }
}
