// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Hosting;
using SkiaSharp;

namespace Pfc.Desktop.Ai;

/// <summary>The picture of an output as PNG, so that an AI tool can look at the result of what it prepared.</summary>
internal static class AiPicture
{
    /// <summary>The newest preview frame as PNG, or null when the output has no picture.</summary>
    public static byte[]? Png(IPreviewSource source, PreviewProfile profile)
    {
        if (!source.TryGetSize(profile, out int width, out int height) || width <= 0 || height <= 0)
        {
            return null;
        }

        // Rows can be padded: room for that, and the real stride comes back with the frame.
        byte[] pixels = new byte[(width + 64) * 4 * height];
        if (!source.TryCopyNewest(profile, -1, pixels, out PreviewFrameInfo frame))
        {
            return null;
        }

        using var bitmap = new SKBitmap(new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        // The stream output is see-through: white text on "nothing" would be invisible.
        canvas.Clear(frame.HasAlpha ? new SKColor(0x60, 0x60, 0x60) : SKColors.Black);
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, frame.HasAlpha ? SKAlphaType.Premul : SKAlphaType.Opaque);
        using SKImage image = SKImage.FromPixelCopy(info, pixels, frame.Stride);
        canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        canvas.Flush();
        using SKImage result = SKImage.FromBitmap(bitmap);
        using SKData png = result.Encode(SKEncodedImageFormat.Png, 90);
        return png.ToArray();
    }
}
