#if NET
using System;

namespace QuantumBinding.Utils;

/// <summary>Passes arrays of objects and of strings to Objective-C and back.</summary>
public static unsafe class NSArray
{
    private static readonly nuint ClassObject = ObjectiveCRuntime.GetClass("NSArray", ObjectiveCRuntime.FoundationPath);
    private static readonly nuint InitializeSelector = ObjectiveCRuntime.GetSelector("initWithObjects:count:");
    private static readonly nuint CountSelector = ObjectiveCRuntime.GetSelector("count");
    private static readonly nuint ItemSelector = ObjectiveCRuntime.GetSelector("objectAtIndex:");

    /// <summary>Makes a native array for the caller to release, zero for null.</summary>
    public static nuint Create(NSObject[] items)
    {
        if (items == null)
        {
            return 0;
        }

        var instances = new nuint[items.Length];
        NSObject.CopyInstances<NSObject>(items, instances);
        return Create(instances);
    }

    /// <summary>Makes a native array of strings for the caller to release, zero for null.</summary>
    public static nuint Create(string[] items)
    {
        if (items == null)
        {
            return 0;
        }

        var instances = Array.ConvertAll(items, NSString.Create);
        try
        {
            return Create(instances);
        }
        finally
        {
            foreach (var instance in instances)
            {
                ObjectiveCRuntime.Release(instance);
            }
        }
    }

    /// <summary>The items of a native array, null for zero. Of an array the caller owns they are the caller's too,
    /// and the array itself is released.</summary>
    public static T[] Read<T>(nuint array, bool isOwned, Func<nuint, bool, T> wrap)
    {
        if (array == 0)
        {
            return null;
        }

        var items = new T[(int)ObjectiveCRuntime.Send(array, CountSelector)];
        for (var i = 0; i < items.Length; i++)
        {
            var instance = ObjectiveCRuntime.Send(array, ItemSelector, (nuint)i);
            if (isOwned)
            {
                ObjectiveCRuntime.Retain(instance);
            }

            items[i] = wrap(instance, isOwned);
        }

        if (isOwned)
        {
            ObjectiveCRuntime.Release(array);
        }

        return items;
    }

    public static string[] ReadStrings(nuint array, bool isOwned)
    {
        return Read(array, isOwned, NSString.Read);
    }

    private static nuint Create(nuint[] instances)
    {
        // Objective-C would end the process.
        if (Array.IndexOf(instances, (nuint)0) >= 0)
        {
            throw new ArgumentException("An item of the array is null, and an NSArray cannot hold one.");
        }

        fixed (nuint* values = instances)
        {
            var instance = ObjectiveCRuntime.Allocate(ClassObject);
            return ObjectiveCRuntime.Send(instance, InitializeSelector, values, (nuint)instances.Length);
        }
    }
}
#endif
