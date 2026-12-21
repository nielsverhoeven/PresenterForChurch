// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
using Pfc.Interop.Ndi;

namespace Pfc.NdiGateway;

/// <summary>Where the send loop puts frames: the NDI sender, or a fake in tests and in <c>--dry-run</c>.</summary>
internal interface IFrameSink : IDisposable
{
    /// <summary>Asynchronous send; returns when the previous buffer is free again.</summary>
    void Send(in NdiVideoFrame frame);

    /// <summary>Returns when no buffer is in use any more.</summary>
    void Flush();

    int Connections();

    string? SourceName { get; }
}

internal sealed class NdiSink(NdiSender sender) : IFrameSink
{
    public void Send(in NdiVideoFrame frame) => sender.SendAsync(frame);
    public void Flush() => sender.Flush();
    public int Connections() => sender.Connections();
    public string? SourceName => sender.SourceName;
    public void Dispose() => sender.Dispose();
}

/// <summary>Discards frames; reports a fixed number of receivers.</summary>
internal sealed class NullSink(int receivers = 1) : IFrameSink
{
    public long Frames { get; private set; }
    public void Send(in NdiVideoFrame frame) => Frames++;
    public void Flush() { }
    public int Connections() => receivers;
    public string? SourceName => "(dry run)";
    public void Dispose() { }
}
