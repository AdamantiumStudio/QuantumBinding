using System.Collections.Frozen;
using System.Collections.Generic;
using QuantumBinding.Clang;
using QuantumBinding.Generator.Types;

namespace QuantumBinding.Generator.Utils;

internal static class ObjectiveCTypeUtils
{
    /// <summary>The class every object derives from, which <c>id</c> stands for.</summary>
    internal const string RootClassName = "NSObject";

    internal const string ErrorClassName = "NSError";

    /// <summary>The classes QuantumBinding.Utils has, which every module uses as they are.</summary>
    internal static readonly FrozenSet<string> UtilsClassNames =
        new[] { RootClassName, ErrorClassName, "NSURL", "NSData" }.ToFrozenSet();

    /// <summary>The type of a pointer to an object: a string, an array or an object of its class or protocol.</summary>
    internal static BindingType GetObjectType(this QBType type)
    {
        if (type.Kind != CXTypeKind.CXType_ObjCObjectPointer)
        {
            return new ObjectType(RootClassName);
        }

        var pointee = type.GetPointeeType();
        if (pointee.Type_getNumObjCProtocolRefs() > 0)
        {
            return new ObjectType(pointee.Type_getObjCProtocolDecl(0).GetCursorSpelling().ToString());
        }

        var className = GetClassName(pointee);
        return className switch
        {
            "NSString" => new ObjectStringType(),
            "NSArray" => new ObjectArrayType(GetElementType(pointee)),
            "id" => new ObjectType(RootClassName),
            _ => new ObjectType(className)
        };
    }

    /// <summary>The type of a block: what it is called with. What it returns is not read.</summary>
    internal static BindingType GetBlockType(this QBType type)
    {
        var function = type.GetPointeeType();
        var argumentTypes = new List<BindingType>();
        for (uint i = 0; i < (uint)function.GetNumArgTypes(); i++)
        {
            argumentTypes.Add(function.GetArgType(i).GetBindingType());
        }

        return new BlockType(argumentTypes);
    }

    private static string GetClassName(QBType type)
    {
        var baseType = type.Kind == CXTypeKind.CXType_ObjCObject ? type.Type_getObjCObjectBaseType() : type;
        return ClangUtils.NormalizeTypeName(baseType.GetTypeSpelling().ToString());
    }

    private static BindingType GetElementType(QBType array)
    {
        return array.Type_getNumObjCTypeArgs() > 0
            ? array.Type_getObjCTypeArg(0).GetBindingType()
            : new ObjectType(RootClassName);
    }
}
