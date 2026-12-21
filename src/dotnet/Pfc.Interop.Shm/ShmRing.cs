// SPDX-License-Identifier: GPL-3.0-only
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;

namespace Pfc.Interop.Shm;

/// <summary>Geometry of a ring, read from its header (schema/shm/v1.md §1).</summary>
public readonly record struct RingLayout(
    int Width, int Height, uint FourCC, int FpsNum, int FpsDen, int SlotCount,
    long SlotStride, long FrameBytes, int LineStride, bool StraightAlpha)
{
    public const uint FourCCUyvy = 0x5956_5955; // 'U','Y','V','Y'
    public const uint FourCCUyva = 0x4156_5955; // 'U','Y','V','A'
    public const uint FourCCBgra = 0x4152_4742; // 'B','G','R','A' (operator preview ring only)
    public bool HasAlpha => FourCC == FourCCUyva;

    /// <summary>True for the preview ring format (BGRA8, straight alpha); <c>Pfc.NdiGateway</c> never opens such a ring.</summary>
    public bool IsBgra => FourCC == FourCCBgra;
}

/// <summary>Descriptor of a published frame.</summary>
public readonly record struct FrameInfo(ulong Seq, long Timecode, long PublishTime, ulong GridIndex);

/// <summary>A frame the reader has claimed; <see cref="Data"/> points into shared memory.</summary>
public readonly record struct ClaimedFrame(int Slot, FrameInfo Info, nint Data);

/// <summary>
/// Gateway side of the ring: single reader, lock-free, per schema/shm/v1.md §2. All
/// protocol words are accessed with full-fence atomics (sequential consistency), matching
/// <c>SeqCst</c> on the engine side.
/// </summary>
public sealed unsafe class ShmRing : IDisposable
{
    public const uint NoSlot = uint.MaxValue;
    public const int HeaderSize = 4096;
    private static ReadOnlySpan<byte> Magic => "PFCSHM01"u8;

    private static class Off
    {
        public const int Version = 8, HeaderSize = 12, Width = 16, Height = 20, FourCC = 24;
        public const int FpsNum = 28, FpsDen = 32, SlotCount = 36, SlotStride = 40, FrameBytes = 48;
        public const int LineStride = 56, AlphaMode = 60, Latest = 128, EngineHeartbeat = 136;
        public const int RingFullSkips = 144, ReaderSlots = 192, Receivers = 200, GatewayHeartbeat = 208;
        public const int SlotDesc = 1024, SlotDescSize = 64;
        public const int DescSeq = 0, DescTimecode = 8, DescPublishTime = 16, DescGridIndex = 24;
    }

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _base;
    private readonly long _length;
    private uint _inflight = NoSlot;
    private bool _disposed;

    public RingLayout Layout { get; }
    public string Path { get; }

    private ShmRing(string path, MemoryMappedFile file, MemoryMappedViewAccessor view, byte* basePtr, long length)
    {
        Path = path;
        _file = file;
        _view = view;
        _base = basePtr;
        _length = length;
        Layout = ReadLayout();
        _inflight = (uint)(LoadU64(Off.ReaderSlots) & 0xFFFF_FFFF);
    }

    /// <summary>Maps an existing ring. Throws <see cref="InvalidDataException"/> for an unknown or broken header.</summary>
    public static ShmRing Open(string path)
    {
        // Share everything: the engine has the file open for writing and may recreate it.
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        long length = stream.Length;
        if (length < HeaderSize)
        {
            stream.Dispose();
            throw new InvalidDataException("Ring file is smaller than the header.");
        }
        var file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None, leaveOpen: false);
        var view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.ReadWrite);
        byte* ptr = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        ptr += view.PointerOffset;
        try
        {
            return new ShmRing(path, file, view, ptr, length);
        }
        catch
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            view.Dispose();
            file.Dispose();
            throw;
        }
    }

    private ref long At64(int off) => ref Unsafe.AsRef<long>(_base + off);
    private ref int At32(int off) => ref Unsafe.AsRef<int>(_base + off);

    // Stores are Interlocked.Exchange (a full fence), loads are acquire reads. Every
    // load that must not move before a preceding store (the claim re-check) follows such
    // a full-fence store, which gives the store→load order of SeqCst.
    private ulong LoadU64(int off) => (ulong)Volatile.Read(ref At64(off));
    private void StoreU64(int off, ulong v) => Interlocked.Exchange(ref At64(off), (long)v);
    private uint LoadU32(int off) => (uint)Volatile.Read(ref At32(off));
    private void StoreU32(int off, uint v) => Interlocked.Exchange(ref At32(off), (int)v);

    private RingLayout ReadLayout()
    {
        if (!new ReadOnlySpan<byte>(_base, 8).SequenceEqual(Magic))
            throw new InvalidDataException("Ring has a bad magic value.");
        if (LoadU32(Off.Version) != 1)
            throw new InvalidDataException($"Unsupported ring version {LoadU32(Off.Version)}.");
        if (LoadU32(Off.HeaderSize) != HeaderSize)
            throw new InvalidDataException("Unexpected ring header size.");
        var l = new RingLayout(
            (int)LoadU32(Off.Width), (int)LoadU32(Off.Height), LoadU32(Off.FourCC),
            (int)LoadU32(Off.FpsNum), (int)LoadU32(Off.FpsDen), (int)LoadU32(Off.SlotCount),
            (long)LoadU64(Off.SlotStride), (long)LoadU64(Off.FrameBytes),
            (int)LoadU32(Off.LineStride), LoadU32(Off.AlphaMode) == 1);
        if (l.Width <= 0 || l.Height <= 0 || l.Width % 2 != 0 || l.Width > 8192 || l.Height > 8192)
            throw new InvalidDataException("Ring has an invalid resolution.");
        if (l.FourCC is not (RingLayout.FourCCUyvy or RingLayout.FourCCUyva or RingLayout.FourCCBgra))
            throw new InvalidDataException("Ring has an unknown pixel format.");
        if (l.FpsNum <= 0 || l.FpsDen <= 0 || l.SlotCount is < 3 or > 8)
            throw new InvalidDataException("Ring has an invalid frame rate or slot count.");
        long px = (long)l.Width * l.Height;
        long expected = l.IsBgra ? px * 4 : l.HasAlpha ? px * 3 : px * 2;
        int expectedStride = l.IsBgra ? l.Width * 4 : l.Width * 2;
        if (l.FrameBytes != expected || l.LineStride != expectedStride || l.SlotStride < l.FrameBytes
            || l.SlotStride % 4096 != 0 || HeaderSize + l.SlotStride * l.SlotCount > _length)
            throw new InvalidDataException("Ring header sizes do not match its geometry.");
        return l;
    }

    /// <summary>
    /// True if the header no longer matches the geometry this mapping was opened with
    /// (the engine recreated the ring); the caller should dispose and reopen.
    /// </summary>
    public bool HeaderChanged()
    {
        try
        {
            return ReadLayout() != Layout;
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }

    private static ulong ReaderWord(uint inflight, uint claim) => inflight | ((ulong)claim << 32);

    /// <summary>Steps 1–2 of the protocol: claims the newest frame if it is newer than <paramref name="lastSeq"/>.</summary>
    public bool TryClaim(ulong lastSeq, out ClaimedFrame frame)
    {
        bool claimed = false;
        while (true)
        {
            ulong v = LoadU64(Off.Latest);
            ulong seq = v >> 8;
            int slot = (int)(v & 0xFF);
            if (seq == 0 || seq <= lastSeq || slot >= Layout.SlotCount)
            {
                if (claimed)
                    StoreU64(Off.ReaderSlots, ReaderWord(_inflight, NoSlot)); // no stale claim
                frame = default;
                return false;
            }
            StoreU64(Off.ReaderSlots, ReaderWord(_inflight, (uint)slot));
            claimed = true;
            if (LoadU64(Off.Latest) != v)
                continue;
            int d = Off.SlotDesc + slot * Off.SlotDescSize;
            var info = new FrameInfo(
                LoadU64(d + Off.DescSeq), (long)LoadU64(d + Off.DescTimecode),
                (long)LoadU64(d + Off.DescPublishTime), LoadU64(d + Off.DescGridIndex));
            frame = new ClaimedFrame(slot, info, SlotPointer(slot));
            return true;
        }
    }

    /// <summary>Claims the slot that is already in flight again, for a repeat on stall.</summary>
    public bool TryReclaimInflight(out nint data)
    {
        if (_inflight == NoSlot || _inflight >= Layout.SlotCount)
        {
            data = 0;
            return false;
        }
        StoreU64(Off.ReaderSlots, ReaderWord(_inflight, _inflight));
        data = SlotPointer((int)_inflight);
        return true;
    }

    /// <summary>Step 4: the send call returned; the slot becomes the in-flight slot, in one store.</summary>
    public void Sent(int slot, long now)
    {
        _inflight = (uint)slot;
        StoreU64(Off.ReaderSlots, ReaderWord(_inflight, NoSlot));
        StoreU64(Off.GatewayHeartbeat, (ulong)now);
    }

    /// <summary>
    /// For a reader that copies a frame out (the preview): everything claimed or in flight is released at once, and
    /// the reader heartbeat is stamped (the engine resizes a ring only when this heartbeat is stale).
    /// </summary>
    public void Consumed(long now)
    {
        _inflight = NoSlot;
        StoreU64(Off.ReaderSlots, ReaderWord(NoSlot, NoSlot));
        StoreU64(Off.GatewayHeartbeat, (ulong)now);
    }

    /// <summary>Releases everything: call only after the NDI runtime has finished with the last buffer.</summary>
    public void ReleaseAll()
    {
        _inflight = NoSlot;
        StoreU64(Off.ReaderSlots, ReaderWord(NoSlot, NoSlot));
    }

    public void SetReceivers(int count) => StoreU32(Off.Receivers, (uint)Math.Max(0, count));
    public ulong RingFullSkips => LoadU64(Off.RingFullSkips);
    public long EngineHeartbeat => (long)LoadU64(Off.EngineHeartbeat);

    /// <summary>Reader heartbeat (reader clock, 100 ns units) of the last frame the reader finished with; 0 = none yet.</summary>
    public long ReaderHeartbeat => (long)LoadU64(Off.GatewayHeartbeat);

    /// <summary>Number of NDI receivers the gateway reported.</summary>
    public int Receivers => (int)LoadU32(Off.Receivers);
    public int InflightSlot => _inflight == NoSlot ? -1 : (int)_inflight;

    public nint SlotPointer(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, Layout.SlotCount);
        return (nint)(_base + HeaderSize + slot * Layout.SlotStride);
    }

    public ReadOnlySpan<byte> SlotSpan(int slot) => new((void*)SlotPointer(slot), checked((int)Layout.FrameBytes));

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
    }
}
