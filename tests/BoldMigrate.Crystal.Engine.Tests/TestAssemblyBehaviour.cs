using Xunit;

// The engine keeps process-wide state the tests touch: RecoveryHost.ExecutablePath
// (ExtractionHostTests sets and restores it) and RdlChecks' cached Bold Reports
// serializer. Serialising the assembly keeps one test's setting from reaching
// another; this suite is small enough that the lost parallelism costs nothing.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
