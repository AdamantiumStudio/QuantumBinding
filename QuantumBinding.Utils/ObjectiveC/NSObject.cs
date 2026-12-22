#if NET
using System;

namespace QuantumBinding.Utils;

/// <summary>An Objective-C object. One the caller owns lives until Dispose; any other lives as long as its owner or
/// the autorelease pool keeps it, or until Dispose after a Retain.</summary>
public class NSObject : IUnmanagedWrapper<nuint>, IDisposable
{
    private nuint instance;
    private bool isOwned;

    public NSObject(nuint instance, bool isOwned)
    {
        if (instance == 0)
        {
            throw new ArgumentException($"There is no native object: the library refused to make a {GetType().Name}.", nameof(instance));
        }

        this.instance = instance;
        this.isOwned = isOwned;
    }

    /// <summary>The object itself; a disposed one throws, for Objective-C would answer a call to nothing with nothing.</summary>
    public nuint NativePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(instance == 0, this);
            return instance;
        }
    }

    public nuint GetNativeValue() => NativePointer;

    /// <summary>Keeps the object alive until Dispose; one the caller already owns stays as it is.</summary>
    public void Retain()
    {
        if (!isOwned)
        {
            ObjectiveCRuntime.Retain(NativePointer);
            isOwned = true;
        }
    }

    public void Dispose()
    {
        if (isOwned)
        {
            ObjectiveCRuntime.Release(instance);
        }

        instance = 0;
        isOwned = false;
        GC.SuppressFinalize(this);
    }

    /// <summary>The native pointer of the object, zero for none.</summary>
    public static nuint GetInstance(NSObject source)
    {
        return source == null ? 0 : source.NativePointer;
    }

    public static void CopyInstances<T>(ReadOnlySpan<T> source, Span<nuint> destination) where T : NSObject
    {
        for (var i = 0; i < source.Length; i++)
        {
            destination[i] = GetInstance(source[i]);
        }
    }
}
#endif
