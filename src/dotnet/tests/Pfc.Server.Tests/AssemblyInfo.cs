// SPDX-License-Identifier: GPL-3.0-only
using Xunit;

// The latency test measures microseconds; other tests running in parallel would only add noise.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
