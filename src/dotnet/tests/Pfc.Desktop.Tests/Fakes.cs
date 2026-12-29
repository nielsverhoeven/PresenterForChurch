// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Services;
using Pfc.Domain;
using Pfc.Show;
using Pfc.Storage;

namespace Pfc.Desktop.Tests;

/// <summary>A preview source that serves solid test pictures.</summary>
public sealed class FakePreviewSource : IPreviewSource
{
    private long _frame = 1;

    /// <summary>When false there are no frames.</summary>
    public bool Available { get; set; } = true;

    /// <summary>How long ago the engine last showed a sign of life.</summary>
    public TimeSpan Age { get; set; }

    /// <inheritdoc />
    public TimeSpan HeartbeatAge(PreviewProfile profile) => Age;

    /// <summary>Bumps the frame id so that the next copy returns a picture again.</summary>
    public void NewFrame() => Interlocked.Increment(ref _frame);

    /// <inheritdoc />
    public bool TryGetSize(PreviewProfile profile, out int width, out int height)
    {
        width = Available ? 320 : 0;
        height = Available ? 180 : 0;
        return Available;
    }

    /// <inheritdoc />
    public bool TryCopyNewest(PreviewProfile profile, long afterFrameId, Span<byte> destination, out PreviewFrameInfo info)
    {
        info = default;
        long id = Interlocked.Read(ref _frame);
        if (!Available || id == afterFrameId || destination.Length < 320 * 180 * 4)
        {
            return false;
        }

        for (int y = 0; y < 180; y++)
        {
            for (int x = 0; x < 320; x++)
            {
                int o = ((y * 320) + x) * 4;
                bool text = y is > 70 and < 110 && x is > 50 and < 270 && ((y / 10) % 2 == 0);
                byte b = 0x30;
                byte g = 0x22;
                byte r = 0x18;
                byte a = 255;
                if (profile == PreviewProfile.Stream)
                {
                    // Premultiplied: transparent background with white text.
                    a = (byte)(text ? 255 : 0);
                    b = g = r = (byte)(text ? 255 : 0);
                }
                else if (text)
                {
                    b = g = r = 0xF0;
                }

                destination[o] = b;
                destination[o + 1] = g;
                destination[o + 2] = r;
                destination[o + 3] = a;
            }
        }

        info = new PreviewFrameInfo(320, 180, 320 * 4, id, profile == PreviewProfile.Stream);
        return true;
    }
}

/// <summary>An output host with fixed outputs, for status bar and screen tests.</summary>
public sealed class FakeOutputHost : IOutputHost
{
    /// <inheritdoc />
    public IReadOnlyList<OutputInfo> Outputs { get; set; } =
    [
        new OutputInfo("display-1", "Projector", OutputKind.Display, "Audience", 1920, 1080, 60, OutputState.Ok),
        new OutputInfo("ndi-audience", "PfC Audience", OutputKind.Ndi, "Audience", 1920, 1080, 30, OutputState.Ok),
        new OutputInfo("ndi-stream", "PfC Stream", OutputKind.Ndi, "Stream", 1920, 1080, 30, OutputState.Warning, "No receiver"),
        new OutputInfo("ndi-stage", "PfC Stage", OutputKind.Ndi, "Stage", 1280, 720, 30, OutputState.Ok),
    ];

    /// <inheritdoc />
    public NdiSummary Ndi { get; set; } = new(true, 3, 5);

    /// <summary>When set, <see cref="ApplyAsync"/> fails with it.</summary>
    public Exception? ApplyError { get; set; }

    /// <summary>Settings from the last <see cref="ApplyAsync"/>.</summary>
    public OutputSettings? Applied { get; private set; }

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>Raises <see cref="Changed"/>.</summary>
    public void Raise() => Changed?.Invoke();

    /// <inheritdoc />
    public IReadOnlyList<MonitorInfo> GetMonitors() => Monitors;

    /// <summary>The monitors the host reports.</summary>
    public IReadOnlyList<MonitorInfo> Monitors { get; set; } =
        [new MonitorInfo("m1", "Built-in display", 1920, 1080, true, 0, 0), new MonitorInfo("m2", "Projector (HDMI)", 1920, 1080, false, 1920, 0)];

    /// <summary>How often <see cref="RestartEngine"/> was called.</summary>
    public int RestartCount { get; private set; }

    /// <inheritdoc />
    public void RestartEngine() => RestartCount++;

    /// <inheritdoc />
    public event Action<Pfc.Engine.Client.OutputProfile>? ScreenClosed;

    /// <summary>Raises <see cref="ScreenClosed"/>.</summary>
    public void RaiseScreenClosed(Pfc.Engine.Client.OutputProfile output = Pfc.Engine.Client.OutputProfile.Audience) => ScreenClosed?.Invoke(output);

    /// <inheritdoc />
    public Task ApplyAsync(OutputSettings settings, CancellationToken cancellationToken = default)
    {
        if (ApplyError is { } error)
        {
            return Task.FromException(error);
        }

        Applied = settings;
        return Task.CompletedTask;
    }

    /// <summary>When set, <see cref="SwitchAsync"/> waits for it and fails when it gives an exception.</summary>
    public Func<Pfc.Engine.Client.OutputProfile, OutputKind, Task>? OnSwitch { get; set; }

    /// <inheritdoc />
    public async Task SwitchAsync(Pfc.Engine.Client.OutputProfile output, OutputKind kind, bool enabled, CancellationToken cancellationToken = default)
    {
        if (OnSwitch is { } wait)
        {
            await wait(output, kind);
        }

        if (ApplyError is { } error)
        {
            throw error;
        }

        OutputSettings now = Applied ?? new OutputSettings();
        OutputRouteSettings route = now.Of(output);
        Applied = now.With(output, kind == OutputKind.Ndi ? route with { NdiEnabled = enabled } : route with { ScreenEnabled = enabled });
    }
}

/// <summary>A remote host with fixed devices.</summary>
public sealed class FakeRemoteHost : IRemoteHost
{
    private readonly DateTimeOffset _now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Time source for the offer.</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <inheritdoc />
    public IReadOnlyList<ConnectedClient> ConnectedClients { get; set; } = [];

    /// <summary>Revoked device ids.</summary>
    public List<string> Revoked { get; } = [];

    /// <inheritdoc />
    public PairingRequestInfo? PendingPairing { get; set; }

    /// <inheritdoc />
    public IReadOnlyList<RemotePairingAttempt> PairingAttempts { get; set; } = [];

    /// <summary>Answers given to <see cref="RespondToPairing"/>.</summary>
    public List<bool> PairingAnswers { get; } = [];

    /// <inheritdoc />
    public void RespondToPairing(bool allow) => PairingAnswers.Add(allow);

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>Raises <see cref="Changed"/>.</summary>
    public void Raise() => Changed?.Invoke();

    /// <inheritdoc />
    public Task<PairingOffer> BeginPairingAsync(RemoteRole role, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PairingOffer("123456", Time.GetUtcNow().AddMinutes(5), "pfc://pair?host=192.0.2.10&port=5000&code=123456"));

    /// <inheritdoc />
    public Task CancelPairingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<IReadOnlyList<RemoteDevice>> GetPairedDevicesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RemoteDevice>>(
        [
            new RemoteDevice("d1", "Tablet (minister)", RemoteRole.Remote, "h1", _now.AddDays(-30), _now.AddMinutes(-2), null),
            new RemoteDevice("d2", "Phone (band leader)", RemoteRole.Remote, "h2", _now.AddDays(-12), _now.AddDays(-1), null),
            new RemoteDevice("d3", "Old phone", RemoteRole.StageViewer, "h3", _now.AddDays(-90), _now.AddDays(-60), _now.AddDays(-50)),
        ]);

    /// <inheritdoc />
    public Task<bool> RevokeAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        Revoked.Add(deviceId);
        return Task.FromResult(true);
    }
}

/// <summary>A host with fakes instead of the engine and the server.</summary>
public sealed class FakeAppHost : IAppHost
{
    /// <summary>Creates the host.</summary>
    public FakeAppHost(LibraryDatabase library, ShowController show)
    {
        Library = library;
        Show = show;
    }

    /// <inheritdoc />
    public ShowController Show { get; }

    /// <inheritdoc />
    public LibraryDatabase Library { get; }

    /// <summary>The preview source.</summary>
    public FakePreviewSource PreviewSource { get; } = new();

    /// <summary>The output host.</summary>
    public FakeOutputHost OutputHost { get; } = new();

    /// <summary>The remote host.</summary>
    public FakeRemoteHost RemoteHost { get; } = new();

    /// <inheritdoc />
    public IPreviewSource Preview => PreviewSource;

    /// <inheritdoc />
    public IOutputHost Outputs => OutputHost;

    /// <inheritdoc />
    public IRemoteHost Remote => RemoteHost;

    /// <summary>The library sync host.</summary>
    public FakeLibrarySync SyncHost { get; } = new();

    /// <inheritdoc />
    public ISyncHost Sync => SyncHost;

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Show.Dispose();
        Library.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>A sync host that does nothing but raise what a test asks for.</summary>
public sealed class FakeLibrarySync : ISyncHost
{
    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public SyncStatus Status { get; private set; } = new();

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>As after a sync or a change of the connection.</summary>
    public void Set(SyncStatus status)
    {
        Status = status;
        Changed?.Invoke();
    }

    /// <inheritdoc />
    public event Action? LibraryChanged;

    /// <inheritdoc />
    public event Action<long>? LoadedServiceChanged;

    /// <summary>As after a sync that changed songs, themes, Bibles, media or services.</summary>
    public void RaiseLibraryChanged() => LibraryChanged?.Invoke();

    /// <summary>As after a sync that rewrote this service.</summary>
    public void RaiseLoadedServiceChanged(long id) => LoadedServiceChanged?.Invoke(id);

    /// <inheritdoc />
    public Task ConnectAsync(string serverAddress, string enrolmentCode, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task SyncNowAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task SetSyncOnStartAsync(bool value, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task SetPushChangesAsync(bool value, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>A file picker that returns canned answers.</summary>
public sealed class FakeFilePicker : IFilePicker
{
    /// <summary>Answer for files.</summary>
    public string? File { get; set; }

    /// <summary>Answer for folders.</summary>
    public string? Folder { get; set; }

    /// <summary>Answer for save dialogs.</summary>
    public string? Save { get; set; }

    /// <inheritdoc />
    public Task<string?> PickFileAsync(string title, IReadOnlyList<string> extensions) => Task.FromResult(File);

    /// <inheritdoc />
    public Task<string?> PickFolderAsync(string title) => Task.FromResult(Folder);

    /// <inheritdoc />
    public Task<string?> PickSaveFileAsync(string title, string suggestedName, string extension) => Task.FromResult(Save);
}
