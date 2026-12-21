// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Remote.Core.Tests;

public sealed class CoreInfoTests
{
    [Fact]
    public void Client_speaks_api_version_1() => Assert.Equal(1, CoreInfo.ApiVersion);
}
