using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using QuantumBinding.Clang;
using QuantumBinding.Clang.Interop;
using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.Types;
using QuantumBinding.Generator.Utils;

namespace QuantumBinding.Generator.Parser.Clang;

/// <summary>Reads Objective-C: a class or a protocol is a class, a method or a property a function that sends its
/// message.</summary>
public unsafe partial class ClangParser
{
    // CXObjCPropertyAttr_readonly and CXObjCPropertyAttr_class.
    private const uint ReadOnlyProperty = 1;
    private const uint ClassProperty = 4096;

    private readonly Dictionary<string, Class> _objectClasses = new();
    private readonly HashSet<string> _visitedMessages = new();
    private Class _visitedClass;

    private CXChildVisitResult VisitObjectiveC(QBCursor cursor, QBCursor parent, QBClientData data)
    {
        if (!IsInModuleHeaders(cursor) || !IsAvailable(cursor))
        {
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        switch (cursor.GetCursorKind())
        {
            // NS_ENUM declares the enum ahead of its body.
            case CXCursorKind.CXCursor_EnumDecl when cursor.IsCursorDefinition() != 0:
                return VisitEnum(cursor, parent, data);
            case CXCursorKind.CXCursor_StructDecl:
            case CXCursorKind.CXCursor_UnionDecl:
                return VisitStruct(cursor, parent, data);
            case CXCursorKind.CXCursor_FunctionDecl when IsExported(cursor):
                return VisitObjectiveCFunction(cursor);
            case CXCursorKind.CXCursor_ObjCInterfaceDecl:
            case CXCursorKind.CXCursor_ObjCProtocolDecl:
                return VisitObjectClass(cursor);
            case CXCursorKind.CXCursor_ObjCCategoryDecl:
                return VisitCategory(cursor);
        }

        // Typedefs need nothing: every type is read by what it stands for.
        return CXChildVisitResult.CXChildVisit_Continue;
    }

    /// <summary>Whether the declaration is of the module: in one of its files, or beside a file that is its
    /// framework's umbrella header, as Metal.h is of Metal.framework.</summary>
    private bool IsInModuleHeaders(QBCursor cursor)
    {
        var header = ClangUtils.GetCurrentCursorLocation(cursor).FileName;
        if (string.IsNullOrEmpty(header))
        {
            return false;
        }

        foreach (var file in _unit.Module.Files)
        {
            var isInFile = IsUmbrellaHeader(file)
                ? Path.GetDirectoryName(header) == Path.GetDirectoryName(file)
                : header == file;
            if (isInFile)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUmbrellaHeader(string file)
    {
        return file.Contains($"{Path.GetFileNameWithoutExtension(file)}.framework{Path.DirectorySeparatorChar}");
    }

    private static bool IsAvailable(QBCursor cursor)
    {
        return cursor.GetCursorAvailability() == CXAvailabilityKind.CXAvailability_Available;
    }

    private static bool IsExported(QBCursor function)
    {
        return function.Cursor_getStorageClass() != CX_StorageClass.CX_SC_Static && function.Cursor_isFunctionInlined() == 0;
    }

    private CXChildVisitResult VisitObjectiveCFunction(QBCursor cursor)
    {
        if (_visitedFunctions.Add(cursor.GetCursorSpelling().ToString()))
        {
            var function = ClangUtils.GetFunctionInfo(cursor);
            function.Comment = GetComment(cursor);
            function.Location = ClangUtils.GetCurrentCursorLocation(cursor);
            function.ReturnsOwned = ReturnsRetained(cursor);
            CompleteFunction(function, cursor);
            AddDeclaration(function);
        }

        return CXChildVisitResult.CXChildVisit_Continue;
    }

    private CXChildVisitResult VisitObjectClass(QBCursor cursor)
    {
        if (IsForwardDeclaration(cursor))
        {
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        var @class = FindOrAddObjectClass(cursor.GetCursorSpelling().ToString());
        @class.Location = ClangUtils.GetCurrentCursorLocation(cursor);
        @class.Comment = GetComment(cursor);
        @class.LibraryName = FindLibrary(@class.Location.FileName);
        @class.CanBeCreated = cursor.GetCursorKind() == CXCursorKind.CXCursor_ObjCInterfaceDecl;
        VisitMembers(cursor, @class);

        if (@class.CanBeCreated)
        {
            var initializer = CreateMessage(cursor, "init", MessageReceiver.NewInstance, string.Empty);
            initializer.ReturnType = new ObjectType(@class.OriginalName) { Declaration = @class };
            initializer.ReturnsOwned = true;
            // Each file of the module may include the class.
            if (_visitedMessages.Add(initializer.Name))
            {
                AddDeclaration(initializer);
            }
        }

        return CXChildVisitResult.CXChildVisit_Continue;
    }

    /// <summary>Whether the cursor is an <c>@class</c> or <c>@protocol</c> that only names its class: such a one refers to
    /// itself. The definition of an interface is, to clang, its implementation, which no header has.</summary>
    private bool IsForwardDeclaration(QBCursor cursor)
    {
        var name = cursor.GetCursorSpelling().ToString();
        var refersToItself = false;
        VisitChildren(cursor, child =>
        {
            refersToItself |= child.GetCursorKind() is CXCursorKind.CXCursor_ObjCClassRef or CXCursorKind.CXCursor_ObjCProtocolRef &&
                child.GetCursorSpelling().ToString() == name;
        });
        return refersToItself;
    }

    /// <summary>The library of a header's declarations: its framework on the system, or the module's own.</summary>
    private string FindLibrary(string header)
    {
        const string extension = ".framework";
        var end = header.IndexOf($"{extension}/", StringComparison.Ordinal);
        if (end < 0)
        {
            return _unit.Module.LibraryName;
        }

        var framework = header[_unit.Module.SdkPath.Length..(end + extension.Length)];
        return $"{framework}/{Path.GetFileNameWithoutExtension(framework)}";
    }

    private CXChildVisitResult VisitCategory(QBCursor cursor)
    {
        var extended = string.Empty;
        VisitChildren(cursor, child =>
        {
            if (child.GetCursorKind() == CXCursorKind.CXCursor_ObjCClassRef && extended.Length == 0)
            {
                extended = child.GetCursorSpelling().ToString();
            }
        });

        if (_objectClasses.TryGetValue(extended, out var @class))
        {
            VisitMembers(cursor, @class);
        }

        return CXChildVisitResult.CXChildVisit_Continue;
    }

    private void VisitMembers(QBCursor container, Class @class)
    {
        _visitedClass = @class;

        // The accessors come first: a property's getter is declared as a method too.
        VisitChildren(container, member =>
        {
            if (member.GetCursorKind() == CXCursorKind.CXCursor_ObjCPropertyDecl && IsAvailable(member))
            {
                VisitProperty(member);
            }
        });

        VisitChildren(container, member =>
        {
            switch (member.GetCursorKind())
            {
                case CXCursorKind.CXCursor_ObjCSuperClassRef:
                // A protocol of another framework, such as NSCopying, says what the object can do, not what it is.
                case CXCursorKind.CXCursor_ObjCProtocolRef when IsInModuleHeaders(member.GetCursorReferenced()):
                    VisitBase(member);
                    break;
                case CXCursorKind.CXCursor_ObjCInstanceMethodDecl:
                case CXCursorKind.CXCursor_ObjCClassMethodDecl:
                    VisitObjectMethod(member);
                    break;
            }
        });
    }

    private void VisitBase(QBCursor reference)
    {
        var name = reference.GetCursorSpelling().ToString();
        if (name != ObjectiveCTypeUtils.RootClassName && _visitedClass.ExtendedFrom == null)
        {
            _visitedClass.ExtendedFrom = FindOrAddObjectClass(name);
        }
    }

    private void VisitProperty(QBCursor property)
    {
        var attributes = property.Cursor_getObjCPropertyAttributes(0);
        var receiver = (attributes & ClassProperty) != 0 ? MessageReceiver.Class : MessageReceiver.Instance;
        var getterName = property.Cursor_getObjCPropertyGetterName().ToString();
        var type = property.GetCursorType();

        var getter = CreateMessage(property, getterName, receiver, getterName);
        getter.ReturnType = type.GetBindingType();
        AddMessage(getter, property);

        if ((attributes & ReadOnlyProperty) != 0)
        {
            return;
        }

        var setter = CreateMessage(property, property.Cursor_getObjCPropertySetterName().ToString(), receiver, getterName);
        setter.ReturnType = new BuiltinType(PrimitiveType.Void);
        setter.AddParameter(new Parameter("value") { Type = type.GetBindingType(), ParameterKind = ParameterKind.In });
        AddMessage(setter, property);
    }

    private void VisitObjectMethod(QBCursor method)
    {
        var selector = method.GetCursorSpelling().ToString();
        if (!IsAvailable(method))
        {
            // A class that takes new or init back is made by others.
            _visitedClass.CanBeCreated &= selector is not ("init" or "new");
            return;
        }

        var isInitializer = selector == "init" || selector.StartsWith("initWith", StringComparison.Ordinal);
        if (selector is "init" or "new" or "alloc" || method.Cursor_isVariadic() != 0)
        {
            return;
        }

        var receiver = method.GetCursorKind() == CXCursorKind.CXCursor_ObjCClassMethodDecl
            ? MessageReceiver.Class
            : isInitializer ? MessageReceiver.NewInstance : MessageReceiver.Instance;

        var function = CreateMessage(method, selector, receiver, string.Empty);
        var resultType = method.GetCursorResultType();
        function.ReturnType = resultType.GetTypeSpelling().ToString().Contains("instancetype")
            ? new ObjectType(_visitedClass.OriginalName)
            : resultType.GetBindingType();
        function.ReturnsOwned = isInitializer || IsOwningName(selector) || ReturnsRetained(method);

        for (uint i = 0; i < (uint)method.Cursor_getNumArguments(); i++)
        {
            var argument = method.Cursor_getArgument(i);
            function.AddParameter(new Parameter(argument.GetCursorSpelling().ToString())
            {
                Type = argument.GetCursorType().GetBindingType()
            });
        }

        AddMessage(function, method);
    }

    private Function CreateMessage(QBCursor cursor, string selector, MessageReceiver receiver, string propertyName)
    {
        var prefix = receiver == MessageReceiver.Class ? "class_" : string.Empty;
        return new Function
        {
            Name = $"{_visitedClass.OriginalName}_{prefix}{selector.Replace(':', '_')}",
            EntryPoint = "objc_msgSend",
            Class = _visitedClass,
            Message = new Message(selector, receiver, propertyName),
            Comment = GetComment(cursor),
            Location = ClangUtils.GetCurrentCursorLocation(cursor)
        };
    }

    private void AddMessage(Function function, QBCursor cursor)
    {
        if (!_visitedMessages.Add(function.Name))
        {
            return;
        }

        CompleteFunction(function, cursor);
        AddDeclaration(function);
    }

    /// <summary>Whether a method of that name gives its caller an object to release: Objective-C's rule for the names
    /// that begin with the words new, copy and mutableCopy.</summary>
    private static bool IsOwningName(string selector)
    {
        return new[] { "new", "copy", "mutableCopy" }.Any(family =>
            selector.StartsWith(family, StringComparison.Ordinal) &&
            (selector.Length == family.Length || !char.IsLower(selector[family.Length])));
    }

    private static bool ReturnsRetained(QBCursor cursor)
    {
        var returnsRetained = false;
        VisitChildren(cursor, child => returnsRetained |= child.GetCursorKind() == CXCursorKind.CXCursor_NSReturnsRetained);
        return returnsRetained;
    }

    /// <summary>Gives the function's types their classes, reads the structs and enums they name from other frameworks,
    /// and takes a last <c>NSError **</c> off its parameters.</summary>
    private void CompleteFunction(Function function, QBCursor cursor)
    {
        if (function.Parameters.LastOrDefault()?.Type is PointerType { Pointee: ObjectType { Name: ObjectiveCTypeUtils.ErrorClassName } })
        {
            function.Parameters.RemoveAt(function.Parameters.Count - 1);
            function.ReportsError = true;
        }

        ResolveObjects(function.ReturnType);
        foreach (var parameter in function.Parameters)
        {
            parameter.ParameterKind = ParameterKind.In;
            ResolveObjects(parameter.Type);
        }

        ReadForeignType(cursor.GetCursorKind() == CXCursorKind.CXCursor_ObjCPropertyDecl
            ? cursor.GetCursorType()
            : cursor.GetCursorResultType());
        for (uint i = 0; i < (uint)Math.Max(0, cursor.Cursor_getNumArguments()); i++)
        {
            ReadForeignType(cursor.Cursor_getArgument(i).GetCursorType());
        }
    }

    private void ResolveObjects(BindingType type)
    {
        switch (type)
        {
            case ObjectType @object:
                @object.Declaration = FindOrAddObjectClass(@object.Name);
                break;
            case ObjectArrayType array:
                ResolveObjects(array.ElementType);
                break;
            case PointerType pointer:
                ResolveObjects(pointer.Pointee);
                break;
            case BlockType block:
                foreach (var argumentType in block.ArgumentTypes)
                {
                    ResolveObjects(argumentType);
                }

                break;
        }
    }

    private void ReadForeignType(QBType type)
    {
        var canonical = type.GetCanonicalType();
        while (canonical.Kind == CXTypeKind.CXType_Pointer)
        {
            canonical = canonical.GetPointeeType();
        }

        if (canonical.Kind is not (CXTypeKind.CXType_Record or CXTypeKind.CXType_Enum))
        {
            return;
        }

        var definition = canonical.GetTypeDeclaration().GetCursorDefinition();
        if (definition.Cursor_isNull() != 0 || IsInModuleHeaders(definition))
        {
            return;
        }

        if (canonical.Kind == CXTypeKind.CXType_Record)
        {
            VisitStruct(definition, definition, new QBClientData());
        }
        else
        {
            VisitEnum(definition, definition, new QBClientData());
        }
    }

    /// <summary>The class of that name; one the module has not declared is added empty, for the declaration to fill if
    /// it comes.</summary>
    private Class FindOrAddObjectClass(string name)
    {
        if (_objectClasses.TryGetValue(name, out var @class))
        {
            return @class;
        }

        @class = new Class { Name = name, OriginalName = name, ClassType = ClassType.Class };
        _objectClasses.Add(name, @class);

        if (ObjectiveCTypeUtils.UtilsClassNames.Contains(name))
        {
            @class.Owner = new TranslationUnit(string.Empty, _unit.Module) { Name = Module.UtilsNamespace };
        }
        else
        {
            AddDeclaration(@class);
        }

        return @class;
    }
}
