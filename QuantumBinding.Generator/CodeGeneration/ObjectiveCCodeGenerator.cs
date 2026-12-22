using System.Collections.Generic;
using System.Linq;
using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.Processors;
using QuantumBinding.Generator.Types;
using QuantumBinding.Generator.Utils;

namespace QuantumBinding.Generator.CodeGeneration;

/// <summary>Generates the bindings of an Objective-C module: its classes derive from the runtime's NSObject and its
/// members send messages. Enums and structs come out as those of a C module.</summary>
public class ObjectiveCCodeGenerator : CSharpCodeGenerator
{
    private const string ClassObjectName = "ClassObject";
    private const string ReceiverName = "receiver";
    private const string SelectorName = "selector";
    private const string ErrorName = "error";
    private const string ResultName = "nativeResult";
    private const string NativeErrorName = "nativeError";
    private const string CreateInstanceName = "CreateInstance";

    public ObjectiveCCodeGenerator(ProcessingContext context, IEnumerable<TranslationUnit> units, GeneratorCategory category)
        : base(context, units, category)
    {
        TypePrinter = new ObjectiveCTypePrinter(context.Options);
    }

    public override bool IsInteropGenerator => Category is GeneratorCategory.Functions;

    protected override void GenerateFunction(Function function)
    {
        if (function.IsIgnored)
        {
            return;
        }

        var library = function.Message == null ? function.DllName : "ObjectiveCRuntime.LibraryPath";
        var parameters = new List<string>();
        if (function.Message != null)
        {
            parameters.Add($"nuint {ReceiverName}");
            parameters.Add($"nuint {SelectorName}");
        }

        parameters.AddRange(function.Parameters.Select(x => $"{PrintNative(x.Type)} {x.Name}"));
        if (function.ReportsError)
        {
            parameters.Add($"nuint* {ErrorName}");
        }

        PushBlock(CodeBlockKind.Function, function);
        WriteLine($"[DllImport({library}, EntryPoint = \"{function.EntryPoint}\", ExactSpelling = true)]");
        WriteLine($"internal static extern {PrintNative(function.ReturnType)} {function.Name}({string.Join(", ", parameters)});");
        PopBlock();
    }

    protected override void GenerateClass(Class @class)
    {
        if (@class.ClassType != ClassType.Class)
        {
            base.GenerateClass(@class);
            return;
        }

        var baseName = @class.ExtendedFrom == null ? ObjectiveCTypeUtils.RootClassName : @class.ExtendedFrom.FullName;
        PushBlock(CodeBlockKind.Class);
        GenerateCommentIfNotEmpty(@class.Comment);
        WriteLine($"{TypePrinter.VisitClass(@class)} : {baseName}");
        WriteOpenBraceAndIndent();

        GenerateRuntimeNames(@class);
        WriteLine($"public {@class.Name}(nuint instance, bool isOwned) : base(instance, isOwned)");
        WriteOpenBraceAndIndent();
        UnindentAndWriteCloseBrace();
        NewLine();

        foreach (var constructor in @class.Constructors)
        {
            GenerateObjectConstructor(constructor);
        }

        foreach (var property in @class.Properties)
        {
            GenerateObjectProperty(property);
        }

        GenerateMethods(@class);

        UnindentAndWriteCloseBrace();
        NewLine();
        PopBlock();
    }

    protected override void GenerateMethod(Method method)
    {
        if (method.IsIgnored)
        {
            return;
        }

        PushBlock(CodeBlockKind.Method, method);
        GenerateCommentIfNotEmpty(method.Comment);
        WriteLine($"public {Static(method)}{PrintPublic(method.ReturnType)} {method.Name}({PrintParameters(method.Parameters)})");
        GenerateBody(method.Function);
        NewLine();
        GenerateBlockInvokers(method.Function);
        PopBlock();
    }

    /// <summary>The class object and the selectors the members send, looked up once.</summary>
    private void GenerateRuntimeNames(Class @class)
    {
        var functions = @class.Constructors.Select(x => x.Function)
            .Concat(@class.Properties.SelectMany(x => new[] { x.Getter, x.Setter }).Where(x => x != null).Select(x => x.Function))
            .Concat(@class.Methods.Select(x => x.Function))
            .ToList();

        if (functions.Any(x => x.Message.Receiver != MessageReceiver.Instance))
        {
            WriteLine($"private static readonly nuint {ClassObjectName} = ObjectiveCRuntime.GetClass(\"{@class.OriginalName}\", \"{@class.LibraryName}\");");
        }

        foreach (var selector in functions.Select(x => x.Message.Selector).Distinct())
        {
            WriteLine($"private static readonly nuint {SelectorField(selector)} = ObjectiveCRuntime.GetSelector(\"{selector}\");");
        }

        NewLine();
    }

    private void GenerateObjectConstructor(Constructor constructor)
    {
        var arguments = string.Join(", ", constructor.InputParameters.Select(x => x.Name));
        var parameters = PrintParameters(constructor.InputParameters);
        WriteLine($"public {constructor.Class.Name}({parameters}) : base({CreateInstanceName}({arguments}), true)");
        WriteOpenBraceAndIndent();
        UnindentAndWriteCloseBrace();
        NewLine();

        WriteLine($"private static nuint {CreateInstanceName}({parameters})");
        GenerateBody(constructor.Function);
        NewLine();
        GenerateBlockInvokers(constructor.Function);
    }

    private void GenerateObjectProperty(Property property)
    {
        PushBlock(CodeBlockKind.Property);
        GenerateCommentIfNotEmpty(property.Comment);
        var name = property.Name == MessageToMemberPass.IndexerName
            ? $"{property.Name}[{PrintParameters(property.Getter.Parameters)}]"
            : property.Name;
        WriteLine($"public {Static(property.Getter)}{PrintPublic(property.Type)} {name}");
        WriteOpenBraceAndIndent();
        WriteLine("get");
        GenerateBody(property.Getter.Function);
        if (property.Setter != null)
        {
            WriteLine("set");
            GenerateBody(property.Setter.Function);
        }

        UnindentAndWriteCloseBrace();
        NewLine();
        PopBlock();

        if (property.Setter != null)
        {
            GenerateBlockInvokers(property.Setter.Function);
        }
    }

    private void GenerateBody(Function function)
    {
        WriteOpenBraceAndIndent();
        foreach (var parameter in function.Parameters)
        {
            GenerateNativeArgument(function, parameter);
        }

        if (function.ReportsError)
        {
            WriteLine($"nuint {NativeErrorName} = 0;");
        }

        var pinned = function.Parameters
            .Where(x => x.Type is PointerType pointer && !pointer.IsUntyped() && !pointer.IsObjectOutput())
            .ToList();
        foreach (var parameter in pinned)
        {
            var source = (PointerType)parameter.Type switch
            {
                { Pointee: ObjectType } => InstancesName(parameter),
                var pointer when pointer.IsText() && pointer.IsInput() => $"System.Text.Encoding.UTF8.GetBytes({parameter.Name} + '\\0')",
                _ => parameter.Name
            };
            WriteLine($"fixed ({PrintNative(parameter.Type)} {NativeName(parameter)} = {source})");
        }

        if (pinned.Count > 0)
        {
            WriteOpenBraceAndIndent();
        }

        GenerateCall(function);

        if (pinned.Count > 0)
        {
            UnindentAndWriteCloseBrace();
        }

        UnindentAndWriteCloseBrace();
    }

    /// <summary>What has to be made of the argument before the call.</summary>
    private void GenerateNativeArgument(Function function, Parameter parameter)
    {
        var name = parameter.Name;
        switch (parameter.Type)
        {
            case ObjectStringType:
                WriteLine($"using var {NativeName(parameter)} = new NativeArgument(NSString.Create({name}));");
                break;
            case ObjectArrayType:
                WriteLine($"using var {NativeName(parameter)} = new NativeArgument(NSArray.Create({name}));");
                break;
            case BlockType block:
                WriteLine($"using var {NativeName(parameter)} = new NativeArgument(Block.Create({name}, (nuint)({InvokerType(block)})&{InvokerName(function, parameter)}));");
                break;
            case PointerType pointer when pointer.IsObjectOutput():
                WriteLine($"nuint {NativeName(parameter)} = 0;");
                break;
            case PointerType { Pointee: ObjectType }:
                WriteLine($"System.Span<nuint> {InstancesName(parameter)} = {name}.Length <= 64 ? stackalloc nuint[{name}.Length] : new nuint[{name}.Length];");
                WriteLine($"NSObject.CopyInstances({name}, {InstancesName(parameter)});");
                break;
        }
    }

    private void GenerateCall(Function function)
    {
        var arguments = new List<string>();
        if (function.Message != null)
        {
            arguments.Add(PrintReceiver(function.Message));
            arguments.Add(SelectorField(function.Message.Selector));
        }

        arguments.AddRange(function.Parameters.Select(PrintArgument));
        if (function.ReportsError)
        {
            arguments.Add($"&{NativeErrorName}");
        }

        var returnsNothing = function.ReturnType is BuiltinType { Type: PrimitiveType.Void };
        var call = $"{InteropNamespace}.{CurrentTranslationUnit.Module.InteropClassName}.{function.Name}({string.Join(", ", arguments)});";
        WriteLine(returnsNothing ? call : $"var {ResultName} = {call}");

        if (function.ReportsError)
        {
            WriteLine($"if ({(returnsNothing ? $"{NativeErrorName} != 0" : $"{ResultName} == 0")})");
            WriteOpenBraceAndIndent();
            WriteLine($"throw NSErrorException.Create({NativeErrorName});");
            UnindentAndWriteCloseBrace();
        }

        foreach (var parameter in function.Parameters)
        {
            if (parameter.Type is PointerType pointer && pointer.IsObjectOutput())
            {
                WriteLine($"{parameter.Name} = {PrintManaged(pointer.Pointee, NativeName(parameter), false)};");
            }
        }

        if (!returnsNothing)
        {
            var result = function.Message is { Receiver: MessageReceiver.NewInstance }
                ? ResultName
                : PrintManaged(function.ReturnType, ResultName, function.ReturnsOwned);
            WriteLine($"return {result};");
        }
    }

    /// <summary>The functions native code calls the blocks through: each hands its arguments to the delegate.</summary>
    private void GenerateBlockInvokers(Function function)
    {
        foreach (var parameter in function.Parameters)
        {
            if (parameter.Type is not BlockType block)
            {
                continue;
            }

            var parameters = block.ArgumentTypes.Select((type, index) => $", {PrintNative(type)} argument{index}");
            var arguments = block.ArgumentTypes.Select((type, index) => PrintManaged(type, $"argument{index}", false));
            WriteLine("[UnmanagedCallersOnly]");
            WriteLine($"private static void {InvokerName(function, parameter)}(nuint block{string.Concat(parameters)})");
            WriteOpenBraceAndIndent();
            WriteLine($"Block.GetCallback<{PrintPublic(block)}>(block)({string.Join(", ", arguments)});");
            UnindentAndWriteCloseBrace();
            NewLine();
        }
    }

    private string PrintReceiver(Message message)
    {
        return message.Receiver switch
        {
            MessageReceiver.Class => ClassObjectName,
            MessageReceiver.NewInstance => $"ObjectiveCRuntime.Allocate({ClassObjectName})",
            _ => "NativePointer"
        };
    }

    private static string PrintArgument(Parameter parameter)
    {
        return parameter.Type switch
        {
            BuiltinType { Type: PrimitiveType.Bool } => $"(byte)({parameter.Name} ? 1 : 0)",
            ObjectType => $"NSObject.GetInstance({parameter.Name})",
            ObjectStringType or ObjectArrayType or BlockType => $"{NativeName(parameter)}.Instance",
            PointerType pointer when pointer.IsObjectOutput() => $"&{NativeName(parameter)}",
            PointerType pointer when !pointer.IsUntyped() => NativeName(parameter),
            _ => parameter.Name
        };
    }

    /// <summary>The expression that makes a C# value of a native one.</summary>
    private string PrintManaged(BindingType type, string value, bool isOwned)
    {
        var owned = isOwned ? "true" : "false";
        return type switch
        {
            BuiltinType { Type: PrimitiveType.Bool } => $"{value} != 0",
            ObjectType => $"{value} == 0 ? null : new {PrintPublic(type)}({value}, {owned})",
            ObjectStringType => $"NSString.Read({value}, {owned})",
            ObjectArrayType { ElementType: ObjectStringType } => $"NSArray.ReadStrings({value}, {owned})",
            ObjectArrayType array =>
                $"NSArray.Read({value}, {owned}, static (instance, isOwned) => new {PrintPublic(array.ElementType)}(instance, isOwned))",
            _ => value
        };
    }

    private string PrintParameters(IEnumerable<Parameter> parameters)
    {
        var printed = new List<string>();
        foreach (var parameter in parameters)
        {
            TypePrinter.PushParameter(parameter);
            printed.Add($"{PrintPublic(parameter.Type)} {parameter.Name}");
            TypePrinter.PopParameter();
        }

        return string.Join(", ", printed);
    }

    private string PrintPublic(BindingType type)
    {
        return Print(type, MarshalTypes.MethodParameter);
    }

    private string PrintNative(BindingType type)
    {
        return Print(type, MarshalTypes.NativeParameter);
    }

    private string Print(BindingType type, MarshalTypes marshalType)
    {
        TypePrinter.PushMarshalType(marshalType);
        var printed = type.Visit(TypePrinter).ToString();
        TypePrinter.PopMarshalType();
        return printed;
    }

    private string InvokerType(BlockType block)
    {
        return $"delegate* unmanaged<nuint, {string.Concat(block.ArgumentTypes.Select(type => $"{PrintNative(type)}, "))}void>";
    }

    private static string InvokerName(Function function, Parameter parameter)
    {
        return $"{function.Name}{PlainName(parameter)}";
    }

    private static string SelectorField(string selector)
    {
        return $"{selector.Replace(':', '_')}Selector";
    }

    private static string NativeName(Parameter parameter)
    {
        return $"{PlainName(parameter)}Native";
    }

    private static string InstancesName(Parameter parameter)
    {
        return $"{PlainName(parameter)}Instances";
    }

    private static string PlainName(Parameter parameter)
    {
        return parameter.Name.TrimStart('@');
    }

    private static string Static(Method method)
    {
        return method.IsStatic ? "static " : string.Empty;
    }
}
