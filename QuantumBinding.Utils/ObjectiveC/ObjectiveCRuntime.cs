#if NET
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace QuantumBinding.Utils;

/// <summary>The calls of the Objective-C runtime the generated bindings are made of.</summary>
public static unsafe class ObjectiveCRuntime
{
    public const string LibraryPath = "/usr/lib/libobjc.A.dylib";
    internal const string FoundationPath = "/System/Library/Frameworks/Foundation.framework/Foundation";

    /// <summary>The class of that name. The library that has it is loaded first: until then the runtime does not
    /// know the class.</summary>
    public static nuint GetClass(string name, string library)
    {
        NativeLibrary.Load(library);
        fixed (byte* text = Encoding.UTF8.GetBytes(name + '\0'))
        {
            var classObject = GetClass(text);
            return classObject != 0
                ? classObject
                : throw new TypeLoadException($"This system's {library} has no Objective-C class {name}.");
        }
    }

    public static nuint GetSelector(string name)
    {
        fixed (byte* text = Encoding.UTF8.GetBytes(name + '\0'))
        {
            return RegisterSelector(text);
        }
    }

    /// <summary>Makes an object of the class that still has to be sent an initializer.</summary>
    [DllImport(LibraryPath, EntryPoint = "objc_alloc", ExactSpelling = true)]
    public static extern nuint Allocate(nuint classObject);

    [DllImport(LibraryPath, EntryPoint = "objc_retain", ExactSpelling = true)]
    public static extern nuint Retain(nuint instance);

    [DllImport(LibraryPath, EntryPoint = "objc_release", ExactSpelling = true)]
    public static extern void Release(nuint instance);

    [DllImport(LibraryPath, EntryPoint = "objc_autoreleasePoolPush", ExactSpelling = true)]
    internal static extern nuint PushAutoreleasePool();

    [DllImport(LibraryPath, EntryPoint = "objc_autoreleasePoolPop", ExactSpelling = true)]
    internal static extern void PopAutoreleasePool(nuint pool);

    [DllImport(LibraryPath, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    internal static extern nuint Send(nuint receiver, nuint selector);

    [DllImport(LibraryPath, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    internal static extern nuint Send(nuint receiver, nuint selector, nuint argument);

    [DllImport(LibraryPath, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    internal static extern nuint Send(nuint receiver, nuint selector, void* values, nuint count);

    [DllImport(LibraryPath, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    internal static extern void Send(nuint receiver, nuint selector, void* destination, nuint location, nuint length);

    [DllImport(LibraryPath, EntryPoint = "objc_getClass", ExactSpelling = true)]
    private static extern nuint GetClass(byte* name);

    [DllImport(LibraryPath, EntryPoint = "sel_registerName", ExactSpelling = true)]
    private static extern nuint RegisterSelector(byte* name);
}
#endif
