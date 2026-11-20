using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Azunote.InputLatency;

// Diagnostic alternative to GDI. One duplication session and one cached GPU
// image are shared by the probes; only each probe's small rectangle is read back.
internal sealed class DesktopCapture : IDisposable
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIOutputDuplication _duplication;
    private readonly Native.Rect _bounds;
    private ID3D11Texture2D? _desktopImage;
    internal long LastPresentTicks { get; private set; }
    internal uint AccumulatedFrames { get; private set; }
    internal object Description { get; }

    internal DesktopCapture(int x, int y)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint adapterIndex = 0; factory.EnumAdapters1(adapterIndex, out var adapter).Success; adapterIndex++)
        using (adapter)
        {
            for (uint outputIndex = 0; adapter.EnumOutputs(outputIndex, out var output).Success; outputIndex++)
            using (output)
            {
                var description = output.Description;
                var bounds = description.DesktopCoordinates;
                if (!description.AttachedToDesktop || x < bounds.Left || x >= bounds.Right || y < bounds.Top || y >= bounds.Bottom)
                    continue;
                if (description.Rotation != ModeRotation.Identity)
                    throw new NotSupportedException("The DXGI observer requires an unrotated output.");
                _bounds = new Native.Rect { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom };
                Description = new { description.DeviceName, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom,
                    rotation = description.Rotation.ToString(), adapter = adapter.Description.Description };
                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                    [FeatureLevel.Level_11_0], out _device, out _context).CheckError();
                try
                {
                    using var output1 = output.QueryInterface<IDXGIOutput1>();
                    _duplication = output1.DuplicateOutput(_device);
                }
                catch
                {
                    _context.Dispose(); _device.Dispose();
                    throw;
                }
                return;
            }
        }
        throw new InvalidOperationException("No DXGI output contains the probe.");
    }

    internal ID3D11Texture2D CreateRegion(int x, int y, int width, int height)
    {
        if (x < _bounds.Left || y < _bounds.Top || x + width > _bounds.Right || y + height > _bounds.Bottom)
            throw new NotSupportedException("All probes must fit on the same DXGI output.");
        return _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CPUAccessFlags = CpuAccessFlags.Read
        });
    }

    internal unsafe void Capture(ID3D11Texture2D region, int x, int y, int width, int height, nint pixels)
    {
        var result = _duplication.AcquireNextFrame(_desktopImage is null ? 1000u : 0u, out var info, out var resource);
        if (result.Code != unchecked((int)0x887A0027)) // DXGI_ERROR_WAIT_TIMEOUT
        {
            result.CheckError();
            try
            {
                using (resource)
                using (var texture = resource.QueryInterface<ID3D11Texture2D>())
                {
                    if (_desktopImage is null)
                    {
                        var description = texture.Description;
                        if (description.Format != Format.B8G8R8A8_UNorm)
                            throw new NotSupportedException($"Unexpected desktop format: {description.Format}");
                        description.Usage = ResourceUsage.Default;
                        description.BindFlags = BindFlags.None;
                        description.CPUAccessFlags = CpuAccessFlags.None;
                        description.MiscFlags = ResourceOptionFlags.None;
                        _desktopImage = _device.CreateTexture2D(description);
                        _context.CopyResource(_desktopImage, texture);
                    }
                    else if (info.LastPresentTime != 0)
                    {
                        _context.CopyResource(_desktopImage, texture);
                    }
                    // Pointer-only updates have no new desktop image timestamp.
                    if (info.LastPresentTime != 0)
                    {
                        LastPresentTicks = info.LastPresentTime;
                        AccumulatedFrames = info.AccumulatedFrames;
                    }
                }
            }
            finally { _duplication.ReleaseFrame().CheckError(); }
        }
        if (_desktopImage is null) throw new TimeoutException("No initial DXGI desktop image.");
        var left = x - _bounds.Left; var top = y - _bounds.Top;
        _context.CopySubresourceRegion(region, 0, 0, 0, 0, _desktopImage, 0,
            new Box(left, top, 0, left + width, top + height, 1));
        _context.Map(region, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out var mapped).CheckError();
        try
        {
            for (var row = 0; row < height; row++)
                new ReadOnlySpan<byte>((byte*)mapped.DataPointer + row * mapped.RowPitch, width * 4)
                    .CopyTo(new Span<byte>((byte*)pixels + row * width * 4, width * 4));
        }
        finally { _context.Unmap(region, 0); }
    }

    public void Dispose()
    {
        _desktopImage?.Dispose(); _duplication.Dispose(); _context.Dispose(); _device.Dispose();
    }
}
