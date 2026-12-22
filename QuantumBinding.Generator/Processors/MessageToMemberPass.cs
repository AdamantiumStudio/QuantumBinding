using System;
using System.Collections.Generic;
using System.Linq;
using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.Types;
using QuantumBinding.Generator.Utils;

namespace QuantumBinding.Generator.Processors;

/// <summary>Makes the functions that send Objective-C messages the methods, properties, indexers and constructors of
/// their classes, and the module's exported functions static methods.</summary>
public class MessageToMemberPass : PreGeneratorPass
{
    internal const string IndexerName = "this";
    private const string IndexGetterSelector = "objectAtIndexedSubscript:";
    private const string IndexSetterSelector = "setObject:atIndexedSubscript:";

    public MessageToMemberPass()
    {
        Options.VisitFunctions = true;
    }

    public override bool VisitFunction(Function function)
    {
        if (IsVisited(function))
        {
            return false;
        }

        if (function.Class is { IsIgnored: true } || UsesIgnoredType(function))
        {
            function.IsIgnored = true;
            return false;
        }

        if (function.Message == null)
        {
            CurrentNamespace.AddDeclaration(CreateMethod(function, function.Name, isStatic: true));
        }
        else if (function.Message.Receiver == MessageReceiver.NewInstance)
        {
            AddConstructor(function);
        }
        else if (function.Message.PropertyName.Length > 0)
        {
            AddAccessor(function, ToPascalCase(function.Message.PropertyName));
        }
        else if (function.Message.Selector is IndexGetterSelector or IndexSetterSelector)
        {
            // The accessors of a C# indexer share the index, and its setter calls what it is given value.
            function.Parameters[^1].Name = "index";
            if (function.Message.Selector == IndexSetterSelector)
            {
                function.Parameters[0].Name = "value";
            }

            AddAccessor(function, IndexerName);
        }
        else
        {
            var isStatic = function.Message.Receiver == MessageReceiver.Class;
            function.Class.AddMethod(CreateMethod(function, ShortName(function), isStatic));
        }

        return true;
    }

    public override void OnTranslationUnitPassCompleted()
    {
        foreach (var @class in CurrentNamespace.Classes)
        {
            RemoveInheritedMembers(@class);
        }

        foreach (var @class in CurrentNamespace.Classes)
        {
            NameApart(@class);
        }
    }

    private static bool UsesIgnoredType(Function function)
    {
        return IsIgnored(function.ReturnType) || function.Parameters.Any(parameter => IsIgnored(parameter.Type));
    }

    private static bool IsIgnored(BindingType type)
    {
        return type switch
        {
            PointerType pointer => IsIgnored(pointer.Pointee),
            ObjectArrayType array => IsIgnored(array.ElementType),
            BlockType block => block.ArgumentTypes.Any(IsIgnored),
            _ => type.Declaration is { IsIgnored: true }
        };
    }

    private static Method CreateMethod(Function function, string name, bool isStatic)
    {
        var method = new Method
        {
            Function = function,
            Name = name,
            Class = function.Class,
            Owner = function.Owner,
            ReturnType = function.ReturnType,
            Comment = function.Comment,
            IsStatic = isStatic
        };
        method.Parameters.AddRange(function.Parameters);
        return method;
    }

    private static void AddConstructor(Function function)
    {
        var constructor = new Constructor { Class = function.Class, Function = function };
        constructor.InputParameters.AddRange(function.Parameters);
        function.Class.AddConstructor(constructor);
    }

    private static void AddAccessor(Function function, string name)
    {
        var property = function.Class.Properties.FirstOrDefault(x => x.Name == name);
        if (property == null)
        {
            property = new Property { Name = name, AccessSpecifier = AccessSpecifier.Public, Comment = function.Comment };
            function.Class.AddProperty(property);
        }

        var accessor = CreateMethod(function, name, function.Message.Receiver == MessageReceiver.Class);
        if (function.ReturnType is BuiltinType { Type: PrimitiveType.Void })
        {
            property.Setter = accessor;
        }
        else
        {
            property.Getter = accessor;
            property.Type = function.ReturnType;
        }
    }

    /// <summary>A class may declare again what its base declares, and the base's member does the same.</summary>
    private static void RemoveInheritedMembers(Class @class)
    {
        for (var ancestor = @class.ExtendedFrom; ancestor != null; ancestor = ancestor.ExtendedFrom)
        {
            foreach (var property in ancestor.Properties)
            {
                @class.RemoveProperty(property.Name);
            }

            var selectors = ancestor.Methods.Select(x => x.Function.Message.Selector).ToHashSet();
            foreach (var method in @class.Methods.Where(x => selectors.Contains(x.Function.Message.Selector)))
            {
                @class.RemoveMethod(method);
            }
        }
    }

    /// <summary>Gives methods that C# could not tell apart by their parameters longer names.</summary>
    private void NameApart(Class @class)
    {
        var printer = new ObjectiveCTypePrinter(ProcessingContext.Options);
        printer.PushModule(CurrentNamespace.Module);
        printer.PushMarshalType(MarshalTypes.MethodParameter);

        var properties = @class.Properties.Select(x => x.Name).ToHashSet();
        foreach (var method in @class.Methods.Where(x => properties.Contains(x.Name)))
        {
            method.Name = FirstPiece(method.Function);
        }

        RenameClashes(@class, printer, FirstPiece);
        RenameClashes(@class, printer, FullName);
    }

    private static void RenameClashes(Class @class, ObjectiveCTypePrinter printer, Func<Function, string> name)
    {
        var clashes = @class.Methods.GroupBy(x => Signature(x, printer)).Where(x => x.Count() > 1);
        foreach (var method in clashes.SelectMany(x => x).ToList())
        {
            method.Name = name(method.Function);
        }
    }

    private static string Signature(Method method, ObjectiveCTypePrinter printer)
    {
        var types = new List<string>();
        foreach (var parameter in method.Parameters)
        {
            printer.PushParameter(parameter);
            types.Add(parameter.Type.Visit(printer).ToString());
            printer.PopParameter();
        }

        return $"{method.Name}({string.Join(", ", types)})";
    }

    /// <summary>The method's name without what it takes: newBufferWithLength:options: is NewBuffer.</summary>
    private static string ShortName(Function function)
    {
        var name = FirstPiece(function);
        var tail = name.IndexOf("With", StringComparison.Ordinal);
        var isWord = tail > 0 && tail + 4 < name.Length && char.IsUpper(name[tail + 4]);
        name = isWord && (function.Parameters.Count > 0 || function.ReportsError) ? name[..tail] : name;

        // A class method named as its class, like vertexDescriptor of MTLVertexDescriptor, makes an object of it.
        var isNamedAsClass = function.Message.Receiver == MessageReceiver.Class &&
            function.Class.OriginalName.EndsWith(name, StringComparison.Ordinal);
        return isNamedAsClass ? "Create" : name;
    }

    private static string FirstPiece(Function function)
    {
        return ToPascalCase(function.Message.Selector.Split(':')[0]);
    }

    private static string FullName(Function function)
    {
        return string.Concat(function.Message.Selector.Split(':', StringSplitOptions.RemoveEmptyEntries).Select(ToPascalCase));
    }

    private static string ToPascalCase(string name)
    {
        return ClangUtils.ChangeStringStyle(name, NamingStyle.FirstLetterUpperCase);
    }
}
