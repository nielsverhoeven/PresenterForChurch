// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using Pfc.Interop.Ndi;
using Pfc.Interop.Shm;

namespace Pfc.NdiGateway.Tests;

public class ContractTests
{
    [Fact]
    public void Ndi_structs_match_the_C_layout_on_64_bit()
    {
        Assert.True(Environment.Is64BitProcess);
        Assert.Equal(72, Marshal.SizeOf<NdiVideoFrameV2>());
        int Off(string f) => (int)Marshal.OffsetOf<NdiVideoFrameV2>(f);
        Assert.Equal(0, Off(nameof(NdiVideoFrameV2.XRes)));
        Assert.Equal(8, Off(nameof(NdiVideoFrameV2.FourCC)));
        Assert.Equal(20, Off(nameof(NdiVideoFrameV2.PictureAspectRatio)));
        Assert.Equal(24, Off(nameof(NdiVideoFrameV2.FrameFormatType)));
        Assert.Equal(32, Off(nameof(NdiVideoFrameV2.Timecode)));
        Assert.Equal(40, Off(nameof(NdiVideoFrameV2.Data)));
        Assert.Equal(48, Off(nameof(NdiVideoFrameV2.LineStrideInBytes)));
        Assert.Equal(56, Off(nameof(NdiVideoFrameV2.Metadata)));
        Assert.Equal(64, Off(nameof(NdiVideoFrameV2.Timestamp)));
        Assert.Equal(24, Marshal.SizeOf<NdiSendCreate>());
        Assert.Equal(16, (int)Marshal.OffsetOf<NdiSendCreate>(nameof(NdiSendCreate.ClockVideo)));
    }

    [Fact]
    public void Frame_grid_matches_the_engine()
    {
        var ntsc = new FrameGrid(60000, 1001);
        Assert.Equal(1001 * FrameGrid.TicksPerSecond, ntsc.TimeOf(60_000));
        Assert.Equal(166_666, new FrameGrid(60, 1).Period);
        long now = 17_980_000_000_000_000;
        foreach (var g in new[] { new FrameGrid(60, 1), new FrameGrid(50, 1), ntsc, new FrameGrid(30, 1) })
        {
            ulong n = g.IndexAt(now);
            Assert.True(g.TimeOf(n) <= now && g.TimeOf(n + 1) > now);
            Assert.Equal(n, g.IndexAt(g.TimeOf(n)));
            for (ulong k = n; k < n + 5000; k++)
            {
                Assert.Equal(k, g.IndexAt(g.TimeOf(k)));
                Assert.Equal(k - 1, g.IndexAt(g.TimeOf(k) - 1));
            }
        }
    }

    [Fact]
    public void Ring_reader_validates_the_header()
    {
        using var tr = new TestRing(1920, 1080, alpha: true, 60000, 1001);
        using var ring = ShmRing.Open(tr.Path);
        Assert.Equal(new RingLayout(1920, 1080, RingLayout.FourCCUyva, 60000, 1001, 3,
            tr.SlotStride, 1920L * 1080 * 3, 3840, true), ring.Layout);
        Assert.False(ring.HeaderChanged());

        var bad = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(bad, new byte[8192]);
            Assert.Throws<InvalidDataException>(() => ShmRing.Open(bad));
        }
        finally
        {
            File.Delete(bad);
        }
    }

    [Fact]
    public void Claim_protects_the_inflight_slot_with_one_word()
    {
        using var tr = new TestRing();
        using var ring = ShmRing.Open(tr.Path);
        tr.Publish(2, 9, 0, 1);
        Assert.True(ring.TryClaim(0, out var f));
        Assert.Equal(2, f.Slot);
        Assert.Equal(0x0000_0002_FFFF_FFFFUL, tr.ReaderSlots); // claim = 2, inflight = none
        ring.Sent(f.Slot, 1);
        Assert.Equal(0xFFFF_FFFF_0000_0002UL, tr.ReaderSlots); // inflight = 2, claim = none
        Assert.False(ring.TryClaim(f.Info.Seq, out _));
    }

    [Fact]
    public void Ndi_config_has_the_structure_of_the_ndi_configuration_file()
    {
        var json = new NdiConfig(["192.0.2.10"], "discovery.example:5959", "PFC").ToJson();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var ndi = doc.RootElement.GetProperty("ndi");
        Assert.Equal("192.0.2.10", ndi.GetProperty("adapters").GetProperty("allowed")[0].GetString());
        Assert.Equal("discovery.example:5959", ndi.GetProperty("networks").GetProperty("discovery").GetString());
        Assert.Equal("PFC", ndi.GetProperty("groups").GetProperty("send").GetString());
        Assert.True(new NdiConfig([], null, null).IsEmpty);
    }

    [Fact]
    public void Ndi_config_apply_sets_the_environment_for_native_code()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pfc-ndi-config-" + Guid.NewGuid().ToString("N"));
        try
        {
            new NdiConfig(["192.0.2.10"], null, null).Apply(dir);
            Assert.True(File.Exists(Path.Combine(dir, NdiConfig.FileName)));
            Assert.Equal(Path.GetFullPath(dir), Environment.GetEnvironmentVariable("NDI_CONFIG_DIR"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Options_parse()
    {
        var o = GatewayOptions.Parse(["--ring", "a.ring", "--name", "PFC Stage", "--adapter", "192.0.2.10", "--adapter", "198.51.100.7"]);
        Assert.Equal("PFC Stage", o.Name);
        Assert.Equal(["192.0.2.10", "198.51.100.7"], o.Adapters);
        Assert.Throws<ArgumentException>(() => GatewayOptions.Parse(["--name", "x"]));
        Assert.Throws<ArgumentException>(() => GatewayOptions.Parse(["--ring", "a", "--adapter", "eth0"]));
    }

    [Fact]
    public void Missing_runtime_gives_a_clear_message()
    {
        if (NdiRuntime.CandidatePaths().Any(p => NativeLibrary.TryLoad(p, out var h) && Free(h)))
            return; // an NDI runtime is installed on this machine; nothing to test
        var e = Assert.Throws<NdiRuntimeMissingException>(NdiRuntime.Load);
        Assert.Contains("ndi.video", e.Message, StringComparison.Ordinal);
    }

    private static bool Free(nint h)
    {
        NativeLibrary.Free(h);
        return true;
    }

    /// <summary>
    /// Cross-language check: the Rust engine writes the ring, the C# reader validates it.
    /// Runs when PFC_ENGINE_BIN points at a built pfc-engine (CI sets it).
    /// </summary>
    [Fact]
    public void Rust_engine_ring_is_readable_by_the_gateway()
    {
        var bin = Environment.GetEnvironmentVariable("PFC_ENGINE_BIN");
        if (string.IsNullOrEmpty(bin) || !File.Exists(bin))
            return;
        var path = Path.Combine(Path.GetTempPath(), $"pfc-xlang-{Guid.NewGuid():N}.ring");
        try
        {
            var psi = new ProcessStartInfo(bin, ["test-pattern", "--ring", path, "--width", "1280", "--height", "720",
                "--fps", "60000/1001", "--format", "uyva", "--seconds", "2"]) { RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
            using var ring = ShmRing.Open(path);
            Assert.Equal(new RingLayout(1280, 720, RingLayout.FourCCUyva, 60000, 1001, 3,
                ring.Layout.SlotStride, 1280L * 720 * 3, 2560, true), ring.Layout);
            Assert.True(ring.TryClaim(0, out var f));
            Assert.True(f.Info.Seq > 60);
            var grid = new FrameGrid(60000, 1001);
            Assert.Equal(grid.TimeOf(f.Info.GridIndex), f.Info.Timecode);
            var alpha = ring.SlotSpan(f.Slot)[(1280 * 720 * 2)..];
            Assert.Contains((byte)0, alpha.ToArray());
            Assert.Contains((byte)255, alpha.ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
