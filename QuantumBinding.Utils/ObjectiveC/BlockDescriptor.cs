#if NET
using System.Runtime.InteropServices;

namespace QuantumBinding.Utils;

/// <summary>What the runtime reads about a block to copy it and to dispose of it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct BlockDescriptor
{
    public nuint Reserved;
    public nuint Size;
    public delegate* unmanaged<nuint, nuint, void> Copy;
    public delegate* unmanaged<nuint, void> Dispose;
}
#endif
