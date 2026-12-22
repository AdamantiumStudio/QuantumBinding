using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.Types;

namespace QuantumBinding.Generator.Utils;

/// <summary>What a pointer in an Objective-C call points to.</summary>
internal static class ObjectiveCPointers
{
    /// <summary>Whether the pointer is only an address: to void, to another pointer, or to a type whose content the
    /// headers do not give.</summary>
    internal static bool IsUntyped(this PointerType pointer)
    {
        return pointer.Pointee switch
        {
            BuiltinType builtin => builtin.Type == PrimitiveType.Void,
            // A pointer to a custom type carries that type's declaration, in Objective-C as in C.
            CustomType => pointer.Declaration is null or Class { Fields.Count: 0 },
            ObjectType => false,
            _ => true
        };
    }

    /// <summary>Whether the pointer is to characters.</summary>
    internal static bool IsText(this PointerType pointer)
    {
        return pointer.Pointee is BuiltinType { Type: PrimitiveType.SChar or PrimitiveType.Char or PrimitiveType.Sbyte };
    }

    /// <summary>Whether the callee only reads what the pointer points to.</summary>
    internal static bool IsInput(this PointerType pointer)
    {
        return pointer.IsConst || pointer.Pointee.IsConst;
    }

    /// <summary>Whether the pointer is to a place where the callee puts an object.</summary>
    internal static bool IsObjectOutput(this PointerType pointer)
    {
        return pointer.Pointee is ObjectType && !pointer.IsInput();
    }
}
