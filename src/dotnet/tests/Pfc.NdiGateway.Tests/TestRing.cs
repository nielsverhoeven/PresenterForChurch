// SPDX-License-Identifier: GPL-3.0-only
using System.Buffers.Binary;

namespace Pfc.NdiGateway.Tests;

/// <summary>
/// Minimal engine-side writer, written independently from the Rust one, straight from
/// schema/shm/v1.md. Not thread-safe; tests drive it step by step.
/// </summary>
internal sealed class TestRing : IDisposable
{
    public string Path { get; }
    public int Width { get; }
    public int Height { get; }
    public bool Alpha { get; }
    public long FrameBytes { get; }
    public long SlotStride { get; }
    private ulong _seq;

    public TestRing(int width = 64, int height = 16, bool alpha = true, int fpsNum = 60, int fpsDen = 1, int slots = 3)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"pfc-gw-test-{Guid.NewGuid():N}.ring");
        Width = width;
        Height = height;
        Alpha = alpha;
        FrameBytes = (long)width * height * (alpha ? 3 : 2);
        SlotStride = (FrameBytes + 4095) / 4096 * 4096;
        var buf = new byte[4096 + SlotStride * slots];
        var h = buf.AsSpan();
        "PFCSHM01"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(h[12..], 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(h[20..], (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], alpha ? 0x4156_5955u : 0x5956_5955u);
        BinaryPrimitives.WriteUInt32LittleEndian(h[28..], (uint)fpsNum);
        BinaryPrimitives.WriteUInt32LittleEndian(h[32..], (uint)fpsDen);
        BinaryPrimitives.WriteUInt32LittleEndian(h[36..], (uint)slots);
        BinaryPrimitives.WriteUInt64LittleEndian(h[40..], (ulong)SlotStride);
        BinaryPrimitives.WriteUInt64LittleEndian(h[48..], (ulong)FrameBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(h[56..], (uint)(width * 2));
        BinaryPrimitives.WriteUInt32LittleEndian(h[60..], alpha ? 1u : 0u);
        BinaryPrimitives.WriteUInt64LittleEndian(h[192..], ulong.MaxValue); // no reader slots
        File.WriteAllBytes(Path, buf);
    }

    private void WriteAt(long offset, ReadOnlySpan<byte> data)
    {
        using var fs = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        fs.Position = offset;
        fs.Write(data);
    }

    private void WriteU64(long offset, ulong v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(b, v);
        WriteAt(offset, b);
    }

    // File.ReadAllBytes would ask for exclusive write access, which Windows refuses while the ring is mapped.
    public byte[] ReadAll()
    {
        using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[fs.Length];
        fs.ReadExactly(buf);
        return buf;
    }

    public ulong ReaderSlots => BinaryPrimitives.ReadUInt64LittleEndian(ReadAll().AsSpan(192));
    public uint Receivers => BinaryPrimitives.ReadUInt32LittleEndian(ReadAll().AsSpan(200));

    /// <summary>Fills slot <paramref name="slot"/> with <paramref name="fill"/> and publishes it.</summary>
    public ulong Publish(int slot, byte fill, long timecode, ulong gridIndex, long publishTime = 0, ulong? seq = null)
    {
        _seq = seq ?? _seq + 1;
        var payload = new byte[FrameBytes];
        Array.Fill(payload, fill);
        WriteAt(4096 + slot * SlotStride, payload);
        long d = 1024 + slot * 64;
        WriteU64(d + 0, _seq);
        WriteU64(d + 8, (ulong)timecode);
        WriteU64(d + 16, (ulong)publishTime);
        WriteU64(d + 24, gridIndex);
        WriteU64(128, (_seq << 8) | (uint)slot);
        return _seq;
    }

    public void Dispose()
    {
        try
        {
            File.Delete(Path);
        }
        catch (IOException)
        {
        }
    }
}

internal sealed class FakeClock(long start) : IGatewayClock
{
    public long Time { get; set; } = start;
    public long Now() => Time;
    public void Wait(long ticks) => Time += 10_000; // 1 ms
}

internal sealed unsafe class RecordingSink : IFrameSink
{
    public readonly List<(long Timecode, byte FirstByte, nint Data, int Width, uint FourCC, int Stride)> Sent = [];
    public int Receivers { get; set; } = 2;
    public int Flushes { get; private set; }

    public void Send(in Pfc.Interop.Ndi.NdiVideoFrame f) =>
        Sent.Add((f.Timecode, *(byte*)f.Data, f.Data, f.Width, f.FourCC, f.LineStride));

    public void Flush() => Flushes++;
    public int Connections() => Receivers;
    public string? SourceName => "TEST (PFC Stream)";
    public void Dispose() { }
}
