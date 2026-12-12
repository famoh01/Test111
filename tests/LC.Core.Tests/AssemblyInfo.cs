using Xunit;

// Integration tests start real loopback HTTP listeners; keep the suite serial enough to stay stable in CI.
[assembly: CollectionBehavior(DisableTestParallelization = false, MaxParallelThreads = 4)]
