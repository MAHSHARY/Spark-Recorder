using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace SparkRecorder.Capture;

internal sealed class D3D11DeviceManager : IDisposable
{
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public IDirect3DDevice WinRtDevice { get; }

    private ID3D11Texture2D? _stagingTexture;
    private int _stagingWidth;
    private int _stagingHeight;

    public D3D11DeviceManager()
    {
        FeatureLevel[] levels =
        [
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
            FeatureLevel.Level_10_0
        ];

        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            levels,
            out ID3D11Device? device,
            out ID3D11DeviceContext? context).CheckError();

        Device = device!;
        Context = context!;

        using var dxgiDevice = Device.QueryInterface<IDXGIDevice>();
        var hr = NativeWin32.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var inspectablePtr);
        if (hr < 0 || inspectablePtr == nint.Zero)
            Marshal.ThrowExceptionForHR(hr);

        try
        {
            WinRtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectablePtr);
        }
        finally
        {
            Marshal.Release(inspectablePtr);
        }
    }

    public ID3D11Texture2D GetOrCreateStagingTexture(int width, int height)
    {
        if (_stagingTexture is not null && _stagingWidth == width && _stagingHeight == height)
            return _stagingTexture;

        _stagingTexture?.Dispose();
        var desc = new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        };
        _stagingTexture = Device.CreateTexture2D(desc);
        _stagingWidth = width;
        _stagingHeight = height;
        return _stagingTexture;
    }

    public unsafe void CopyTextureRegionToBuffer(
        ID3D11Texture2D sourceTexture,
        int srcX,
        int srcY,
        int width,
        int height,
        byte[] destination)
    {
        var staging = GetOrCreateStagingTexture(width, height);
        var srcDesc = sourceTexture.Description;

        var clampedX = Math.Clamp(srcX, 0, Math.Max(0, (int)srcDesc.Width - 1));
        var clampedY = Math.Clamp(srcY, 0, Math.Max(0, (int)srcDesc.Height - 1));
        var copyW = Math.Min(width, (int)srcDesc.Width - clampedX);
        var copyH = Math.Min(height, (int)srcDesc.Height - clampedY);

        if (copyW <= 0 || copyH <= 0) return;

        var box = new Vortice.Mathematics.Box(clampedX, clampedY, 0, clampedX + copyW, clampedY + copyH, 1);
        Context.CopySubresourceRegion(staging, 0, 0, 0, 0, sourceTexture, 0, box);

        var mapped = Context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var destStride = width * 4;
            var copyRowBytes = copyW * 4;
            fixed (byte* destBase = destination)
            {
                var srcBase = (byte*)mapped.DataPointer;
                for (var row = 0; row < copyH; row++)
                {
                    Buffer.MemoryCopy(
                        srcBase + row * mapped.RowPitch,
                        destBase + row * destStride,
                        destStride,
                        copyRowBytes);
                }
            }
        }
        finally
        {
            Context.Unmap(staging, 0);
        }
    }

    public void Dispose()
    {
        _stagingTexture?.Dispose();
        _stagingTexture = null;
        WinRtDevice.Dispose();
        Context.Dispose();
        Device.Dispose();
    }
}
