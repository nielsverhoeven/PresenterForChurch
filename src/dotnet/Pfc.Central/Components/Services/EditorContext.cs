// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Services;

namespace Pfc.Central.Components.ServiceParts;

/// <summary>What the tabs of the service editor share.</summary>
public sealed class EditorContext(
    ServiceEditSession session, bool canWrite, bool canUpload, Func<Action<ServiceEditState>, bool, Task> change)
{
    public ServiceEditSession Session => session;

    public ServiceEditState State => session.State;

    public ServiceReferences References => session.References;

    /// <summary>May change services (controls are shown).</summary>
    public bool CanWrite => canWrite;

    /// <summary>May also add files to the media library.</summary>
    public bool CanUpload => canUpload;

    /// <summary>Changes the service; the editor checks the permission and saves. Typing passes <paramref name="immediate"/> false.</summary>
    public Task ChangeAsync(Action<ServiceEditState> apply, bool immediate = true) => change(apply, immediate);
}
