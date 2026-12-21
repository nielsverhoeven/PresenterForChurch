// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Desktop.Hosting;

/// <summary>The three output views of the Live panel.</summary>
public enum PreviewProfile
{
    /// <summary>What the audience sees (opaque).</summary>
    Audience,

    /// <summary>The stream output; carries an alpha channel.</summary>
    Stream,

    /// <summary>The stage output (current text, next text, clock).</summary>
    Stage,
}

/// <summary>Describes a copied preview frame.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Stride">Bytes per row (at least <c>Width * 4</c>).</param>
/// <param name="FrameId">Monotonic id of the frame; the same id twice means the same picture.</param>
/// <param name="HasAlpha">True when the alpha channel is meaningful (the Stream view then shows a checkerboard behind it).</param>
public readonly record struct PreviewFrameInfo(int Width, int Height, int Stride, long FrameId, bool HasAlpha);

/// <summary>
/// Source of small preview pictures for the Live panel (the engine's preview ring in the integrated app).
/// Called from the UI thread at most 10 times per second per profile; implementations must be non-blocking and do no I/O.
/// </summary>
public interface IPreviewSource
{
    /// <summary>The size of the frames of <paramref name="profile"/>, or false when the profile has no frames (yet).</summary>
    bool TryGetSize(PreviewProfile profile, out int width, out int height);

    /// <summary>
    /// Copies the newest premultiplied BGRA frame of <paramref name="profile"/> into <paramref name="destination"/>
    /// when its id differs from <paramref name="afterFrameId"/>. Returns false (and leaves the buffer alone) when there is no
    /// newer frame, or when the destination is too small.
    /// </summary>
    bool TryCopyNewest(PreviewProfile profile, long afterFrameId, Span<byte> destination, out PreviewFrameInfo info);

    /// <summary>
    /// How long the engine has shown no sign of life on this profile (its ring heartbeat did not change). Above
    /// <see cref="StaleAfter"/> the Live panel dims the last picture and says "No signal" (a hung engine must not look healthy).
    /// Zero when the source has no such notion.
    /// </summary>
    TimeSpan HeartbeatAge(PreviewProfile profile) => TimeSpan.Zero;

    /// <summary>Heartbeat age above which the picture is no longer trusted.</summary>
    public static TimeSpan StaleAfter => TimeSpan.FromSeconds(2);
}
