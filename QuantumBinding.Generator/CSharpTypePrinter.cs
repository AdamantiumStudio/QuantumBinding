using System.Collections.Generic;
using System.Linq;
using System.Text;
using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.CodeGeneration;
using QuantumBinding.Generator.Types;
using Delegate = QuantumBinding.Generator.AST.Delegate;

namespace QuantumBinding.Generator;

public class CSharpTypePrinter : TypePrinter
{
    public const string IntPtr = "IntPtr";
    public const string VoidPointer = "void*";
    public const string NullPointer = "null";
    public const string ObjectType = "object";
    public const string PointerOperator = "*";
    public const string DoublePointerOperator = "**";
    public const string NullableOperator = "?";
    public const string ReadOnlyMemoryName = "System.ReadOnlyMemory";
    public const string SpanType = "System.Span";
    public const string ReadOnlySpanType = "System.ReadOnlySpan";

    public CSharpTypePrinter(BindingOptions options) : base(options)
    {
        PushMarshalType(MarshalTypes.NativeParameter);
    }

    public override TypePrinterResult VisitArrayType(ArrayType array)
    {
        if (array.IsConstArray)
        {
            string attribute = "";
            if (array.ElementType.TryGetClass(out Class @class))
            {
                if (@class.IsSimpleType)
                {
                    if (MarshalType is MarshalTypes.MethodParameter)
                    {
                        return Result($"{@class.UnderlyingNativeType}", "", attribute,
                            wrapperType: ReadOnlySpanType);
                    }

                    if (MarshalType is MarshalTypes.NativeParameter)
                    {
                        return Result($"{@class.UnderlyingNativeType}", PointerOperator, attribute);
                    }
                }
            }

            if (array.ElementType.IsPointer())
            {
                var pointer = array.ElementType as PointerType;
                if (pointer.TryGetClass(out Class ptr))
                {
                    return Result($"{ptr.Name}", PointerOperator, attribute);
                }

                if (pointer.IsPointerToCustomType(out var custom))
                {
                    var decl = array.Declaration as Class;
                    if (MarshalType is MarshalTypes.Property or MarshalTypes.WrappedProperty &&
                        decl?.LinkedTo != null)
                    {
                        return Module.TargetRuntime == TargetRuntime.Net8Plus
                            ? Result($"{decl.LinkedTo.Name}", "", attribute, wrapperType: ReadOnlyMemoryName)
                            : Result($"{decl.LinkedTo.Name}", "[]", attribute);
                    }

                    return Result($"{custom.Name}", PointerOperator, attribute);
                }
            }

            array.ElementType.Declaration = array.Declaration;
            var result = array.ElementType.Visit(this);

            if ((array.ElementType.CanConvertToFixedArray() || array.ElementType.IsEnum()) &&
                MarshalType == MarshalTypes.NativeField)
            {
                return Result($"unsafe fixed {result}", parameterSuffix: $"[{array.Size}]");
            }

            //If a parameter type could be converted to string, and we are generating a type for Wrapper Property or Method parameter,
            // then it should be mapped to string
            if (array.ElementType.CanConvertToString() &&
                MarshalType is MarshalTypes.WrappedProperty or MarshalTypes.MethodParameter or MarshalTypes.SkipParamModifiers)
            {
                return Result($"string", "", attribute);
            }

            if (MarshalType is MarshalTypes.DelegateParameter 
                or MarshalTypes.DelegateType
                or MarshalTypes.SkipParamTypes
                or MarshalTypes.SkipParamTypesAndModifiers)
            {
                return Result($"{result}", "[]");
            }

            return MarshalType switch
            {
                MarshalTypes.SkipParamModifiers or MarshalTypes.MethodParameter => Parameter.ParameterKind switch
                {
                    ParameterKind.Out => Result($"{result}", "[]"),
                    ParameterKind.Ref => Result($"{result}", "", wrapperType: SpanType),
                    _ => Result($"{result}", "", wrapperType: ReadOnlySpanType)
                },
                MarshalTypes.Property or MarshalTypes.WrappedProperty => 
                    Module.TargetRuntime == TargetRuntime.Net8Plus ? 
                        Result($"{result}", "", attribute, wrapperType: ReadOnlyMemoryName) : 
                        Result($"{result}", "[]", attribute),
                    
                _ => Result($"{result}", PointerOperator, attribute)
            };
        }

        if (array.SizeType == ArraySizeType.Incomplete && array.IsConst)
        {
            if (MarshalType is MarshalTypes.NativeParameter or MarshalTypes.NativeField)
            {
                if (array.ElementType.IsAnsiString())
                {
                    return Result("sbyte");
                }

                if (array.ElementType.IsUnicodeString())
                {
                    return Result("char");
                }
            }

            return Result("string", "", "");
        }

        array.ElementType.Declaration = array.Declaration;
        var visitResult = array.ElementType.Visit(this).ToString();

        switch (MarshalType)
        {
            case MarshalTypes.DelegateParameter 
                or MarshalTypes.DelegateType
                or MarshalTypes.SkipParamTypes 
                or MarshalTypes.SkipParamTypesAndModifiers:
                return Result($"{visitResult}", "[]");
            case MarshalTypes.MethodParameter:
            case MarshalTypes.SkipParamModifiers:
                if (visitResult == "void")
                {
                    visitResult = PrimitiveType.Nuint.GetDisplayName();
                }
                return Parameter.ParameterKind switch
                {
                    ParameterKind.Out => Result($"{visitResult}", "[]"),
                    ParameterKind.Ref => Result($"{visitResult}", "", wrapperType: SpanType),
                    _ => Result($"{visitResult}", "", wrapperType: ReadOnlySpanType)
                };
            case MarshalTypes.Property:
            case MarshalTypes.WrappedProperty:
                if (visitResult == "void")
                {
                    visitResult = PrimitiveType.Nuint.GetDisplayName();
                }
                return Module.TargetRuntime == TargetRuntime.Net8Plus
                    ? Result($"{visitResult}", "", wrapperType: ReadOnlyMemoryName)
                    : Result($"{visitResult}", "[]");
            default:
                return Result($"{visitResult}", "[]");
        }
    }

    public override TypePrinterResult VisitPointerType(PointerType pointer)
    {
        var pointerDepth = pointer.GetDepth();
        TypePrinterResult result = null;
            
        var depth = pointerDepth;
        if (pointerDepth > 1 && Parameter is { ParameterKind: ParameterKind.Out } /*&& MarshalType != MarshalTypes.NativeParameter*/)
        {
            depth--;
        }

        switch (MarshalType)
        {
            case MarshalTypes.NativeField:
            case MarshalTypes.NativeParameter:
            case MarshalTypes.NativeReturnType:
            case MarshalTypes.DelegateType:
            case MarshalTypes.DelegateParameter:
                switch (pointer)
                {
                    case not null when pointer.IsAnsiString():
                        result = Result("sbyte", TextGenerator.GetPointerString(pointerDepth));
                        break;
                    case not null when pointer.IsUnicodeString():
                        result = Result("char", TextGenerator.GetPointerString(pointerDepth));
                        break;
                    case not null when pointer.IsStringArray(out var isUnicode):
                        result = Result(isUnicode ? "char" : "sbyte", DoublePointerOperator);
                        break;
                    case not null when pointer.IsPointerToVoid(out _) || pointer.IsPointerToObject():
                    {
                        result = Result("void", TextGenerator.GetPointerString(depth));
                    }
                        break;
                    case not null when pointer.IsPointerToIntPtr():
                        result = Result(IntPtr);
                        break;
                    case not null when pointer.IsDoublePointer() || pointer.IsTriplePointer():
                    {
                        var pointee = pointer.Pointee as PointerType;
                        pointee.Declaration = pointer.Declaration;
                        var printedType = pointee.Visit(this);

                        result = Result(printedType.Type, TextGenerator.GetPointerString(depth));
                    }
                        break;
                    case not null when pointer.IsPointerToArray(out var arrayType, out var depthCount):
                    {
                        pointer.Pointee.Declaration = pointer.Declaration;
                        var printedType = pointer.Pointee.Visit(this);

                        result = Result($"{printedType.Type}", TextGenerator.GetPointerString(depthCount));
                    }
                        break;
                    case not null when pointer.IsPointerToStructOrUnion() ||
                                       pointer.IsPointerToBuiltInType(out var primitive):
                    {
                        // To correctly visit pointee, we need to copy Declaration from pointer
                        pointer.Pointee.Declaration = pointer.Declaration;
                        var printedType = pointer.Pointee.Visit(this);
                        result = Result($"{printedType.Type}", TextGenerator.GetPointerString(depth));
                    }
                        break;
                    case not null when pointer.IsPointerToEnum() || pointer.IsPointerToArrayOfEnums():
                        pointer.TryGetEnum(out var @enum);
                        result = Result($"{@enum.Name}", TextGenerator.GetPointerString(depth));
                        break;
                    case not null when pointer.IsSimpleType():
                        pointer.Pointee.Declaration = pointer.Declaration;
                        var simpleTypeResult = pointer.Pointee.Visit(this);
                        result = Result(simpleTypeResult.Type, TextGenerator.GetPointerString(depth));
                        break;
                    case not null when pointer.IsPointerToClass(out var @classDecl) &&
                                       @classDecl.NativeStruct != null:
                        result = Result(@classDecl.NativeStruct.Name, TextGenerator.GetPointerString(depth));
                        break;
                    default:
                        result = pointer.Pointee.Visit(this);
                        if (result.Type != "nuint")
                            result = Result(result.Type, TextGenerator.GetPointerString(depth));
                        break;
                }
                break;
            case MarshalTypes.MethodParameter:
            case MarshalTypes.SkipParamModifiers:
            case MarshalTypes.Property:
            case MarshalTypes.WrappedProperty:
            {
                switch (pointer)
                {
                    case not null when pointer.IsAnsiString() || pointer.IsUnicodeString():
                        result = Result("string");
                        break;
                    case not null when pointer.IsStringArray():
                        if (MarshalType is MarshalTypes.MethodParameter or MarshalTypes.SkipParamModifiers)
                        {
                            result = Parameter.ParameterKind switch
                            {
                                ParameterKind.Out => Result($"string", "[]"),
                                ParameterKind.Ref => Module.TargetRuntime == TargetRuntime.Net8Plus
                                    ? Result($"string", "", wrapperType: SpanType)
                                    : Result($"string", "[]"),
                                _ => Module.TargetRuntime == TargetRuntime.Net8Plus
                                    ? Result($"string", "", wrapperType: ReadOnlySpanType)
                                    : Result($"string", "[]")
                            };
                        }
                        else
                        {
                            result = Module.TargetRuntime == TargetRuntime.Net8Plus
                                ? Result("string", "", wrapperType: ReadOnlyMemoryName)
                                : Result("string", "[]");
                        }
                        break;
                    case not null when pointer.IsPointerToObject():
                        result = Result("object");
                        break;
                    case not null when pointer.IsPointerToVoid(out _):
                        result = Result("nuint");
                        break;
                    case not null when pointer.IsPointerToIntPtr():
                        result = Result(IntPtr);
                        break;
                    case not null when pointer.IsPointerToArray(out var arrayType, out var depthCount):
                        pointer.Pointee.Declaration = pointer.Declaration;
                        result = pointer.Pointee.Visit(this);
                        break;
                    case not null when pointer.IsPointerToBuiltInType(out var primitiveType) ||
                                       pointer.IsPointerToSimpleType() ||
                                       pointer.IsPointerToEnum():
                        pointer.Pointee.Declaration = pointer.Declaration;
                        result = pointer.Pointee.Visit(this);
                        if (MarshalType is MarshalTypes.WrappedProperty)
                        {
                            result.TypeSuffix = NullableOperator;
                        }
                        break;
                    case not null when pointer.IsDoublePointer():
                    {
                        var pointee = pointer.Pointee as PointerType;
                        pointee.Declaration = pointer.Declaration;
                        var printedResult = pointer.Pointee.Visit(this);

                        if (Parameter is { ParameterKind: ParameterKind.Out })
                        {
                            result = pointee.IsPointerToStructOrUnion()
                                ? Result(printedResult.Type)
                                : Result(PrimitiveType.Nuint.GetDisplayName()); //Result(printedResult.Type, PointerOperator);
                        }
                        else
                        {
                            result = pointee.IsPointerToBuiltInType(out var primitive)
                                ? Result(PrimitiveType.Nuint.GetDisplayName())//Result(printedResult.Type, TextGenerator.GetPointerString(pointerDepth))
                                : Result(printedResult.Type);
                        }
                    }
                        break;
                    case not null when pointer.IsPointerToCustomType(out var customType):
                        customType.Declaration = pointer.Declaration;
                        result = customType.Visit(this);
                        break;
                    default:
                        result = pointer.Pointee.Visit(this);
                        break;
                }
            }
                break;
        }

        return result;
    }

    public override TypePrinterResult VisitBuiltinType(BuiltinType builtin)
    {
        switch (builtin.Type)
        {
            case PrimitiveType.Bool:
                if (MarshalType == MarshalTypes.NativeField)
                {
                    return "byte";
                }

                return "bool";
            case PrimitiveType.Bool32:
                if (MarshalType == MarshalTypes.NativeField)
                {
                    return "uint";
                }

                return "bool";
            case PrimitiveType.Char:
            case PrimitiveType.UChar:
                if (Module.CharAsBoolForMethods &&
                    MarshalType is MarshalTypes.NativeParameter 
                        or MarshalTypes.MethodParameter 
                        or MarshalTypes.SkipParamModifiers
                        or MarshalTypes.DelegateType 
                        or MarshalTypes.DelegateParameter)
                {
                    return "bool";
                }

                return "byte";
            case PrimitiveType.Byte:
                return "byte";
            case PrimitiveType.Sbyte:
                return "sbyte";
            case PrimitiveType.SChar:
                if (Module.CharAsBoolForMethods &&
                    MarshalType is MarshalTypes.NativeParameter 
                        or MarshalTypes.MethodParameter 
                        or MarshalTypes.SkipParamModifiers
                        or MarshalTypes.DelegateType 
                        or MarshalTypes.DelegateParameter)
                {
                    return "bool";
                }

                return "sbyte";
            case PrimitiveType.WideChar:
                return "char";
            case PrimitiveType.UInt16:
                return "ushort";
            case PrimitiveType.Int16:
                return "short";
            case PrimitiveType.Float:
                return "float";
            case PrimitiveType.Double:
                return "double";
            case PrimitiveType.Int32:
                return "int";
            case PrimitiveType.UInt32:
                return "uint";
            case PrimitiveType.Decimal:
                return "decimal";
            case PrimitiveType.Int64:
                return "long";
            case PrimitiveType.UInt64:
                return "ulong";
            case PrimitiveType.Null:
            case PrimitiveType.IntPtr:
                return "System.IntPtr";
            case PrimitiveType.Void:
                return "void";
            case PrimitiveType.String:
                return "string";
            case PrimitiveType.Nuint:
                return builtin.Type.GetDisplayName();
            default:
                return "Unknown";
        }
    }

    public override TypePrinterResult VisitCustomType(CustomType customType)
    {
        if (customType.TryGetClass(out Class @class))
        {
            if (@class.IsSimpleType)
            {
                return Options.PodTypesAsSimpleTypes
                    ? @class.UnderlyingNativeType.Visit(this)
                    : Result(@class.Name);
            }

            if (MarshalType is MarshalTypes.NativeField or
                MarshalTypes.NativeParameter or
                MarshalTypes.DelegateType or
                MarshalTypes.DelegateParameter or
                MarshalTypes.NativeReturnType)
            {
                if (@class.ClassType is ClassType.Struct or ClassType.Union)
                {
                    return Result(@class.Name);
                }

                if (@class.NativeStruct != null)
                {
                    return Result(@class.NativeStruct.Name);
                }
            }

            if (MarshalType is MarshalTypes.WrappedProperty)
            {
                if (@class.LinkedTo != null)
                {
                    return Result(@class.LinkedTo.Name);
                }
            }

            return Result(@class.Name);
        }

        if (customType.TryGetDelegate(out Delegate @delegate))
        {
            return Result("nuint"); 
        }

        if (customType.TryGetEnum(out Enumeration @enum))
        {
            return @enum.Name;
        }

        return customType.IsInSystemHeader switch
        {
            true when MarshalType == MarshalTypes.WrappedProperty => Result("nuint"),
            true when MarshalType == MarshalTypes.NativeField => Result("nuint"),
            _ => customType.Name
        };
    }

    public override TypePrinterResult VisitDelegateType(DelegateType delegateType)
    {
        TypePrinterResult result;
        if (delegateType.Declaration is Delegate @delegate)
        {
            PushMarshalType(MarshalTypes.DelegateType);
            result = VisitParameters(@delegate.Parameters);
            var returnType = @delegate.ReturnType.Visit(this);
            PopMarshalType();
            result.Type = $"{result.Type}, {returnType.Type}";
        }
        else
        {
            PushMarshalType(MarshalTypes.DelegateType);
            result = VisitParameters(delegateType.Parameters);
            PopMarshalType();
        }

        if (Module.GeneratorMode == GeneratorMode.Compatible)
        {
            result.Type = $"void*";
        }
        else
        {
            result.Type = $"delegate* unmanaged<{result.Type}>";
        }

        return result;
    }

    public override TypePrinterResult VisitDependentNameType(DependentNameType dependentNameType)
    {
        return dependentNameType.Identifier;
    }

    public override TypePrinterResult VisitDispatchTableType(DispatchTableType dispatchTableType)
    {
        return dispatchTableType.Declaration.FullName;
    }

    public override TypePrinterResult VisitObjectType(ObjectType objectType)
    {
        return IsNativeType ? "nuint" : objectType.Declaration.FullName;
    }

    public override TypePrinterResult VisitObjectStringType(ObjectStringType objectStringType)
    {
        return IsNativeType ? "nuint" : "string";
    }

    public override TypePrinterResult VisitObjectArrayType(ObjectArrayType objectArrayType)
    {
        return IsNativeType ? "nuint" : $"{objectArrayType.ElementType.Visit(this)}[]";
    }

    public override TypePrinterResult VisitBlockType(BlockType blockType)
    {
        if (IsNativeType)
        {
            return "nuint";
        }

        var arguments = string.Join(", ", blockType.ArgumentTypes.Select(argumentType => argumentType.Visit(this)));
        return arguments.Length == 0 ? "System.Action" : $"System.Action<{arguments}>";
    }

    public override TypePrinterResult VisitVectorType(VectorType vectorType)
    {
        // A struct of these goes in the registers C passes it in, which one of numbers would not.
        return $"System.Runtime.Intrinsics.Vector{vectorType.Size * 8}<{vectorType.ElementType.Visit(this)}>";
    }

    /// <summary>Whether the type is printed as the native side sees it.</summary>
    protected bool IsNativeType => MarshalType is MarshalTypes.NativeField
        or MarshalTypes.NativeParameter
        or MarshalTypes.NativeReturnType
        or MarshalTypes.DelegateType
        or MarshalTypes.DelegateParameter;

    public override TypePrinterResult VisitDispatchTable(DispatchTable dispatchTable)
    {
        var sb = new StringBuilder();
        sb.Append($"{dispatchTable.Name}");
        
        return sb.ToString();
    }

    public override TypePrinterResult VisitParameters(IEnumerable<Parameter> @params, MarshalTypes marshalType,
        bool isExtensionMethod = false)
    {
        PushMarshalType(marshalType);
        var paramsList = VisitParameters(@params, isExtensionMethod);
        PopMarshalType();
        return paramsList;
    }

    private TypePrinterResult VisitParameters(IEnumerable<Parameter> @params, bool isExtensionMethod = false)
    {
        List<string> paramsList = new List<string>();
        var parameters = @params as Parameter[] ?? @params.ToArray();
        foreach (var parameter in parameters)
        {
            PushParameter(parameter);
            var result = parameter.Visit(this);

            if (parameter.Index == 0 && isExtensionMethod)
            {
                result.ParameterModifier = "this";
            }

            paramsList.Add(result.ToString());
            PopParameter();
        }

        return string.Join(", ", paramsList);
    }

    public override TypePrinterResult VisitParameter(Parameter parameter)
    {
        Parameter currentParameter = parameter;
        if (parameter.IsOverload && MarshalType == MarshalTypes.NativeFunctionCall)
        {
            currentParameter = parameter.OriginalParameter;
            PushParameter(parameter.OriginalParameter);
        }
        else
        {
            PushParameter(currentParameter);
        }
        
        var hasModifier = ContainsModifiers(currentParameter, out var attribute, out var modifier);
        TypePrinterResult result;
        switch (MarshalType)
        {
            case MarshalTypes.SkipParamTypesAndModifiers:
                return parameter.Name;
            case MarshalTypes.SkipParamTypes or MarshalTypes.NativeFunctionCall:
                result = parameter.Name;
                attribute = string.Empty;
                break;
            default:
            {
                result = currentParameter.Type.Visit(this);

                if (currentParameter.Type.Declaration is Class { IsSimpleType: false } decl)
                {
                    // Will always write full namespaces for structs and classes to avoid various collisions
                    var fullTypeName = $"{decl.Namespace}.{result.Type}";
                    switch (decl.ClassType)
                    {
                        case ClassType.Class:
                            if (IsNativeMarshalType(MarshalType) &&
                                !string.IsNullOrEmpty(decl.NativeStruct.Namespace))
                            {
                                result.Type = $"{decl.NativeStruct.Namespace}.{result.Type}";
                            }
                            else
                            {
                                result.Type = fullTypeName;
                            }

                            break;
                        case ClassType.Struct:
                        case ClassType.Union:
                            if (IsNativeMarshalType(MarshalType) || MarshalType is MarshalTypes.MethodParameter or MarshalTypes.SkipParamModifiers)
                            {
                                result.Type = fullTypeName;
                            }

                            break;
                    }
                }

                if (currentParameter.ParameterKind is ParameterKind.Out or ParameterKind.Ref &&
                    currentParameter.Type.IsPointerToBuiltInType(out var prim))
                {
                    result.TypeSuffix = string.Empty;
                }

                // if (parameter.ParameterKind == ParameterKind.Out && 
                //     !parameter.Type.IsPointerToArray(out var arrayType, out var depthCount) &&
                //     !parameter.Type.IsPurePointer())
                // {
                //     result.TypeSuffix = string.Empty;
                // }

                if (MarshalType == MarshalTypes.DelegateType)
                {
                    result.ParameterName = string.Empty;
                }
                else if (MarshalType != MarshalTypes.DelegateType &&
                         currentParameter.ParameterKind == ParameterKind.Ref
                         && !currentParameter.Type.IsPointer())
                {
                    result.ParameterName = parameter.Name;
                }
                else
                {
                    result.ParameterName = parameter.Name;
                }

                break;
            }
        }

        if (parameter.HasDefaultValue && MarshalType == MarshalTypes.MethodParameter)
        {
            result.ParameterName += $" = {parameter.DefaultValue}";
        }

        if (Parameter.ParameterKind == ParameterKind.Ref)
        {
            /*if (MarshalType is MarshalTypes.NativeParameter)
            {
                hasModifier = false;
            }
            else*/ if(currentParameter.Type.IsPointerToArray())
            {
                hasModifier = false;
            }
        }

        if (hasModifier)
        {
            if (!string.IsNullOrEmpty(result.Attribute))
            {
                result.Attribute = attribute;
            }

            if (!string.IsNullOrEmpty(modifier) && MarshalType != MarshalTypes.SkipParamModifiers)
            {
                result.ParameterModifier = modifier;
            }
        }
            
        PopParameter();

        return result;
    }

    public override TypePrinterResult VisitEnum(Enumeration enumeration)
    {
        return
            $"{GetAccessSpecifier(enumeration.AccessSpecifier)} enum {enumeration.Name} : {enumeration.InheritanceType}";
    }

    public override TypePrinterResult VisitEnumItem(EnumerationItem item)
    {
        return $"{item.Name} = {item.Value}";
    }

    public override TypePrinterResult VisitGlobalUsings(GlobalUsings globalUsings)
    {
        var sb = new StringBuilder();
        foreach (var usingItem in globalUsings.Usings)
        {
            sb.AppendLine(usingItem.Visit(this).ToString());
        }
        return sb.ToString();
    }

    public override TypePrinterResult VisitGlobalUsingItem(GlobalUsingItem item)
    {
        return $"global using {item.Alias.FullName} = {item.Source.FullName}";
    }

    public override TypePrinterResult VisitClass(Class @class)
    {
        var builder = new StringBuilder();

        builder.Append($"{GetAccessSpecifier(@class.AccessSpecifier)} unsafe ");
        builder.Append("partial ");
        builder.Append(@class.ClassType is ClassType.Union or ClassType.Struct ? "struct " : "class ");
        builder.Append($"{@class.Name}");

        return builder.ToString();
    }

    public override TypePrinterResult VisitInterface(Interface @interface)
    {
        return $"interface {@interface.Name}";
    }

    public TypePrinterResult VisitClassExtension(Class @class)
    {
        return $"extension {@class.Name}Extension";
    }

    public override TypePrinterResult VisitField(Field field)
    {
        if (field == null) return string.Empty;
        if (field.Type == null)
        {
            string result = string.Empty;
            if (MarshalType != MarshalTypes.MethodParameter && MarshalType != MarshalTypes.SkipParamTypesAndModifiers)
            {
                result = $"{GetAccessSpecifier(field.AccessSpecifier)} ";
            }

            return result += field.Name;
        }

        var builder = new StringBuilder();
        PushField(field);
        var fieldResult = field.Type.Visit(this);
        if (field.Type.IsPointerToStructOrUnion())
        {
            fieldResult = $"{field.Type.Declaration.InteropNamespace}.{fieldResult}";
        }
        else if (field.Class is { ClassType: ClassType.Class } owner &&
                 field.Type.Declaration is Class { ClassType: ClassType.Struct or ClassType.Union } native &&
                 native.Name == owner.Name && native.Owner != null)
        {
            fieldResult = $"{native.InteropNamespace}.{fieldResult}";
        }
        PopField();
        if (MarshalType != MarshalTypes.MethodParameter && MarshalType != MarshalTypes.SkipParamTypesAndModifiers)
        {
            builder.Append($"{GetAccessSpecifier(field.AccessSpecifier)} ");
        }

        if (MarshalType == MarshalTypes.SkipParamTypesAndModifiers)
        {
            return fieldResult;
        }

        builder.Append($"{fieldResult} ");
        builder.Append($"{field.Name}");
        if (!string.IsNullOrEmpty(fieldResult.ParameterSuffix))
        {
            builder.Append(fieldResult.ParameterSuffix);
        }

        return Result(builder.ToString(), "", fieldResult.Attribute);
    }

    public override TypePrinterResult VisitProperty(Property property)
    {
        StringBuilder builder = new StringBuilder();
        var type = property.Type.Visit(this);
        builder.Append($"{type} {property.Name}");
        return builder.ToString();
    }

    public override TypePrinterResult VisitFunction(Function function)
    {
        StringBuilder builder = new StringBuilder();

        builder.Append(
            $"{function.ReturnType.Visit(this)} {function.Name}({VisitParameters(function.Parameters)})");
        return Result(builder.ToString());
    }

    public override TypePrinterResult VisitDelegate(Delegate @delegate)
    {
        StringBuilder builder = new StringBuilder();

        builder.Append(
            $"{@delegate.ReturnType.Visit(this)} {@delegate.Name}({VisitParameters(@delegate.Parameters)})");
        return Result(builder.ToString());
    }

    public override TypePrinterResult VisitMethod(Method method)
    {
        StringBuilder builder = new StringBuilder();
        builder.Append($"{GetAccessSpecifier(method.AccessSpecifier)}");
        if (method.IsStatic || method.IsExtensionMethod)
        {
            builder.Append(" static");
        }

        return
            $"{builder} {method.ReturnType.Visit(this)} {method.Name}({VisitParameters(method.Parameters, MarshalTypes.MethodParameter, method.IsExtensionMethod)})";
    }

    public string GetAccessSpecifier(AccessSpecifier? accessSpecifier)
    {
        return accessSpecifier == null
            ? AccessSpecifier.Public.ToString().ToLower()
            : accessSpecifier.Value.ToString().ToLower();
    }

    private bool ContainsModifiers(Parameter param, out string attribute, out string modifier)
    {
        modifier = string.Empty;
        attribute = string.Empty;

        if (param.ParameterKind == ParameterKind.Readonly &&
            MarshalType is MarshalTypes.NativeParameter or MarshalTypes.SkipParamTypes)
        {
            return false;
        }

        if (MarshalType is MarshalTypes.MethodParameter && param.ParameterKind == ParameterKind.In)
            return false;
            
        if (MarshalType is MarshalTypes.SkipParamModifiers)
            return false;

        if (MarshalType is MarshalTypes.NativeParameter 
            or MarshalTypes.SkipParamTypes 
            or MarshalTypes.DelegateType
            or MarshalTypes.DelegateParameter)
        {
            uint depth = 0;
            if (param.Type is PointerType pointerType)
            {
                depth = pointerType.GetDepth();
            }
            
            if (param.ParameterKind is ParameterKind.Ref or ParameterKind.Out && param.Type.IsPointerToBuiltInType(out var type))
            {
                modifier = "ref";
                if (param.ParameterKind is ParameterKind.Out)
                {
                    modifier = "out";
                }
                return true;
            }

            if (param.ParameterKind == ParameterKind.Out && /*(param.Type.IsPointerToVoid(out var depth) &&*/ depth > 1)
            {
                modifier = "out";
                return true;
            }

            return false;
        }

        if (MarshalType == MarshalTypes.MethodParameter && param.Type.IsPointerToArray() &&
            param.ParameterKind == ParameterKind.Ref)
        {
            return false;
        }

        if (MarshalType == MarshalTypes.MethodParameter)
        {
            switch (param.ParameterKind)
            {
                case ParameterKind.Ref:
                    modifier = "ref";
                    break;
                case ParameterKind.Out:
                    modifier = "out";
                    break;
                case ParameterKind.Readonly:
                    modifier = "in";
                    break;
            }
        }
        else if (MarshalType is MarshalTypes.NativeParameter or MarshalTypes.NativeFunctionCall)
        {
            uint pointerDepth = 0;
            if (param.Type is PointerType pointerType)
            {
                pointerDepth = pointerType.GetDepth();
            }
            switch (param.ParameterKind)
            {
                case ParameterKind.Ref:
                    if (param.Type.IsPointerToBuiltInType(out var type))
                    {
                        modifier = "ref";
                    }
                    break;
                case ParameterKind.Out:
                    if (param.Type.IsPointerToBuiltInType(out var type1) 
                        || param.Type.IsPointerToVoid(out var depth) && depth > 1
                        || pointerDepth > 1)
                    {
                        modifier = "out";
                    }

                    break;
            }
        }

        return true;
    }

    private bool IsNativeMarshalType(MarshalTypes marshalType)
    {
        return marshalType 
            is MarshalTypes.DelegateType 
            or MarshalTypes.DelegateParameter 
            or MarshalTypes.NativeParameter 
            or MarshalTypes.NativeFunctionCall 
            or MarshalTypes.NativeReturnType;
    }

    private TypePrinterResult Result(string type, string typeSuffix = "", string parameterModifier = "", string parameterSuffix = "", string wrapperType = "")
    {
        return new TypePrinterResult()
        {
            WrapperType = wrapperType,
            Type = type,
            TypeSuffix = typeSuffix,
            ParameterModifier = parameterModifier,
            ParameterSuffix = parameterSuffix
        };
    }
}