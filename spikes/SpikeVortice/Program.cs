using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using static View;
using static Vortice.Direct3D12.D3D12;
using static Vortice.DXGI.DXGI;

using var factory = CreateDXGIFactory2<IDXGIFactory6>(false);
factory.EnumAdapterByGpuPreference(0, GpuPreference.HighPerformance, out IDXGIAdapter1? adapter).CheckError();
ArgumentNullException.ThrowIfNull(adapter);
using var selected = adapter;
Console.WriteLine($"DEVICE={adapter.Description1.Description}");
using var device = D3D12CreateDevice<ID3D12Device>(adapter, FeatureLevel.Level_12_0);
using var queue = device.CreateCommandQueue(CommandListType.Direct);
using var allocator = device.CreateCommandAllocator(CommandListType.Direct);
using var list = device.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Direct, allocator);
using var fence = device.CreateFence(0);
using var ready = new AutoResetEvent(false);
ulong serial = 0;

void Submit()
{
    list.Close();
    queue.ExecuteCommandList(list);
    queue.Signal(fence, ++serial).CheckError();
    fence.SetEventOnCompletion(serial, ready).CheckError();
    ready.WaitOne();
    device.DeviceRemovedReason.CheckError();
}

RootParameter[] parameters =
[
    new(RootParameterType.ShaderResourceView, new RootDescriptor(0, 0), ShaderVisibility.All),
    new(RootParameterType.UnorderedAccessView, new RootDescriptor(0, 0), ShaderVisibility.All),
    new(new RootConstants(0, 0, 8), ShaderVisibility.All)
];
using var root = device.CreateRootSignature(new RootSignatureDescription(RootSignatureFlags.None, parameters), RootSignatureVersion.Version1);
using var pipeline = device.CreateComputePipelineState(new ComputePipelineStateDescription
{
    RootSignature = root,
    ComputeShader = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Perturb.dxil"))
});

double[] data = Orbit();
ulong bytes = (ulong)data.Length * sizeof(double);
using var upload = device.CreateCommittedResource(HeapType.Upload, ResourceDescription.Buffer(bytes), ResourceStates.GenericRead);
using var orbit = device.CreateCommittedResource(HeapType.Default, ResourceDescription.Buffer(bytes), ResourceStates.CopyDest);
upload.SetData<double>(data);
list.CopyBufferRegion(orbit, 0, upload, 0, bytes);
list.ResourceBarrierTransition(orbit, ResourceStates.CopyDest, ResourceStates.NonPixelShaderResource);
Submit();

const ulong frameBytes = Width * Height * 8;
using var output = device.CreateCommittedResource(HeapType.Default,
    ResourceDescription.Buffer(frameBytes, ResourceFlags.AllowUnorderedAccess), ResourceStates.UnorderedAccess);
using var readback = device.CreateCommittedResource(HeapType.Readback,
    ResourceDescription.Buffer(frameBytes), ResourceStates.CopyDest);
var view = new Constants(SpanX, SpanY, Width, Height, Limit, data.Length / 2 - 1);
return Benchmark.Run(args, frame =>
{
    allocator.Reset();
    list.Reset(allocator, pipeline);
    list.SetComputeRootSignature(root);
    list.SetComputeRootShaderResourceView(0, orbit.GPUVirtualAddress);
    list.SetComputeRootUnorderedAccessView(1, output.GPUVirtualAddress);
    list.SetComputeRoot32BitConstants(2, ref view);
    list.Dispatch(Width / 16, Height / 8, 1);
    list.ResourceBarrierTransition(output, ResourceStates.UnorderedAccess, ResourceStates.CopySource);
    list.CopyBufferRegion(readback, 0, output, 0, frameBytes);
    list.ResourceBarrierTransition(output, ResourceStates.CopySource, ResourceStates.UnorderedAccess);
    Submit();
    readback.GetData<Pixel>(frame);
});

readonly record struct Constants(double SpanX, double SpanY, int Width, int Height, int Limit, int Last);

