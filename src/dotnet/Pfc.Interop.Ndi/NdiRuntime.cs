// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
using System.Runtime.InteropServices;

namespace Pfc.Interop.Ndi;

/// <summary>Thrown when the NDI runtime is not installed or cannot be used.</summary>
public sealed class NdiRuntimeMissingException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The NDI runtime, loaded dynamically. PfC does not ship the runtime: it uses the one
/// installed by the official NDI Tools/Runtime installer (design B05, boundary rule G-4:
/// only the gateway and the probe load it).
/// </summary>
public sealed unsafe class NdiRuntime : IDisposable
{
    internal NdiFunctions Fn { get; }
    private readonly nint _lib;
    private bool _disposed;

    public string LibraryPath { get; }
    public string Version { get; }

    private NdiRuntime(nint lib, string path)
    {
        _lib = lib;
        LibraryPath = path;
        Fn = NdiFunctions.Resolve(lib);
        if (Fn.IsSupportedCpu() == 0)
            throw new NdiRuntimeMissingException("This CPU is not supported by the NDI runtime (SSE4.2 required).");
        if (Fn.Initialize() == 0)
            throw new NdiRuntimeMissingException("NDIlib_initialize failed.");
        Version = Marshal.PtrToStringUTF8(Fn.Version()) ?? "unknown";
    }

    /// <summary>Candidate library paths, in search order, for the current OS.</summary>
    public static IReadOnlyList<string> CandidatePaths()
    {
        var list = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            string file = Environment.Is64BitProcess ? "Processing.NDI.Lib.x64.dll" : "Processing.NDI.Lib.x86.dll";
            foreach (var v in new[] { "NDI_RUNTIME_DIR_V6", "NDI_RUNTIME_DIR_V5" })
            {
                var dir = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(dir))
                    list.Add(System.IO.Path.Combine(dir, file));
            }
            list.Add(file);
        }
        else if (OperatingSystem.IsMacOS())
        {
            list.Add("/usr/local/lib/libndi.dylib");
            list.Add("libndi.dylib");
        }
        else
        {
            var dir = Environment.GetEnvironmentVariable("NDI_RUNTIME_DIR_V6");
            if (!string.IsNullOrEmpty(dir))
                list.Add(System.IO.Path.Combine(dir, "libndi.so.6"));
            list.Add("libndi.so.6");
            list.Add("libndi.so");
        }
        return list;
    }

    /// <summary>Loads and initialises the runtime. Call <see cref="NdiConfig.Apply"/> first if a config dir is used.</summary>
    public static NdiRuntime Load()
    {
        var tried = new List<string>();
        foreach (var path in CandidatePaths())
        {
            tried.Add(path);
            if (NativeLibrary.TryLoad(path, out nint lib))
            {
                try
                {
                    return new NdiRuntime(lib, path);
                }
                catch (EntryPointNotFoundException e)
                {
                    NativeLibrary.Free(lib);
                    throw new NdiRuntimeMissingException($"{path} is not a usable NDI runtime: {e.Message}", e);
                }
                catch
                {
                    NativeLibrary.Free(lib);
                    throw;
                }
            }
        }
        throw new NdiRuntimeMissingException(
            "NDI runtime not found. Install the NDI Tools or NDI Runtime (version 6) from https://ndi.video/tools/. Tried: "
            + string.Join(", ", tried));
    }

    public NdiSender CreateSender(string name, string? groups)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new NdiSender(this, name, groups);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Fn.Destroy();
        NativeLibrary.Free(_lib);
    }
}
