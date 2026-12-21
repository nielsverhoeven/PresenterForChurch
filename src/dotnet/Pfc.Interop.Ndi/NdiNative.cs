// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
using System.Runtime.InteropServices;

namespace Pfc.Interop.Ndi;

// Structures of the NDI SDK (Processing.NDI.structs.h, Processing.NDI.Send.h), written
// from the public SDK documentation. Field order and types must match the C layout;
// LayoutKind.Sequential reproduces the C padding on 64-bit platforms.

/// <summary>NDIlib_frame_format_type_e.</summary>
public enum NdiFrameFormat
{
    Interleaved = 0,
    Progressive = 1,
    Field0 = 2,
    Field1 = 3,
}

/// <summary>NDIlib_send_create_t.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NdiSendCreate
{
    public nint NdiName;   // const char* p_ndi_name (UTF-8)
    public nint Groups;    // const char* p_groups (UTF-8, may be null)
    public byte ClockVideo; // bool
    public byte ClockAudio; // bool
}

/// <summary>NDIlib_video_frame_v2_t.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NdiVideoFrameV2
{
    public int XRes;
    public int YRes;
    public uint FourCC;
    public int FrameRateN;
    public int FrameRateD;
    public float PictureAspectRatio;
    public NdiFrameFormat FrameFormatType;
    public long Timecode;          // 100 ns units; long.MaxValue = NDIlib_send_timecode_synthesize
    public nint Data;              // uint8_t* p_data
    public int LineStrideInBytes;  // union { line_stride_in_bytes; data_size_in_bytes }
    public nint Metadata;          // const char* p_metadata
    public long Timestamp;
}

/// <summary>NDIlib_source_t.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NdiSource
{
    public nint NdiName;
    public nint UrlAddress;
}

/// <summary>The NDI runtime's exported functions, resolved at run time (no import library).</summary>
internal sealed unsafe class NdiFunctions
{
    public required delegate* unmanaged[Cdecl]<byte> Initialize;
    public required delegate* unmanaged[Cdecl]<void> Destroy;
    public required delegate* unmanaged[Cdecl]<nint> Version;
    public required delegate* unmanaged[Cdecl]<byte> IsSupportedCpu;
    public required delegate* unmanaged[Cdecl]<NdiSendCreate*, nint> SendCreate;
    public required delegate* unmanaged[Cdecl]<nint, void> SendDestroy;
    public required delegate* unmanaged[Cdecl]<nint, NdiVideoFrameV2*, void> SendVideoAsyncV2;
    public required delegate* unmanaged[Cdecl]<nint, uint, int> SendGetNoConnections;
    public required delegate* unmanaged[Cdecl]<nint, NdiSource*> SendGetSourceName;

    public static NdiFunctions Resolve(nint lib)
    {
        nint Get(string name) => NativeLibrary.GetExport(lib, name);
        return new NdiFunctions
        {
            Initialize = (delegate* unmanaged[Cdecl]<byte>)Get("NDIlib_initialize"),
            Destroy = (delegate* unmanaged[Cdecl]<void>)Get("NDIlib_destroy"),
            Version = (delegate* unmanaged[Cdecl]<nint>)Get("NDIlib_version"),
            IsSupportedCpu = (delegate* unmanaged[Cdecl]<byte>)Get("NDIlib_is_supported_CPU"),
            SendCreate = (delegate* unmanaged[Cdecl]<NdiSendCreate*, nint>)Get("NDIlib_send_create"),
            SendDestroy = (delegate* unmanaged[Cdecl]<nint, void>)Get("NDIlib_send_destroy"),
            SendVideoAsyncV2 = (delegate* unmanaged[Cdecl]<nint, NdiVideoFrameV2*, void>)Get("NDIlib_send_send_video_async_v2"),
            SendGetNoConnections = (delegate* unmanaged[Cdecl]<nint, uint, int>)Get("NDIlib_send_get_no_connections"),
            SendGetSourceName = (delegate* unmanaged[Cdecl]<nint, NdiSource*>)Get("NDIlib_send_get_source_name"),
        };
    }
}
