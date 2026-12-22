#if NET
namespace QuantumBinding.Utils;

/// <summary>A native string, array or block made for one call, and released after it.</summary>
public readonly ref struct NativeArgument
{
    /// <summary>Takes over an object the caller owns, zero for none.</summary>
    public NativeArgument(nuint instance)
    {
        Instance = instance;
    }

    public nuint Instance { get; }

    public void Dispose()
    {
        ObjectiveCRuntime.Release(Instance);
    }
}
#endif
