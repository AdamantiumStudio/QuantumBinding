#if NET
using System;
using System.Runtime.InteropServices;

namespace QuantumBinding.Utils;

/// <summary>An Objective-C block that calls a delegate and keeps it alive as long as native code keeps the block.</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct Block
{
    // The block says that it has the copy and dispose functions of its descriptor.
    private const int HasCopyDispose = 1 << 25;
    private const string SystemLibraryPath = "/usr/lib/libSystem.B.dylib";

    private static readonly nuint StackBlockClass =
        (nuint)NativeLibrary.GetExport(NativeLibrary.Load(SystemLibraryPath), "_NSConcreteStackBlock");
    private static readonly BlockDescriptor* SharedDescriptor = CreateDescriptor();

    private nuint classObject;
    private int flags;
    private int reserved;
    private nuint invoker;
    private BlockDescriptor* descriptor;
    private nint callbackHandle;

    /// <summary>Makes a block for the caller to release, zero for no callback. The invoker is the unmanaged function
    /// that native code calls the block through.</summary>
    public static nuint Create(Delegate callback, nuint invoker)
    {
        if (callback == null)
        {
            return 0;
        }

        var block = new Block
        {
            classObject = StackBlockClass,
            flags = HasCopyDispose,
            invoker = invoker,
            descriptor = SharedDescriptor,
            callbackHandle = GCHandle.ToIntPtr(GCHandle.Alloc(callback))
        };
        return CopyToHeap(&block);
    }

    public static T GetCallback<T>(nuint block) where T : Delegate
    {
        return (T)GCHandle.FromIntPtr(((Block*)block)->callbackHandle).Target;
    }

    private static BlockDescriptor* CreateDescriptor()
    {
        var descriptor = (BlockDescriptor*)NativeMemory.AllocZeroed((nuint)sizeof(BlockDescriptor));
        descriptor->Size = (nuint)sizeof(Block);
        descriptor->Copy = &KeepCallback;
        descriptor->Dispose = &FreeCallback;
        return descriptor;
    }

    // Runs once, when the block moves to the heap with its handle; later copies only count references.
    [UnmanagedCallersOnly]
    private static void KeepCallback(nuint destination, nuint source)
    {
    }

    [UnmanagedCallersOnly]
    private static void FreeCallback(nuint block)
    {
        GCHandle.FromIntPtr(((Block*)block)->callbackHandle).Free();
    }

    [DllImport(SystemLibraryPath, EntryPoint = "_Block_copy", ExactSpelling = true)]
    private static extern nuint CopyToHeap(Block* block);
}
#endif
