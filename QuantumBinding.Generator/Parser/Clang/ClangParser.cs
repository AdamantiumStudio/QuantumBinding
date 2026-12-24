using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using QuantumBinding.Clang;
using QuantumBinding.Clang.Interop;
using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.Types;
using QuantumBinding.Generator.Utils;
using Delegate = QuantumBinding.Generator.AST.Delegate;

namespace QuantumBinding.Generator.Parser.Clang;

public unsafe partial class ClangParser : ICXCursorVisitor, IMetadataProvider
{
    private readonly ISet<string> _visitedEnums = new HashSet<string>();
    private readonly ISet<string> _visitedStructs = new HashSet<string>();
    private readonly ISet<string> _visitedTypeDefs = new HashSet<string>();
    private readonly HashSet<string> _visitedFunctions = new HashSet<string>();
    private readonly HashSet<string> _visitedMacros = new HashSet<string>();

    private QBIndex _index;
    private TranslationUnit _unit;
    private int _fieldPosition;

    public ClangParser(QBIndex index)
    {
        _index = index;
    }

    private QBTranslationUnit _translationUnit;
    private Delegates.CXCursorVisitor _visitor;
    private Delegates.CXCursorVisitor _functionPtr;

    public ParseResult Parse(TranslationUnit unit, string vulkanFile)
    {
        _unit = unit;
        var arguments = GetArguments();
        var parseResult = ParseResult.Success;
        var flags = CXTranslationUnit_Flags.CXTranslationUnit_DetailedPreprocessingRecord |
                    CXTranslationUnit_Flags.CXTranslationUnit_IncludeBriefCommentsInCodeCompletion;
        try
        {
            QBUnsavedFile[] unsavedFile = Array.Empty<QBUnsavedFile>();
            var translationUnitResult = _index.ParseTranslationUnit2(
                vulkanFile,
                arguments.ToArray(),
                arguments.Count,
                unsavedFile,
                0,
                (uint)flags,
                out _translationUnit);

            if (translationUnitResult != CXErrorCode.CXError_Success)
            {
                Console.WriteLine("Error: " + translationUnitResult);
                var numDiagnostics = _translationUnit.GetNumDiagnostics();

                for (uint i = 0; i < numDiagnostics; ++i)
                {
                    var diagnostic = _translationUnit.GetDiagnostic(i);
                    Console.WriteLine(diagnostic.GetDiagnosticSpelling().ToString());
                    diagnostic.DisposeDiagnostic();
                }
                parseResult = (ParseResult)translationUnitResult;
                return parseResult;
            }

            if (ReportErrors() > 0 && unit.Module.FailOnParseErrors)
            {
                return ParseResult.Failure;
            }

            _visitor = VisitDelegate;

            _translationUnit.GetTranslationUnitCursor().VisitChildren((nuint)Marshal.GetFunctionPointerForDelegate(_visitor).ToPointer() , new QBClientData());
            //_translationUnit.GetTranslationUnitCursor().VisitChildren(Marshal.GetFunctionPointerForDelegate(_visitor).ToPointer() , new QBClientData());

            parseResult = (ParseResult)translationUnitResult;
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            parseResult = ParseResult.Crashed;
        }
        finally
        {
            _translationUnit.DisposeTranslationUnit();
        }

        return parseResult;
    }

    private Class OpaqueStruct(string name)
    {
        var @struct = _unit.AllClasses.FirstOrDefault(x => x.Name == name);
        return @struct is { Fields.Count: 0 } ? @struct : null;
    }

    private const uint DiagnosticDisplayOptions =
        (uint)(CXDiagnosticDisplayOptions.CXDiagnostic_DisplaySourceLocation | CXDiagnosticDisplayOptions.CXDiagnostic_DisplayColumn);

    private int ReportErrors()
    {
        var errors = 0;
        var count = _translationUnit.GetNumDiagnostics();
        for (uint i = 0; i < count; ++i)
        {
            var diagnostic = _translationUnit.GetDiagnostic(i);
            if (diagnostic.GetDiagnosticSeverity() >= CXDiagnosticSeverity.CXDiagnostic_Error)
            {
                Console.WriteLine(diagnostic.FormatDiagnostic(DiagnosticDisplayOptions).ToString());
                errors++;
            }

            diagnostic.DisposeDiagnostic();
        }

        return errors;
    }

    private static string TargetTriple(Module module)
    {
        var architecture = module.TargetArchitecture switch
        {
            TargetArchitecture.x86 => "i686",
            TargetArchitecture.x64 => "x86_64",
            TargetArchitecture.arm64 => "arm64",
            _ => throw new ArgumentOutOfRangeException(nameof(module), module.TargetArchitecture, null)
        };

        return module.TargetPlatform switch
        {
            TargetPlatform.Windows => $"{architecture}-pc-windows-msvc",
            TargetPlatform.Linux => $"{architecture}-unknown-linux-gnu",
            TargetPlatform.MacOS => $"{architecture}-apple-darwin",
            _ => throw new ArgumentOutOfRangeException(nameof(module), module.TargetPlatform, null)
        };
    }

    private static string LanguageStandard(SourceLanguage language) => language switch
    {
        SourceLanguage.C => "-std=c11",
        SourceLanguage.ObjectiveC => "-std=gnu11",
        _ => "-std=c++14"
    };

    private static string LanguageOption(SourceLanguage language) => language switch
    {
        SourceLanguage.C => "-xc",
        SourceLanguage.ObjectiveC => "-xobjective-c",
        _ => "-xc++"
    };

    private List<string> GetArguments()
    {
        var arguments = new List<string>
        {
            LanguageStandard(_unit.Module.SourceLanguage),
            LanguageOption(_unit.Module.SourceLanguage),
            "-Wno-pragma-once-outside-header",      // We are processing files which may be header files
            "-v",
            "-fparse-all-comments",                 //To make clang parse comments
            $"--target={TargetTriple(_unit.Module)}"  // The module's platform, not the host's
        };

        // Point clang at its builtin resource headers (stddef.h/stdint.h/stdbool.h). libclang, when driven
        // programmatically, does NOT auto-detect a toolchain, so without this it can't resolve <stdint.h> and every
        // uint32_t degrades to int (+ comment loss). The headers ship in the repo next to libclang.dll
        // (clang-resource/include, copied to the output dir), so this works out of the box for anyone who clones;
        // CLANG_RESOURCE_DIR overrides it. The dir passed is the one whose /include holds the headers.
        var bundledResourceDir = System.IO.Path.Combine(AppContext.BaseDirectory, "clang-resource");
        var resourceDir = Environment.GetEnvironmentVariable("CLANG_RESOURCE_DIR");
        if (string.IsNullOrEmpty(resourceDir) && System.IO.Directory.Exists(bundledResourceDir))
        {
            resourceDir = bundledResourceDir;
        }
        if (!string.IsNullOrEmpty(resourceDir))
        {
            arguments.Add($"-resource-dir={resourceDir}");
        }

        if (!_unit.Module.UseHostSystemHeaders)
        {
            arguments.Add("-nostdlibinc");
        }

        if (!string.IsNullOrEmpty(_unit.Module.SdkPath))
        {
            arguments.Add("-isysroot");
            arguments.Add(_unit.Module.SdkPath);
        }

        foreach (var define in _unit.Module.Defines)
        {
            arguments.Add($"-D{define}");
        }

        foreach (var include in _unit.Module.IncludeDirs)
        {
            arguments.Add($"-I{include}");
        }

        foreach (var include in _unit.Module.FallbackIncludeDirs)
        {
            arguments.Add("-idirafter");
            arguments.Add(include);
        }

        return arguments;
    }

    public CXChildVisitResult VisitDelegate(CXCursor cursor, CXCursor parent, CXClientData data)
    {
        return Visit(cursor, parent, data);
    }

    private CXChildVisitResult Visit(QBCursor cursor, QBCursor parent, QBClientData data)
    {
        if (_unit.Module.SourceLanguage == SourceLanguage.ObjectiveC)
        {
            return VisitObjectiveC(cursor, parent, data);
        }

        if (cursor.IsInSystemHeader())
        {
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        CXCursorKind curKind = cursor.GetCursorKind();
        switch (curKind)
        {
            case CXCursorKind.CXCursor_EnumDecl:
                return VisitEnum(cursor, parent, data);
            case CXCursorKind.CXCursor_StructDecl:
            case CXCursorKind.CXCursor_UnionDecl:
                return VisitStruct(cursor, parent, data);
            case CXCursorKind.CXCursor_TypedefDecl:
                return VisitTypedef(cursor, parent, data);
            case CXCursorKind.CXCursor_VarDecl:
                return VisitVarDecl(cursor, parent, data);
            case CXCursorKind.CXCursor_FunctionDecl:
                return VisitFunction(cursor, parent, data);
            case CXCursorKind.CXCursor_MacroDefinition:
                return VisitMacro(cursor, parent, data);
        }

        return CXChildVisitResult.CXChildVisit_Recurse;
    }

    private CXChildVisitResult VisitEnum(QBCursor cursor, QBCursor parent, QBClientData data)
    {
        var enumName = cursor.GetCursorSpelling().ToString();

        // enumName can be empty because of typedef enum { .. } enumName;
        // so we have to find the sibling, and this is the only way I've found
        // to do with libclang, maybe there is a better way?
        if (string.IsNullOrEmpty(enumName))
        {
            var forwardDeclaringVisitor = new ForwardDeclarationVisitor(cursor);
            cursor.GetCursorLexicalParent().VisitChildren((nuint)forwardDeclaringVisitor.VisitorPtr.ToPointer(), data);
            //cursor.GetCursorLexicalParent().VisitChildren(forwardDeclaringVisitor.VisitorPtr.ToPointer(), data);
            enumName = forwardDeclaringVisitor.ForwardDeclarationCursor.GetCursorSpelling().ToString();

            if (string.IsNullOrEmpty(enumName))
            {
                enumName = "_";
            }
        }

        // if we've printed these previously, skip them
        if (_visitedEnums.Contains(enumName))
        {
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        string inheritedEnumType = cursor.GetEnumUnderlyingType();

        var @enum = new Enumeration
        {
            Location = ClangUtils.GetCurrentCursorLocation(cursor),
            Name = enumName,
            OriginalName = enumName,
            InheritanceType = inheritedEnumType,
            Comment = GetComment(cursor)
        };

        _visitedEnums.Add(enumName);

        _functionPtr = VisitEnumItemsDelegate;

        // visit all the enum values
        cursor.VisitChildren((nuint)Marshal.GetFunctionPointerForDelegate(_functionPtr).ToPointer(), new QBClientData());
        //cursor.VisitChildren(Marshal.GetFunctionPointerForDelegate(_functionPtr).ToPointer(), new QBClientData());

        CXChildVisitResult VisitEnumItemsDelegate(CXCursor cursor, CXCursor parent, CXClientData data)
        {
            return VisitEnumItems(cursor, parent, data);
        }

        CXChildVisitResult VisitEnumItems(QBCursor cursor, QBCursor parent, QBClientData data)
        {
            // An enum's attributes are its children too.
            if (cursor.GetCursorKind() != CXCursorKind.CXCursor_EnumConstantDecl)
            {
                @enum.IsFlagEnum |= cursor.GetCursorKind() == CXCursorKind.CXCursor_FlagEnum;
                return CXChildVisitResult.CXChildVisit_Continue;
            }

            var enumItemDescriptor = new EnumerationItem
            {
                Name = cursor.GetCursorSpelling().ToString(),
                Value = cursor.GetEnumConstantDeclValue(),
                Comment = GetComment(cursor)
            };
            @enum.Items.Add(enumItemDescriptor);
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        // Cross-plat hack:
        // For whatever reason, libclang detects untyped enums (i.e. your average 'enum X { A, B }')
        // as uints on Linux and ints on Windows.
        // Since we want to have the same generated code everywhere, we try to force 'int'
        // if it doesn't change semantics, i.e. if all enum values are in the right range.
        // Remember that 2's complement ints use the same binary representation as uints for positive numbers.

        var minValue = @enum.Items.Select(x => x.Value).Min();

        if (minValue < 0)
        {
            switch (@enum.InheritanceType)
            {
                case "uint":
                    @enum.InheritanceType = "int";
                    break;
                case "ushort":
                    @enum.InheritanceType = "short";
                    break;
                case "ulong":
                    @enum.InheritanceType = "long";
                    break;
                case "byte":
                    @enum.InheritanceType = "sbyte";
                    break;
            }
        }
        else
        {
            switch (@enum.InheritanceType)
            {
                case "int":
                    @enum.InheritanceType = "uint";
                    break;
                case "short":
                    @enum.InheritanceType = "ushort";
                    break;
                case "long":
                    @enum.InheritanceType = "ulong";
                    break;
                case "sbyte":
                    @enum.InheritanceType = "byte";
                    break;
            }
        }

        AddDeclaration(@enum);

        return CXChildVisitResult.CXChildVisit_Continue;
    }

    private CXChildVisitResult VisitStruct(QBCursor cursor, QBCursor parent, QBClientData data)
    {
        _fieldPosition = 0;

        if (cursor.IsCursorDefinition() == 0)
        {
            var definition = cursor.GetCursorDefinition();
            if (definition.Cursor_isNull() == 0 && !definition.IsInSystemHeader())
            {
                cursor = definition;
            }
        }

        var structName = cursor.GetCursorSpelling().ToString();

        // struct names can be empty, and so we visit its sibling to find the name
        if (string.IsNullOrEmpty(structName))
        {
            var forwardDeclaringVisitor = new ForwardDeclarationVisitor(cursor);
            cursor.GetCursorSemanticParent().VisitChildren((nuint)forwardDeclaringVisitor.VisitorPtr.ToPointer(),
                new QBClientData());
            // cursor.GetCursorSemanticParent().VisitChildren(forwardDeclaringVisitor.VisitorPtr.ToPointer(),
            //     new QBClientData());
            structName = forwardDeclaringVisitor.ForwardDeclarationCursor.GetCursorSpelling().ToString();

            if (string.IsNullOrEmpty(structName))
            {
                structName = "_";
            }
        }

        if (_visitedStructs.Contains(structName))
        {
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        var @class = new Class
        {
            Name = structName,
            OriginalName = structName,
            ClassType = ClassType.Struct,
            Location = ClangUtils.GetCurrentCursorLocation(cursor),
            Comment = GetComment(cursor)
        };

        var kind = cursor.GetCursorKind();
        if (kind == CXCursorKind.CXCursor_UnionDecl)
        {
            @class.ClassType = ClassType.Union;
        }

        foreach (var field in GetFields(cursor))
        {
            VisitStructField(field);
        }

        void VisitStructField(QBCursor cursor)
        {
            var fieldName = cursor.GetCursorSpelling().ToString();
            //var cursorType0 = clang.getCanonicalType(clang.getCursorType(cxCursor));
            var cursorType = cursor.GetCursorType();
            var fieldType = cursorType.GetBindingType();
            if (string.IsNullOrEmpty(fieldName))
            {
                fieldName = "field" + this._fieldPosition;
            }

            var field = new Field
            {
                Name = fieldName,
                Type = fieldType,
                Index = _fieldPosition,
                Comment = GetComment(cursor)
            };
            @class.AddField(field);
            _fieldPosition++;
        }

        AddDeclaration(@class);

        _visitedStructs.Add(structName);

        return CXChildVisitResult.CXChildVisit_Continue;
    }

    /// <summary>The fields of a struct or union. Those of a nameless struct or union in it are among them where they lie
    /// one after another as in C; where they would not, it stays a member of its own.</summary>
    private static List<QBCursor> GetFields(QBCursor record)
    {
        var members = GetMembers(record);
        if (record.GetCursorKind() == CXCursorKind.CXCursor_UnionDecl || !members.Any(IsNamelessRecord))
        {
            return members;
        }

        var fields = members.SelectMany(Flatten).ToList();
        return IsLaidOutInOrder(record, fields) ? fields : members;
    }

    /// <summary>A member, or the fields it stands for: all of a nameless struct, the first of a nameless union.</summary>
    private static IEnumerable<QBCursor> Flatten(QBCursor member)
    {
        if (!IsNamelessRecord(member))
        {
            return [member];
        }

        var members = GetMembers(member);
        if (member.GetCursorKind() == CXCursorKind.CXCursor_UnionDecl)
        {
            // The largest member stands for the union, and only the first can: its fields come where the union begins.
            var isFirstLargest = members.Count > 0 &&
                members[0].GetCursorType().Type_getSizeOf() == member.GetCursorType().Type_getSizeOf();
            return isFirstLargest ? Flatten(members[0]) : [member];
        }

        return members.SelectMany(Flatten);
    }

    private static bool IsNamelessRecord(QBCursor cursor)
    {
        return cursor.Cursor_isAnonymousRecordDecl() != 0;
    }

    /// <summary>Whether the fields, each at the next place its alignment allows, lie where clang has them.</summary>
    private static bool IsLaidOutInOrder(QBCursor record, List<QBCursor> fields)
    {
        const long bitsInByte = 8;
        var end = 0L;
        var alignment = 1L;
        foreach (var field in fields)
        {
            if (field.GetCursorKind() != CXCursorKind.CXCursor_FieldDecl || field.Cursor_isBitField() != 0)
            {
                return false;
            }

            var type = field.GetCursorType();
            var offset = AlignUp(end, type.Type_getAlignOf());
            if (field.Cursor_getOffsetOfField() != offset * bitsInByte)
            {
                return false;
            }

            end = offset + type.Type_getSizeOf();
            alignment = Math.Max(alignment, type.Type_getAlignOf());
        }

        return AlignUp(end, alignment) == record.GetCursorType().Type_getSizeOf();
    }

    private static long AlignUp(long offset, long alignment)
    {
        return (offset + alignment - 1) / alignment * alignment;
    }

    /// <summary>The children of a struct or union but for its attributes.</summary>
    private static List<QBCursor> GetMembers(QBCursor record)
    {
        var members = new List<QBCursor>();
        VisitChildren(record, child =>
        {
            if (ClangNative.IsAttribute(child.GetCursorKind()) == 0)
            {
                members.Add(child);
            }
        });
        return members;
    }

    private static void VisitChildren(QBCursor cursor, Action<QBCursor> visit)
    {
        var visitor = new Delegates.CXCursorVisitor((child, _, _) =>
        {
            visit(child);
            return CXChildVisitResult.CXChildVisit_Continue;
        });
        cursor.VisitChildren((nuint)Marshal.GetFunctionPointerForDelegate(visitor).ToPointer(), new QBClientData());
        GC.KeepAlive(visitor);
    }

    private Dictionary<string, Enumeration> _enums = new Dictionary<string, Enumeration>();

    private CXChildVisitResult VisitVarDecl(QBCursor cursor, QBCursor parent, QBClientData data)
    {
        var cursorType = cursor.GetCursorType();
        if (cursorType.IsConstQualifiedType() == 1)
        {
            var decl = cursorType.GetTypeDeclaration();
            if (decl.Kind == CXCursorKind.CXCursor_NoDeclFound)
                return CXChildVisitResult.CXChildVisit_Continue;
                    
            var enumName = decl.ToString();

            if (!_enums.TryGetValue(enumName, out var @enum))
            {
                @enum = new Enumeration
                {
                    InheritanceType = "ulong",
                    Name = enumName,
                    OriginalName = enumName,
                    Location = ClangUtils.GetCurrentCursorLocation(cursor)
                };

                _enums.Add(@enumName, @enum);
                AddDeclaration(@enum);
            }
            var spelling = cursor.GetCursorSpelling().ToString();
            var result = cursor.Cursor_Evaluate();
            var enumValue = result.EvalResult_getAsLongLong();
            var enumItem = new EnumerationItem
            {
                Name = spelling,
                Value = enumValue
            };
            @enum.Items.Add(enumItem);
        }
            
        return CXChildVisitResult.CXChildVisit_Continue;
    }

    private CXChildVisitResult VisitTypedef(QBCursor cursor, QBCursor parent, QBClientData data)
    {
        var spelling = cursor.GetCursorSpelling().ToString();

        if (_visitedTypeDefs.Contains(spelling))
        {
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        _visitedTypeDefs.Add(spelling);

        var type = cursor.GetTypedefDeclUnderlyingType().GetCanonicalType();

        // we handle enums and records in struct and enum visitors with forward declarations also
        if (type.Kind is CXTypeKind.CXType_Record or CXTypeKind.CXType_Enum)
        {
            var typeName = type.ToString();
            var @class = _unit.AllClasses.FirstOrDefault(x => x.Name == typeName);
            if (@class == null)
            {
                typeName = ClangUtils.NormalizeTypeName(typeName);
                @class = _unit.AllClasses.FirstOrDefault(x => x.Name == typeName);
            }
            if (@class != null && @class.Name != spelling)
            {
                _unit.AddDummyType(spelling, @class.Name);
            }
            else if (@class == null && type.Kind == CXTypeKind.CXType_Enum)
            {
                _unit.AddDummyType(spelling, typeName);
            }

            return CXChildVisitResult.CXChildVisit_Continue;
        }

        // no idea what this is? -- template stuff?
        if (type.Kind == CXTypeKind.CXType_Unexposed)
        {
            var canonical = type.GetCanonicalType();
            if (canonical.Kind == CXTypeKind.CXType_Unexposed)
            {
                return CXChildVisitResult.CXChildVisit_Continue;
            }
        }

        if (type.Kind == CXTypeKind.CXType_Pointer)
        {
            var pointee = type.GetPointeeType();
            if (pointee.Kind is CXTypeKind.CXType_Record or CXTypeKind.CXType_Void)
            {
                var pointeeName = ClangUtils.NormalizeTypeName(pointee.ToString());

                var @class = new Class
                {
                    Location = ClangUtils.GetCurrentCursorLocation(cursor),
                    Name = spelling,
                    OriginalName = spelling,
                    IsTypedef = true,
                    IsPointer = true,
                    ClassType = ClassType.Class,
                    NativeStruct = OpaqueStruct(pointeeName),
                    Comment = GetComment(cursor)
                };

                if (@class.NativeStruct == null)
                {
                    var @struct = (Class)@class.Clone();
                    @struct.ClassType = ClassType.Struct;
                    var field1 = new Field();
                    field1.AccessSpecifier = AccessSpecifier.Public;
                    field1.Name = "pointer";
                    field1.Type = new PointerType() { Pointee = new BuiltinType(PrimitiveType.Void) };
                    @struct.AddField(field1);
                    AddDeclaration(@struct);
                    @class.NativeStruct = @struct;
                }

                @class.NativeStruct.LinkedTo = @class;

                var dependentType = new DependentNameType(@class.Name, pointeeName);
                dependentType.Declaration = @class;
                @class.UnderlyingNativeType = dependentType;

                var field = new Field();
                field.AccessSpecifier = AccessSpecifier.Internal;
                field.Name = "__Instance";
                field.Type = new CustomType(@class.NativeStruct.Name);
                field.Type.Declaration = @class.NativeStruct;

                @class.AddField(field);
                var inputParameter = new Parameter(field.Name);
                inputParameter.Type = field.Type;
                inputParameter.Parent = @class;
                inputParameter.ParameterKind = ParameterKind.Readonly;

                var op = new Operator();
                op.Class = @class;
                op.FieldName = field.Name;
                op.Type = field.Type;
                op.TransformationKind = TransformationKind.FromClassToValue;
                op.OperatorKind = OperatorKind.Implicit;
                @class.Operators.Add(op);

                op = new Operator();
                op.Class = @class;
                op.FieldName = field.Name;
                op.Type = field.Type;
                op.TransformationKind = TransformationKind.FromValueToClass;
                op.OperatorKind = OperatorKind.Implicit;
                op.PassValueToConstructor = true;
                @class.Operators.Add(op);

                var defaultCtr = new Constructor() { Class = @class, IsDefault = true };
                @class.Constructors.Add(defaultCtr);

                var ctr = new Constructor() { Class = @class };
                ctr.InputParameters.Add(inputParameter);
                @class.Constructors.Add(ctr);

                AddDeclaration(@class);

                return CXChildVisitResult.CXChildVisit_Continue;
            }

            if (pointee.Kind == CXTypeKind.CXType_FunctionProto)
            {
                var callback = new Delegate();
                callback.Location = ClangUtils.GetCurrentCursorLocation(cursor);
                callback.CallingConvention = pointee.GetCallingConvention();
                callback.ReturnType = pointee.GetResultType().GetBindingType();
                callback.Name = spelling;
                callback.Comment = GetComment(cursor);

                uint argumentCounter = 0;

                _functionPtr = VisitFunctionProtoNative;

                cursor.VisitChildren((nuint)Marshal.GetFunctionPointerForDelegate(_functionPtr).ToPointer(), new QBClientData());

                CXChildVisitResult VisitFunctionProtoNative(CXCursor cxCursor, CXCursor parent, CXClientData clientData)
                {
                    return VisitFunctionProto(cxCursor, parent, clientData);
                }

                CXChildVisitResult VisitFunctionProto(QBCursor cxCursor, QBCursor parent, QBClientData clientData)
                {
                    if (cxCursor.Kind == CXCursorKind.CXCursor_ParmDecl)
                    {
                        var argumentDescriptor = ClangUtils.ArgumentHelper(pointee, cxCursor, argumentCounter);
                        argumentCounter++;
                        argumentDescriptor.Parent = callback;
                        callback.Parameters.Add(argumentDescriptor);
                    }

                    return CXChildVisitResult.CXChildVisit_Continue;
                }

                AddDeclaration(callback);

                return CXChildVisitResult.CXChildVisit_Continue;
            }
        }

        if (type.IsPODType() != 0)
        {
            // POD - plain old data type (C++ 3.9p10)
            var podType = type.GetPrimitiveType();

            var @class = new Class
            {
                ClassType = ClassType.Struct,
                Location = ClangUtils.GetCurrentCursorLocation(cursor),
                Name = spelling,
                OriginalName = spelling,
                IsTypedef = true,
                IsSimpleType = true,
                Comment = GetComment(cursor)
            };

            var builtinType = new BuiltinType();
            builtinType.Declaration = @class;
            builtinType.Type = podType;

            @class.UnderlyingNativeType = builtinType;

            var field = new Field();
            field.Name = "value";
            field.Type = builtinType;

            @class.AddField(field);

            var op = new Operator
            {
                Class = @class,
                FieldName = field.Name,
                Type = field.Type,
                TransformationKind = TransformationKind.FromClassToValue,
                OperatorKind = OperatorKind.Implicit
            };
            @class.Operators.Add(op);

            op = new Operator
            {
                Class = @class,
                FieldName = field.Name,
                Type = field.Type,
                TransformationKind = TransformationKind.FromValueToClass,
                OperatorKind = OperatorKind.Implicit
            };
            @class.Operators.Add(op);

            AddDeclaration(@class);
        }

        return CXChildVisitResult.CXChildVisit_Continue;
    }

    private CXChildVisitResult VisitFunction(QBCursor cursor, QBCursor parent, QBClientData data)
    {
        var functionName = cursor.GetCursorSpelling().ToString();

        if (_visitedFunctions.Contains(functionName))
        {
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        _visitedFunctions.Add(functionName);
        var function = ClangUtils.GetFunctionInfo(cursor);
        function.Comment = GetComment(cursor);
        function.Location = ClangUtils.GetCurrentCursorLocation(cursor);
        AddDeclaration(function);

        return CXChildVisitResult.CXChildVisit_Continue;
    }

    private CXChildVisitResult VisitMacro(QBCursor cursor, QBCursor parent, QBClientData data)
    {
        var spelling = cursor.GetCursorSpelling();
        var macroName = spelling.ToString();
        if (_visitedMacros.Contains(spelling.ToString()))
        {
            return CXChildVisitResult.CXChildVisit_Continue;
        }

        _visitedMacros.Add(macroName);

        var macro = new Macro();
        macro.Location = ClangUtils.GetCurrentCursorLocation(cursor);
        macro.Name = macroName;
        macro.IsBuiltIn = cursor.Cursor_isMacroBuiltin() != 0;
        macro.IsFunctionLike = cursor.Cursor_isMacroFunctionLike() != 0;
        macro.Comment = GetComment(cursor);

        var extCur = cursor.GetCursorExtent();
        _translationUnit.Tokenize(extCur, out var tokens, out uint numTokens);

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (i == 0)
            {
                continue;
            }

            var tkn = new MacroToken
            {
                Item = _translationUnit.GetTokenSpelling(token).ToString(),
                TokenKind = (MacroTokenKind)token.GetTokenKind()
            };
            macro.Value += tkn.Item;
            macro.Tokens.Add(tkn);
        }

        if (!string.IsNullOrEmpty(macro.Value))
        {
            AddDeclaration(macro);
        }

        return CXChildVisitResult.CXChildVisit_Continue;
    }

    private Comment GetComment(QBCursor cursor)
    {
        if (!_unit.Module.KeepComments)
        {
            return null;
        }

        var cxComment = cursor.Cursor_getParsedComment();
        var commentKind = cxComment.Comment_getKind();

        if (commentKind == CXCommentKind.CXComment_Null)
        {
            return null;
        }

        var briefText = cursor.Cursor_getBriefCommentText().ToString();
        var rawComment = cursor.Cursor_getRawCommentText().ToString();

        var comment = new Comment()
        {
            BriefText = briefText,
            Text = rawComment,
            Kind = (RawCommentKind)commentKind
        };

        return comment;
    }

    private void AddDeclaration(DeclarationUnit declaration)
    {
        declaration.Owner = _unit;
        _unit.AddDeclaration(declaration);
    }

    public void Dispose()
    {
        if (_index == null)
            return;
        
        _index.DisposeIndex();
        _index = null;
    }
}