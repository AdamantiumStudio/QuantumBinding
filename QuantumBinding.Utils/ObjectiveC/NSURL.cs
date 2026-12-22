#if NET
using System;

namespace QuantumBinding.Utils;

/// <summary>The address of a file or of another resource.</summary>
public class NSURL : NSObject
{
    private static readonly nuint ClassObject = ObjectiveCRuntime.GetClass("NSURL", ObjectiveCRuntime.FoundationPath);
    private static readonly nuint InitializeSelector = ObjectiveCRuntime.GetSelector("initFileURLWithPath:");
    private static readonly nuint PathSelector = ObjectiveCRuntime.GetSelector("path");

    public NSURL(nuint instance, bool isOwned) : base(instance, isOwned)
    {
    }

    /// <summary>Makes the address of the file or folder at the path.</summary>
    public NSURL(string path) : base(CreateInstance(path), true)
    {
    }

    public string Path => NSString.Read(ObjectiveCRuntime.Send(NativePointer, PathSelector), false);

    private static nuint CreateInstance(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using var text = new NativeArgument(NSString.Create(path));
        return ObjectiveCRuntime.Send(ObjectiveCRuntime.Allocate(ClassObject), InitializeSelector, text.Instance);
    }
}
#endif
