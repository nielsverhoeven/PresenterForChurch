// SPDX-License-Identifier: GPL-3.0-only
using Xunit;

// Latency is measured and AppResources.Culture is process-wide: no parallel test classes.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
