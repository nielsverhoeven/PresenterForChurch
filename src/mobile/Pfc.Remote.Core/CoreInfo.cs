// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>
/// Placeholder for the testable client logic (connection, state, view models) that will live in this
/// MAUI-free library so that it can be unit-tested on Linux.
/// </summary>
public static class CoreInfo
{
    /// <summary>The contract version this client speaks.</summary>
    public static int ApiVersion => ContractConstants.ApiVersion;
}
