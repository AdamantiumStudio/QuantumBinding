#if NET
namespace QuantumBinding.Utils;

/// <summary>Releases, when disposed, what Objective-C autoreleased on this thread since the pool was made.</summary>
public ref struct AutoreleasePool
{
    private nuint pool;

    private AutoreleasePool(nuint pool)
    {
        this.pool = pool;
    }

    public static AutoreleasePool Create()
    {
        return new AutoreleasePool(ObjectiveCRuntime.PushAutoreleasePool());
    }

    public void Dispose()
    {
        if (pool != 0)
        {
            ObjectiveCRuntime.PopAutoreleasePool(pool);
            pool = 0;
        }
    }
}
#endif
