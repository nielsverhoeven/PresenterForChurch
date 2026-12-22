// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Pfc.Central.Auth;
using Pfc.Central.Services;

namespace Pfc.Central.Components.Pages.Library;

/// <summary>What the library pages share: who is signed in, what they may do and news about writes to the library.</summary>
public abstract class LibraryPageBase : ComponentBase, IDisposable
{
    private bool _disposed;

    [Inject]
    protected LibraryStore Store { get; set; } = default!;

    [Inject]
    private IAuthorizationService Authorization { get; set; } = default!;

    [CascadingParameter]
    private Task<AuthenticationState> Authentication { get; set; } = default!;

    /// <summary>For showing controls only; every change asks again with <see cref="ActorForAsync"/>.</summary>
    protected bool CanWrite { get; private set; }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected override async Task OnInitializedAsync()
    {
        CanWrite = await ActorForAsync(Policies.LibraryWrite) is not null;
        Store.Changed += OnStoreChanged;
    }

    /// <summary>The name of the signed-in person when they meet the policy now; else null.</summary>
    protected async Task<string?> ActorForAsync(string policy)
    {
        AuthenticationState state = await Authentication;
        return (await Authorization.AuthorizeAsync(state.User, policy)).Succeeded ? state.User.Identity?.Name : null;
    }

    protected virtual Task OnLibraryChangedAsync(LibraryChangedEventArgs change) => Task.CompletedTask;

    protected virtual void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            Store.Changed -= OnStoreChanged;
        }
    }

    private void OnStoreChanged(object? sender, LibraryChangedEventArgs change) => _ = InvokeAsync(async () =>
    {
        if (!_disposed)
        {
            await OnLibraryChangedAsync(change);
            StateHasChanged();
        }
    });
}
