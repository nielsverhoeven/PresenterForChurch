// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
using System.Runtime.InteropServices;

namespace Pfc.Interop.Ndi;

/// <summary>Description of one video frame to send. <see cref="Data"/> must stay valid until the next send call.</summary>
public readonly record struct NdiVideoFrame(
    int Width, int Height, uint FourCC, int FrameRateN, int FrameRateD,
    int LineStride, long Timecode, nint Data)
{
    /// <summary>NDIlib_send_timecode_synthesize.</summary>
    public const long TimecodeSynthesize = long.MaxValue;
}

/// <summary>
/// One NDI source. Created with <c>clock_video = false</c>: the caller paces (design B05).
/// Not thread-safe: use it from its own send thread only.
/// </summary>
public sealed unsafe class NdiSender : IDisposable
{
    private readonly NdiRuntime _runtime;
    private nint _instance;

    public string RequestedName { get; }

    internal NdiSender(NdiRuntime runtime, string name, string? groups)
    {
        _runtime = runtime;
        RequestedName = name;
        nint pName = Marshal.StringToCoTaskMemUTF8(name);
        nint pGroups = groups is null ? 0 : Marshal.StringToCoTaskMemUTF8(groups);
        try
        {
            var create = new NdiSendCreate { NdiName = pName, Groups = pGroups, ClockVideo = 0, ClockAudio = 0 };
            _instance = runtime.Fn.SendCreate(&create);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pName);
            if (pGroups != 0)
                Marshal.FreeCoTaskMem(pGroups);
        }
        if (_instance == 0)
            throw new InvalidOperationException($"NDIlib_send_create failed for '{name}'.");
    }

    /// <summary>The full source name as receivers see it, e.g. "MACHINE (PFC Stream)".</summary>
    public string? SourceName
    {
        get
        {
            NdiSource* s = _runtime.Fn.SendGetSourceName(_instance);
            return s == null ? null : Marshal.PtrToStringUTF8(s->NdiName);
        }
    }

    /// <summary>
    /// NDIlib_send_send_video_async_v2. Returns when the previous frame has been taken over by
    /// the runtime; from then on the previous buffer may be reused.
    /// </summary>
    public void SendAsync(in NdiVideoFrame f)
    {
        var frame = new NdiVideoFrameV2
        {
            XRes = f.Width,
            YRes = f.Height,
            FourCC = f.FourCC,
            FrameRateN = f.FrameRateN,
            FrameRateD = f.FrameRateD,
            PictureAspectRatio = 0f, // 0 = square pixels (xres/yres)
            FrameFormatType = NdiFrameFormat.Progressive,
            Timecode = f.Timecode,
            Data = f.Data,
            LineStrideInBytes = f.LineStride,
            Metadata = 0,
            Timestamp = 0,
        };
        _runtime.Fn.SendVideoAsyncV2(_instance, &frame);
    }

    /// <summary>Waits until the runtime no longer uses any buffer passed to <see cref="SendAsync"/>.</summary>
    public void Flush() => _runtime.Fn.SendVideoAsyncV2(_instance, null);

    /// <summary>Number of receivers connected now (timeout 0: does not wait).</summary>
    public int Connections() => _runtime.Fn.SendGetNoConnections(_instance, 0);

    public void Dispose()
    {
        if (_instance == 0)
            return;
        Flush();
        _runtime.Fn.SendDestroy(_instance);
        _instance = 0;
    }
}
