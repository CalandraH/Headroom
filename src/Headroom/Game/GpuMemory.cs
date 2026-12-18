using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Headroom.Game;

/// <summary>
/// How much graphics memory the game uses and how much Windows lets it use, from DXGI's QueryVideoMemoryInfo on the
/// adapter of the game's own Direct3D 11 device (the one Dalamud draws with). The same numbers Windows uses to
/// decide when a game must give memory back.
/// </summary>
internal sealed unsafe class GpuMemory(nint deviceHandle) : IDisposable
{
    private IDXGIAdapter3* adapter;
    private bool unavailable;

    /// <summary>Why it can't measure, or null while it works.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// Shared GPU memory the game uses (DXGI's non-local segment group): system RAM the graphics card works from.
    /// It grows when the card's own memory runs out, which is when a game starts to stutter. Set by <see cref="Read"/>.
    /// </summary>
    public ulong? SharedUsage { get; private set; }

    public (ulong Usage, ulong Budget)? Read()
    {
        if (unavailable)
            return null;
        if (adapter == null && !Open())
        {
            unavailable = true;
            return null;
        }
        DXGI_QUERY_VIDEO_MEMORY_INFO shared;
        SharedUsage = SUCCEEDED(adapter->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL, &shared))
            ? shared.CurrentUsage
            : null;
        DXGI_QUERY_VIDEO_MEMORY_INFO info;
        if (FAILED(adapter->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &info)) || info.Budget == 0)
            return null;
        return (info.CurrentUsage, info.Budget);
    }

    private bool Open()
    {
        if (deviceHandle == 0)
        {
            Problem = "Dalamud gave no graphics device.";
            return false;
        }
        IDXGIDevice* device = null;
        if (FAILED(((IUnknown*)deviceHandle)->QueryInterface(__uuidof<IDXGIDevice>(), (void**)&device)))
        {
            Problem = "The graphics device has no DXGI interface.";
            return false;
        }
        try
        {
            IDXGIAdapter* plain = null;
            if (FAILED(device->GetAdapter(&plain)))
            {
                Problem = "The graphics adapter couldn't be read.";
                return false;
            }
            try
            {
                IDXGIAdapter3* adapter3 = null;
                if (FAILED(plain->QueryInterface(__uuidof<IDXGIAdapter3>(), (void**)&adapter3)))
                {
                    Problem = "This Windows or driver can't report graphics memory.";
                    return false;
                }
                adapter = adapter3;
                Problem = null;
                return true;
            }
            finally
            {
                plain->Release();
            }
        }
        finally
        {
            device->Release();
        }
    }

    public void Dispose()
    {
        if (adapter != null)
        {
            adapter->Release();
            adapter = null;
        }
    }
}
