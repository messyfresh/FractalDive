namespace FractalDive.Tests;

/// <summary>
/// Every test class that drives the GPU through ComputeSharp belongs
/// to this single collection, and the collection does not run in
/// parallel with anything else. Reason (found on the Round 8 resume):
/// ComputeSharp's PipelineDataLoader caches per-shader pipeline data
/// in a ConditionalWeakTable with a non-atomic check-then-add, so two
/// classes creating pipelines concurrently on the same device
/// intermittently throw "An item with the same key has already been
/// added" from inside ComputeSharp. The classes passed in isolation
/// and in class-filtered runs but flaked in full parallel suite runs.
/// Serializing the GPU classes also calms the timing-sensitive
/// process-kill crash tests that live in this collection
/// (LabIsolationTests), which flaked under full-suite load the same
/// way (and once before, in Round 7).
/// </summary>
[CollectionDefinition("GpuTests", DisableParallelization = true)]
public class GpuTestCollection
{
}
