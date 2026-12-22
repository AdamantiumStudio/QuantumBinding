#if NET
using System;

namespace QuantumBinding.Utils;

/// <summary>Bytes that an Objective-C library gives back.</summary>
public unsafe class NSData : NSObject
{
    private static readonly nuint BytesSelector = ObjectiveCRuntime.GetSelector("bytes");
    private static readonly nuint LengthSelector = ObjectiveCRuntime.GetSelector("length");

    public NSData(nuint instance, bool isOwned) : base(instance, isOwned)
    {
    }

    /// <summary>The bytes themselves, not a copy: they are there as long as the object is.</summary>
    public ReadOnlySpan<byte> Bytes => new(
        (void*)ObjectiveCRuntime.Send(NativePointer, BytesSelector),
        checked((int)ObjectiveCRuntime.Send(NativePointer, LengthSelector)));
}
#endif
