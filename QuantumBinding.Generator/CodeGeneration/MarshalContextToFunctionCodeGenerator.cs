using System;
using System.Collections.Generic;
using System.Linq;
using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.Types;
using Delegate = QuantumBinding.Generator.AST.Delegate;

namespace QuantumBinding.Generator.CodeGeneration;

public class MarshalContextToFunctionCodeGenerator : TextGenerator
{
    private int _currentParameterIndex;
    private string _spanBufferName = "mainBuffer";
    private string _spanBufferCursorName = "currentCursor";
    private bool _isInstanceMethod;
    
    public TypePrinter TypePrinter { get; }

    public TranslationUnit CurrentTranslationUnit { get; }

    protected string ConversionMethodName { get; set; }
    
    protected BindingOptions Options { get; set; }
    
    protected Method Method { get; set; }
    
    protected Queue<Action> PostActions { get; set; }

    protected Stack<Action> ScopeClosers { get; } = new();
    
    protected List<Parameter> NativeParameters { get; set; }
    
    protected bool IsInstanceMethod => _isInstanceMethod;
    
    protected int CurrentParameterIndex => _currentParameterIndex;
    
    protected bool IsSimpleMethod { get; set; }
    
    protected TargetRuntime TargetRuntime => CurrentTranslationUnit.Module.TargetRuntime;
    
    public MarshalContextToFunctionCodeGenerator(
        BindingOptions options,
        TranslationUnit translationUnit,
        string conversionMethodName)
    {
        PostActions = new Queue<Action>();
        NativeParameters = new List<Parameter>();
        Options = options;
        TypePrinter = new CSharpTypePrinter(options);
        TypePrinter.PushModule(translationUnit.Module);
        CurrentTranslationUnit = translationUnit;
        ConversionMethodName = conversionMethodName;
    }

    public virtual TypePrinterResult GenerateMarshalBody(Method method)
    {
        Clear();
        
        PostActions.Clear();
        ScopeClosers.Clear();
        NativeParameters.Clear();
        Method = method;
        
        var parameters = method.Parameters.ToList();
        if (method.Class != null && method.Function.Parameters.Count > 0)
        {
            var instanceParameter = (Parameter)method.Function.Parameters[0].Clone();
            instanceParameter.Type.Declaration = method.Class;
            parameters.Insert(0, instanceParameter);
        }
            
        bool isVoid = method.ReturnType.IsPrimitiveTypeEquals(PrimitiveType.Void);

        var returnType = "void";
        if (!isVoid)
        {
            TypePrinter.PushMarshalType(MarshalTypes.MethodParameter);
            var wrappedType = method.ReturnType.Visit(TypePrinter);
            TypePrinter.PopMarshalType();
            returnType = $"{wrappedType}";
        }

        if (!IsSimpleMethod)
        {
            WriteLine($"ref {SpanClassName}<byte> {_spanBufferCursorName} = ref {_spanBufferName};");
        }

        int index = 0;
        _isInstanceMethod = method.Class != null && !method.IsStatic && !method.IsExtensionMethod;

        for (var paramIndex = 0; paramIndex < method.Function.Parameters.Count; paramIndex++)
        {
            _currentParameterIndex = paramIndex;
            var parameter = method.Function.Parameters[_currentParameterIndex];
            var classDecl = parameter.Type.Declaration as Class;

            if (parameter.Type.IsPointerToBuiltInType(out var primType))
            {
                classDecl = null;
            }

            // A call that fails may leave the count unwritten: the one there before would then be read as elements.
            if (IsLengthOfOutArray(parameter))
            {
                WriteLine($"{parameter.Name} = {Default};");
            }

            var argumentName = $"arg{index++}";
            ProcessParameter(parameter, argumentName);
        }

        switch (isVoid)
        {
            case false when PostActions.Count == 0 && method.ReturnType.IsString():
                Write("var result = ");
                break;
            case false when method.ReturnType.IsPointerToStructOrUnion():
                Write("var result = ");
                PostActions.Enqueue(ConvertReturnType);
                break;
            case false when method.ReturnType.IsPointerToClass(out var @class):
                Write("var result = ");
                PostActions.Enqueue(ConvertReturnType);
                break;
            case false when method.ReturnType.IsPointerToVoid(out var depth):
                Write("var result = ");
                break;
            case false when PostActions.Count == 0:
                Write("return ");
                break;
            case false when PostActions.Count > 0:
                Write("var result = ");
                break;
        }

        var @namespace = method.Function.Namespace;

        if (method.IsInstanceMethod && method.Class.IsDispatchable && method.Class.DispatchTable != null && !method.Class.DispatchTable.FunctionsToIgnore.Contains(method.Function.Name))
        {
            var parametersSting = TypePrinter.VisitParameters(NativeParameters, MarshalTypes.NativeFunctionCall);
            if (method.IsExtensionMethod || method.IsStatic)
            {
                Write($"{method.Parameters.First().Name}.{method.Class.DispatchFieldName}.{method.Function.Name}({parametersSting});");
            }
            else
            {
                Write($"{method.Class.DispatchFieldName}.{method.Function.Name}({parametersSting});");
            }
        }
        else
        {
            var functionCall =
                $"{@namespace}.{CurrentTranslationUnit.Module.InteropClassName}.{method.Function.Name}({TypePrinter.VisitParameters(NativeParameters, MarshalTypes.NativeFunctionCall)});";
            Write(functionCall);
        }
        
        NewLine();

        var hasPostActions = PostActions.Count > 0;
        while (PostActions.Count > 0)
        {
            var action = PostActions.Dequeue();
            action?.Invoke();
        }

        if (hasPostActions && !isVoid && !method.ReturnType.IsPointerToStructOrUnion() && !method.ReturnType.IsPointerToClass(out _))
        {
            if (method.ReturnType.IsString())
            {
                WriteLine($"return new string(result);");
            }
            else
            {
                WriteLine("return result;");
            }
        }
        else if (method.ReturnType.IsPointerToVoid(out var depth))
        {
            WriteLine($"return ({PrimitiveType.Nuint.GetDisplayName()})result;");
        }
        else if (method.ReturnType.IsString())
        {
            WriteLine($"return new string(result);");
        }

        while (ScopeClosers.Count > 0)
        {
            ScopeClosers.Pop().Invoke();
        }

        return ToString();
    }

    private bool IsLengthOfOutArray(Parameter parameter)
    {
        return parameter.ParameterKind == ParameterKind.Out && Method.Function.Parameters.Any(other =>
            other.ParameterKind == ParameterKind.Out &&
            other.Type.IsPointerToArray(out var array, out _) &&
            array.ArraySizeSource == parameter.Name);
    }

    protected virtual void ProcessParameter(Parameter parameter, string argumentName)
    {
        if (parameter.Type.Declaration == null)
        {
            MarshalSimpleType(parameter, argumentName);
        }
        else
        {
            MarshalComplexType(parameter, parameter.Type.Declaration, argumentName);
        }
    }

    protected void MarshalSimpleType(Parameter parameter, string argumentName)
    {
        if (parameter.Type.IsConstArray(out int arraySize))
        {
            WriteLine(
                $"if ({parameter.Name} == null || {parameter.Name}.Length != {arraySize})");
            WriteOpenBraceAndIndent();
            WriteLine(
                $"throw new ArgumentOutOfRangeException(\"{parameter.Name}\", \"The dimensions of the provided array don't match the required size. Size should be = {arraySize}\");");
            UnindentAndWriteCloseBrace();
            
            CreateNativeParameter(parameter, argumentName, parameter.Type.Declaration);
            
            WriteConstArray(parameter, argumentName);
        }
        else if (parameter.Type.IsPointerToString())
        {
            if (parameter.Type.IsStringArray())
            {
                WritePointerToStringArray(parameter, argumentName);
            }
            else
            {
                WritePointerToString(parameter, argumentName);
            }

            CreateNativeParameter(parameter, argumentName, parameter.Type.Declaration);
        }
        else if (parameter.Type.IsPointerToArray(out var arrayType, out var depth))
        {
            WritePointerToArrayForBuiltInType(parameter, argumentName, arrayType, depth);
        }
        else if (parameter.Type.IsPointerToBuiltInType(out var prim) && !parameter.Type.IsPurePointer())
        {
            WritePointerToPrimitiveType(parameter, argumentName);
            if (parameter.ParameterKind is ParameterKind.Out or ParameterKind.Ref && !parameter.IsOverload)
            {
                argumentName = parameter.Name;
            }
        
            CreateNativeParameter(parameter, argumentName, null);
        }
        // The input parameter is void*, so we need to just pass it as is without any conversion
        else if (parameter.Type.IsPurePointer())
        {
            WritePointerToVoid(parameter, argumentName);
        }
        else if (parameter.Type.Declaration == null || !parameter.Type.IsPointer())
        {
            NativeParameters.Add(parameter);
        }
    }

    private void WritePointerToVoid(Parameter parameter, string argumentName)
    {
        var pointerType = parameter.Type as PointerType;
        var depth = pointerType.GetDepth();
        string conversionType = "nuint";
        if (pointerType.IsPointerToIntPtr())
        {
            conversionType = "nint";
        }
        
        if (parameter.ParameterKind is ParameterKind.Out or ParameterKind.Ref)
        {
            if (depth > 1)
            {
                depth--;
            }
            
            if (parameter.ParameterKind == ParameterKind.Out)
            {
                WriteLine($"void{GetPointerString(depth)} {argumentName} = {Default};");
            }
            else
            {
                WriteLine($"void{GetPointerString(depth)} {argumentName} = (void{GetPointerString(depth)}){parameter.Name};");
            }
            
            CreateNativeParameter(parameter, $"&{argumentName}", parameter.Type.Declaration);
            PostActions.Enqueue(() =>
            {
                WriteLine($"{parameter.Name} = ({conversionType}){argumentName};");
            });
        }
        else
        {
            WriteLine($"void{GetPointerString(depth)} {argumentName} = (void{GetPointerString(depth)}){parameter.Name};");
            CreateNativeParameter(parameter, argumentName, parameter.Type.Declaration);
        }
    }

    protected virtual void MarshalComplexType(Parameter parameter, Declaration declaration, string argumentName)
    {
        if (declaration is Class classDecl)
        {
            if (_currentParameterIndex == 0 && IsInstanceMethod)
            {
                classDecl = Method.Class;
            }
            else
            {
                var p = Method.Parameters.FirstOrDefault(x => x.Id == parameter.Id);
                classDecl = p.Type.Declaration as Class;
            }
            
            if (classDecl.ClassType == ClassType.Class && !parameter.Type.IsPointerToArray())
            {
                if (classDecl == Method.Class && parameter.Index == 0)
                {
                    if (Method.IsExtensionMethod)
                    {
                        argumentName = parameter.Name;
                    }
                    else if (IsInstanceMethod)
                    {
                        argumentName = "this";
                    }
                }

                MarshalClass(parameter, argumentName, classDecl);
            }
            else //arrays of structs, structs, unions, PODs (plain old data => primitive types)
            {
                var type = parameter.Type;
                if (type.IsPointer())
                {
                    if (type.IsPointerToArray(out var arrayType, out var depth))
                    {
                        WritePointerToArray(parameter, argumentName, classDecl, arrayType, depth);
                    }
                    else if (type.IsPointerToStructOrUnion() && !classDecl.IsSimpleType)
                    {
                        MarshalPointerToStruct(parameter, argumentName, classDecl);
                    }
                    else //Pointer to primitive type like int, long, float or very simple struct.
                    {
                        WritePointerToSimpleType(parameter, argumentName, classDecl);
                    }
                }
                else if (classDecl.IsWrapper)
                {
                    WriteWrappedStruct(parameter, argumentName, classDecl);
                }
                else // structs without pointers, simple types
                {
                    if (parameter.ParameterKind == ParameterKind.Out && !classDecl.IsSimpleType)
                    {
                        TypePrinter.PushMarshalType(MarshalTypes.MethodParameter);
                        var t = parameter.Type.Visit(TypePrinter);
                        TypePrinter.PopMarshalType();
                        WriteLine(
                            $"{parameter.Type.Declaration.Namespace}.{t} {argumentName};");

                        PostActions.Enqueue(() => ConvertOutStructToClass(parameter, argumentName, classDecl));
                    }
                    else
                    {
                        argumentName = parameter.Name;
                    }

                    CreateNativeParameter(parameter, argumentName, classDecl);
                }
            }
        }
        else if (declaration is Delegate @delegate)
        {
            argumentName = parameter.Name;
            CreateNativeParameter(parameter, argumentName, declaration);
        }
        else if (declaration is Enumeration enumeration)
        {
            WriteEnumeration(parameter, argumentName, enumeration);
        }
    }
    
    private void WritePointerToString(Parameter parameter, string argumentName)
    {
        var isUnicode = parameter.Type.IsUnicodeString();
        var isUnicodeString = isUnicode.ToString().ToLower();
        var ptr = parameter.Type as PointerType;
        var pointerString = GetPointerString(ptr.GetDepth());
        var conversionString = isUnicode ? $"char{pointerString}" : $"sbyte{pointerString}";
        WriteLine($"var {argumentName} = {MarshalContextStringToPointer}({parameter.Name}, ref {_spanBufferCursorName});");
    }
    
    private void WritePointerToStringArray(Parameter parameter, string argumentName)
    {
        var isUnicode = parameter.Type.IsUnicodeString();
        var isUnicodeString = isUnicode.ToString().ToLower();
        var ptr = parameter.Type as PointerType;
        var pointerString = GetPointerString(ptr.GetDepth());
        var conversionString = isUnicode ? $"char{pointerString}" : $"sbyte{pointerString}";
        WriteLine(
            $"var {argumentName} = {MarshalContextStringArrayToDoublePointer}({parameter.Name}, ref {_spanBufferCursorName});");
    }
    
    public void MarshalClass(Parameter parameter, string argumentName, Class classDecl)
    {
        if (parameter.ParameterKind != ParameterKind.Out && !parameter.Type.IsPointerToArray())
        {
            if (classDecl == Method.Class && parameter.Index == 0)
            {
                if (Method.IsStatic)
                {
                    WriteLine($"var {argumentName} = {parameter.Name};");
                }
                else if (parameter.Type.IsPointer())
                {
                    argumentName = $"nativeInstance";
                    WriteLine($"var {argumentName} = GetNativeValue();");

                    argumentName = $"&{argumentName}";
                }
            }
            else
            {
                if (parameter.Type.IsPointer())
                {
                    WriteLine($"{SpanClassName}<{classDecl.NativeStruct.FullName}> {argumentName}Span = {StackAlloc} {classDecl.NativeStruct.Name}[1];");
                    WriteLine($"{argumentName}Span[0] = {parameter.Name};");
                    WriteLine($"var {argumentName} = ({classDecl.NativeStruct.Name}*){UnsafeClassName}.AsPointer(ref {MemoryMarshalClassName}.GetReference({argumentName}Span));");
                    if (parameter.ParameterKind == ParameterKind.Ref)
                    {
                        PostActions.Enqueue(() => ConvertPointerToClassOrStruct(parameter, argumentName, classDecl));
                    }
                }
                else
                {
                    TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
                    WriteLine(
                        $"var {argumentName} = {parameter.Name} == null ? new {parameter.Type.Visit(TypePrinter)}() : ({classDecl.NativeStruct.Name}){parameter.Name};");
                    TypePrinter.PopMarshalType();
                }
            }
        }
        else if (parameter.Type.IsPointerToArray())
        {
            var pointer = parameter.Type as PointerType;
            var currentArray = pointer.Pointee as ArrayType;
            var arrayLength = currentArray.ArraySizeSource;
            if (string.IsNullOrEmpty(arrayLength))
            {
                arrayLength = $"{parameter.Name}.Length";
            }

            if (parameter.ParameterKind != ParameterKind.Out)
            {
                WriteLine(
                    $"var {argumentName} = {parameter.Name}.IsEmpty ? null : new {classDecl.NativeStruct.FullName}[{arrayLength}];");

                if (parameter.ParameterKind == ParameterKind.Ref)
                {
                    PostActions.Enqueue(
                        () => ImplicitTwoWayArrayTypeConversion(parameter, classDecl, argumentName, arrayLength));
                }
                else if (parameter.ParameterKind == ParameterKind.In)
                {
                    ImplicitTwoWayArrayTypeConversion(parameter, classDecl, argumentName, arrayLength);
                }
            }
            else if (parameter.ParameterKind == ParameterKind.Out)
            {
                if (!string.IsNullOrEmpty(arrayLength))
                {
                    WriteLine($"IntPtr {argumentName} = IntPtr.Zero;");
                    PostActions.Enqueue(() => ConvertPointerToWrappedStructArray(parameter, argumentName, classDecl, currentArray));
                }
                else
                {
                    // TODO check this code for completeness
                    argumentName = parameter.Name;
                }
            }
        }
        else
        {
            TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
            TypePrinter.PushParameter(parameter);
            var argumentType = parameter.Type.Visit(TypePrinter);
            TypePrinter.PopParameter();
            TypePrinter.PopMarshalType();
            WriteLine($"{argumentType.Type} {argumentName} = {Default};");
            WritePredefinedFields(argumentName, classDecl.NativeStruct ?? classDecl);
            var argName = argumentName;
            PostActions.Enqueue(() => ConvertOutStructToClass(parameter, argName, classDecl));
            argumentName = $"&{argumentName}";
        }

        CreateNativeParameter(parameter, argumentName, classDecl);
    }
    
    void ImplicitTwoWayArrayTypeConversion(Parameter parameter, Class classDecl, string argumentName, string arrayLength)
    {
        if (parameter.ParameterKind is ParameterKind.Out)
        {
            WriteLine($"{parameter.Name} = new {classDecl.Name}[{arrayLength}];");
        }
        
        if (parameter.ParameterKind is ParameterKind.Out or ParameterKind.Ref)
        {
            MarshalPointerToManagedArray();
        }
        else
        {
            WriteLine($"if (!{parameter.Name}.IsEmpty)");
            WriteOpenBraceAndIndent();
            MarshalArrayToNative();
            UnindentAndWriteCloseBrace();
        }

        void MarshalArrayToNative()
        {
            if (classDecl.IsSimpleType)
            {
                string nativeTypeName = classDecl.FullName;
                string totalBytes = $"{argumentName}Bytes";

                WriteLine($"int {totalBytes} = {parameter.Name}.Length * sizeof({nativeTypeName});");
                WriteLine($"{argumentName} = ({nativeTypeName}*){UnsafeClassName}.AsPointer(ref {MemoryMarshalClassName}.GetReference({_spanBufferCursorName}.Slice(0, {totalBytes})));");
                WriteLine($"{_spanBufferCursorName} = {_spanBufferCursorName}.Slice({totalBytes});");
                WriteLine($"fixed (void* pSource = {parameter.Name})");
                WriteOpenBraceAndIndent();
                WriteLine($"{UnsafeClassName}.CopyBlock({argumentName}, pSource, (uint){totalBytes});");
                UnindentAndWriteCloseBrace();
            }
            else if (classDecl.IsWrapper)
            {
                WriteLine(
                    $"{argumentName} = {MarshalContextUtilsWrapperArrayToPointer}<{classDecl.FullName}, {classDecl.NativeStruct.FullName}>({parameter.Name}, ref {_spanBufferCursorName});");
            }
            else
            {
                WriteLine($"{argumentName}Span = {StackAlloc} {classDecl.NativeStruct.FullName}[(int){arrayLength}];");
                WriteLine(
                    $"{MarshalContextUtilsArrayOfHandleWrappers}<{classDecl.FullName}, {classDecl.NativeStruct.FullName}>({parameter.Name}, {argumentName}Span);");
                WriteLine(
                    $"{argumentName} = ({classDecl.NativeStruct.FullName}*){UnsafeClassName}.AsPointer(ref {MemoryMarshalClassName}.GetReference({argumentName}Span));");
            }
        }

        void MarshalPointerToManagedArray()
        {
            WriteLine($"for (var i = 0; i < {arrayLength}; ++i)");
            WriteOpenBraceAndIndent();
            if (classDecl.IsWrapper)
            {
                WriteLine($"{parameter.Name}[i] = new {classDecl.Name}({argumentName}[i]);");
            }
            else
            {
                WriteLine($"{parameter.Name}[i] = {argumentName}[i];");
                
                if (classDecl.ClassType == ClassType.Class && classDecl.IsDispatchable && !classDecl.IsDispatchTableOwner)
                {
                    WriteLine($"{parameter.Name}[i].{classDecl.DispatchFieldName} = this.{classDecl.DispatchFieldName};");
                }
            }
            UnindentAndWriteCloseBrace();
        }
    }

    protected void ConvertPointerToWrappedStructArray(Parameter parameter, string argumentName, Class classDecl,
        ArrayType array)
    {
        var arrayLength = array.ArraySizeSource;
        if (string.IsNullOrEmpty(arrayLength))
        {
            arrayLength = $"{parameter.Name}.Length";
        }

        if (parameter.ParameterKind == ParameterKind.Out)
        {
            WriteLine($"{parameter.Name} = new {classDecl.FullName}[{arrayLength}];");
        }
        else if (parameter.ParameterKind == ParameterKind.Ref)
        {
            WriteLine($"if({parameter.Name} == null)");
            WriteOpenBraceAndIndent();
            WriteLine($"{parameter.Name} = new {classDecl.FullName}[{arrayLength}];");
            UnindentAndWriteCloseBrace();
        }

        WriteLine($"for (var i = 0U; i < {arrayLength}; ++i)");
        WriteOpenBraceAndIndent();
        WriteLine($"{parameter.Name}[i] = new {classDecl.FullName}({argumentName}[i]);");
        UnindentAndWriteCloseBrace();
    }
    
    protected void MarshalPointerToStruct(Parameter parameter, string argumentName, Class classDecl)
    {
        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        TypePrinter.PushParameter(parameter);
        var interopType = parameter.Type.Visit(TypePrinter);
        var nativeType = $"{parameter.Type.Declaration.Namespace}.{interopType.Type}";
        interopType = $"{parameter.Type.Declaration.Namespace}.{interopType}";
        TypePrinter.PopParameter();
        TypePrinter.PopMarshalType();

        if (parameter.ParameterKind is ParameterKind.In or ParameterKind.Readonly or ParameterKind.Ref)
        {
            switch (classDecl.ClassType)
            {
                case ClassType.StructWrapper:
                case ClassType.UnionWrapper:
                    if (_currentParameterIndex == 0 && Method.IsInstanceMethod)
                    {
                        var parameterName = CurrentParameterIndex == 0 ? "this" : parameter.Name;
                        if (Method.GenerateMarshalContext)
                        {
                            WriteLine(
                                $"var {argumentName} = {MarshalContextUtilsStructToPointer}<{classDecl.FullName}, {nativeType}>({parameterName}, ref {_spanBufferCursorName});");
                        }
                        else
                        {
                            WriteLine($"{SpanClassName}<byte> {argumentName}Span = {StackAlloc} byte[GetSize()];");
                            WriteLine(
                                $"var {argumentName} = {MarshalContextUtilsStructToPointer}<{classDecl.FullName}, {nativeType}>({parameterName}, ref {argumentName}Span);");
                        }
                    }
                    else
                    {
                        if (parameter.Type.IsDoublePointer())
                        {
                            WriteLine(
                                $"var {argumentName} = {MarshalContextUtilsStructToDoublePointer}<{classDecl.FullName}, {nativeType}>({parameter.Name}, ref {_spanBufferCursorName});");
                        }
                        else
                        {
                            WriteLine(
                                $"var {argumentName} = {MarshalContextUtilsStructToPointer}<{classDecl.FullName}, {nativeType}>({parameter.Name}, ref {_spanBufferCursorName});");
                        }
                    }

                    break;
            }

            if (parameter.ParameterKind == ParameterKind.Ref)
            {
                PostActions.Enqueue(() => ConvertPointerToClassOrStruct(parameter, argumentName, classDecl));
            }
            CreateNativeParameter(parameter, argumentName, classDecl);
        }
        else if (parameter.ParameterKind == ParameterKind.Out)
        {
            var ptrType = parameter.Type as PointerType;
            var ptrDepth = ptrType.GetDepth();
            ptrDepth--;
            WriteLine($"{nativeType}{GetPointerString(ptrDepth)} {argumentName} = {Default};");
            PostActions.Enqueue(() => ConvertOutStructToClass(parameter, argumentName, classDecl));
            if (ptrDepth >= 1)
            {
                CreateNativeParameter(parameter, argumentName, classDecl);
            }
            else
            {
                WritePredefinedFields(argumentName, classDecl.NativeStruct ?? classDecl);
                CreateNativeParameter(parameter, $"&{argumentName}", classDecl);
            }
        }
    }
    
    protected void WritePointerToSimpleType(Parameter parameter, string argumentName, Class classDecl)
    {
        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        TypePrinter.PushParameter(parameter);
        var nativeType = parameter.Type.Visit(TypePrinter);
        TypePrinter.PopParameter();
        TypePrinter.PopMarshalType();
        if (parameter.ParameterKind is ParameterKind.In or ParameterKind.Readonly or ParameterKind.Ref)
        {
            switch (classDecl.ClassType)
            {
                case ClassType.Struct:
                case ClassType.Union:
                    WritePointerToPrimitiveType(parameter, argumentName);
                    break;
            }

            if (parameter.ParameterKind == ParameterKind.Ref)
            {
                PostActions.Enqueue(() => ConvertPointerToClassOrStruct(parameter, argumentName, classDecl));
            }
        }
        else if (parameter.ParameterKind == ParameterKind.Out)
        {
            if (classDecl.NativeStruct != null)
            {
                WriteLine($"{classDecl.NativeStruct.Name} {argumentName};");
                PostActions.Enqueue(() => ConvertOutStructToClass(parameter, argumentName, classDecl));
            }
            else if (classDecl.IsSimpleType)
            {
                WriteLine($"{nativeType.Type} {argumentName} = {Default};");
                var argName = argumentName;
                PostActions.Enqueue(() => ConvertOutStructToClass(parameter, argName, classDecl));
                argumentName = $"&{argumentName}";
            }
            else
            {
                argumentName = parameter.Name;
            }
        }
        
        CreateNativeParameter(parameter, argumentName, classDecl);
    }
    
    protected void WritePointerToArray(Parameter parameter, string argumentName, Class classDecl, ArrayType arrayType, uint pointerDepth)
    {
        var arraySizeSource = arrayType.ArraySizeSource;
        var arrayLength = $"{parameter.Name}.Length";
        if (!string.IsNullOrEmpty(arraySizeSource))
        {
            arrayLength = arraySizeSource;
        }

        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        TypePrinter.PushParameter(parameter);
        var typeStrResult = parameter.Type.Visit(TypePrinter);
        if (classDecl.NativeStruct != null)
        {
            typeStrResult.Type = classDecl.NativeStruct.Name;
        }
        TypePrinter.PopParameter();
        TypePrinter.PopMarshalType();
        
        if (parameter.ParameterKind is ParameterKind.In or ParameterKind.Readonly)
        {
            if (classDecl.ClassType == ClassType.Class)
            {
                WriteLine($"{classDecl.NativeStruct.Namespace}.{typeStrResult} {argumentName} = null;");
                WriteLine($"scoped {SpanClassName}<{classDecl.NativeStruct.FullName}> {argumentName}Span = {Default};");
                ImplicitTwoWayArrayTypeConversion(parameter, classDecl, argumentName, arrayLength);
            }
            else
            {
                if (classDecl.IsWrapper && classDecl.NativeStruct != null)
                {
                    WriteLine($"{classDecl.NativeStruct.Namespace}.{typeStrResult} {argumentName} = null;");
                    ImplicitTwoWayArrayTypeConversion(parameter, classDecl, argumentName, arrayLength);
                }
                else // assume that type is primitive (blittable), or we are using structs/unions and conversion is not needed  
                {
                    WriteLine(
                        $"var {argumentName} = {MarshalContextUtilsBlittableArray}<{typeStrResult.Type}>({parameter.Name}, ref {_spanBufferCursorName});");
                }
            }
        }
        else if (parameter.ParameterKind == ParameterKind.Ref)
        {
            arrayLength = $"{parameter.Name}.Length";
            if (classDecl.IsSimpleType)
            {
                WriteLine(
                    $"var {argumentName} = {MarshalContextUtilsBlittableArray}<{typeStrResult.Type}>({parameter.Name}, ref {_spanBufferCursorName});");
            }
            else if (classDecl.ClassType == ClassType.Class || classDecl.IsWrapper)
            {
                WriteOutputArray(argumentName, classDecl.NativeStruct.FullName, arrayLength);
                WritePredefinedFieldsOfArray(argumentName, classDecl.NativeStruct, arrayLength);
                PostActions.Enqueue(() => ImplicitTwoWayArrayTypeConversion(parameter, classDecl, argumentName, arrayLength));
            }
        }
        else if (parameter.ParameterKind == ParameterKind.Out)
        {
            if (Method.GenerateMarshalContext)
            {
                if (pointerDepth == 1)
                {
                    WriteOutputArray(argumentName, classDecl.NativeStruct.FullName, arrayLength);
                    WritePredefinedFieldsOfArray(argumentName, classDecl.NativeStruct, arrayLength);
                }
                else
                {
                    WriteLine($"{classDecl.NativeStruct.FullName}{typeStrResult.TypeSuffix} {argumentName} = {NullPointer};");
                }
            }
            else
            {
                if (classDecl.IsSimpleType)
                {
                    WriteLine($"{classDecl.FullName}{typeStrResult.TypeSuffix} {argumentName} = {Default};");
                }
                else
                {
                    WriteLine($"{classDecl.NativeStruct.FullName}{typeStrResult.TypeSuffix} {argumentName} = {Default};");
                }
            }
            
            if (classDecl.IsWrapper)
            {
                PostActions.Enqueue(() => ConvertPointerToWrappedStructArray(parameter, argumentName, classDecl, arrayType));
            }
            else
            {
                PostActions.Enqueue(() => ConvertPointerToArray(parameter, argumentName, classDecl, arrayType));
            }
        }

        CreateNativeParameter(parameter, argumentName, classDecl);
    }

    protected void WriteOutputArray(string argumentName, string type, string arrayLength)
    {
        var rented = $"{argumentName}Rented";
        var length = $"{argumentName}Length";
        var buffer = $"{argumentName}Buffer";
        WriteLine($"{type}[] {rented} = null;");
        WriteLine($"var {length} = (int){arrayLength};");
        WriteLine($"var {buffer} = (long){length} * sizeof({type}) <= {StackAllocThresholdPropertyName} ? {StackAlloc} {type}[{length}] : " +
                  $"({rented} = System.Buffers.ArrayPool<{type}>.Shared.Rent({length})).AsSpan(0, {length});");
        WriteLine($"if ({rented} != null)");
        PushIndent();
        WriteLine($"{buffer}.Clear();");
        PopIndent();
        WriteLine($"fixed ({type}* {argumentName} = {buffer})");
        WriteOpenBraceAndIndent();
        WriteLine("try");
        WriteOpenBraceAndIndent();
        ScopeClosers.Push(() =>
        {
            UnindentAndWriteCloseBrace();
            WriteLine("finally");
            WriteOpenBraceAndIndent();
            WriteLine($"if ({rented} != null)");
            PushIndent();
            WriteLine($"System.Buffers.ArrayPool<{type}>.Shared.Return({rented});");
            PopIndent();
            UnindentAndWriteCloseBrace();
            UnindentAndWriteCloseBrace();
        });
    }

    private void WriteConstArray(Parameter parameter, string argumentName)
    {
        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        TypePrinter.PushParameter(parameter);
        var typeStrResult = parameter.Type.Visit(TypePrinter);
        TypePrinter.PopParameter();
        TypePrinter.PopMarshalType();
        WriteLine(
            $"var {argumentName} = {MarshalContextUtilsBlittableArray}<{typeStrResult.Type}>({parameter.Name}, ref {_spanBufferCursorName});");
    }
    
    void ConvertPointerToArray(Parameter parameter, string argumentName, Class classDecl, ArrayType arrayType)
    {
        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        var type = parameter.Type.Visit(TypePrinter).Type;
        TypePrinter.PopMarshalType();
        
        var arrayLength = $"{parameter.Name}.Length";
        if (!string.IsNullOrEmpty(arrayType.ArraySizeSource))
        {
            arrayLength = arrayType.ArraySizeSource;
        }

        var classType = ClassType.Struct;
        if (classDecl is { IsSimpleType: false } &&
            !string.IsNullOrEmpty(classDecl.Namespace))
        {
            if (classDecl.ClassType == ClassType.Class)
            {
                classType = ClassType.Class;
            }
            type = $"{classDecl.FullName}";
        }

        WriteLine($"{parameter.Name} = new {type}[{arrayType.ArraySizeSource}];");
        
        if (classType is ClassType.Struct or ClassType.Class)
        {
            WriteLine($"for (var i = 0; i < (int){arrayLength}; ++i)");
            WriteOpenBraceAndIndent();
            if (classDecl.IsSimpleType)
            {
                WriteLine($"{parameter.Name}[i] = {argumentName}[i];");           
            }
            else
            {
                WriteLine(classType == ClassType.Class
                    ? $"{parameter.Name}[i] = {argumentName}[i];"
                    : $"{parameter.Name}[i] = new {type}({argumentName}[i]);");
                if (classType == ClassType.Class && classDecl.IsDispatchable && !classDecl.IsDispatchTableOwner)
                {
                    WriteLine($"{parameter.Name}[i].{classDecl.DispatchFieldName} = this.{classDecl.DispatchFieldName};");
                }
            }

            UnindentAndWriteCloseBrace();
        }
    }
    
    void WriteWrappedStruct(Parameter parameter, string argumentName, Class classDecl)
    {
        TypePrinter.PushMarshalType(MarshalTypes.MethodParameter);
        var interopType = parameter.WrappedType.Visit(TypePrinter).Type;
        TypePrinter.PopMarshalType();

        if (parameter.ParameterKind is ParameterKind.In or ParameterKind.Readonly or ParameterKind.Ref)
        {
            var inputParameterName = parameter.Name;
            if (parameter.ParameterKind is ParameterKind.In or ParameterKind.Readonly &&
                _currentParameterIndex == 0 &&
                _isInstanceMethod)
            {
                inputParameterName = "this";
            }
            WriteLine(
                $"var {argumentName} = {MarshalContextUtilsStructToNative}<{classDecl.FullName}, {classDecl.InteropNamespace}.{interopType}>({inputParameterName}, ref {_spanBufferCursorName});");
        }
        else if (parameter.ParameterKind == ParameterKind.Out)
        {
            WriteLine($"{parameter.WrappedType.Declaration.Name} {argumentName};");
            PostActions.Enqueue(() => ConvertOutStructToClass(parameter, argumentName, classDecl));
        }
        
        CreateNativeParameter(parameter, argumentName, classDecl);
    }
    
    private void ConvertPointerToClassOrStruct(Parameter parameter, string argumentName, Class classDecl)
    {
        WriteLine($"if ({argumentName} is not null)");
        WriteOpenBraceAndIndent();
        if (classDecl.IsWrapper)
        {
            if (parameter.ParameterKind == ParameterKind.Ref)
            {
                // A ref parameter is one the CALLER built: it may carry a chain of further objects that this call was
                // asked to fill. Replacing it with a fresh instance answered the top-level fields and silently dropped
                // everything hanging off it, so the object that goes in is the object that comes back out.
                WriteLine($"if ({parameter.Name} != null)");
                PushIndent();
                WriteLine($"{parameter.Name}.MarshalFrom(*{argumentName});");
                PopIndent();
                WriteLine($"else");
                PushIndent();
                WriteLine($"{parameter.Name} = new {classDecl.Owner.FullNamespace}.{classDecl.Name}(*{argumentName});");
                PopIndent();
            }
            else
            {
                WriteLine($"{parameter.Name} = new {classDecl.Owner.FullNamespace}.{classDecl.Name}(*{argumentName});");
            }
        }
        else
        {
            WriteLine($"{parameter.Name} = *{argumentName};");
        }
        UnindentAndWriteCloseBrace();
        WriteDefaultOutParameterInitialization(parameter);
    }
    
    private void WriteDefaultOutParameterInitialization(Parameter parameter)
    {
        if (parameter.ParameterKind == ParameterKind.Out)
        {
            WriteLine("else");
            PushIndent();
            WriteLine($"{parameter.Name} = {Default};");
            PopIndent();
        }
    }
    
    protected void WritePointerToArrayForBuiltInType(Parameter parameter, string argumentName, ArrayType arrayType, uint pointerDepth)
    {
        var arraySizeSource = arrayType.ArraySizeSource;
        var arrayLength = $"{parameter.Name}.Length";
        if (!string.IsNullOrEmpty(arraySizeSource))
        {
            arrayLength = arraySizeSource;
        }

        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        TypePrinter.PushParameter(parameter);
        var typeStrResult = parameter.Type.Visit(TypePrinter);
        var originalTypeStr = typeStrResult;
        if (typeStrResult.Type == "void")
        {
            typeStrResult = PrimitiveType.Nuint.GetDisplayName();
        }
        
        TypePrinter.PopParameter();
        TypePrinter.PopMarshalType();
        if (parameter.ParameterKind is ParameterKind.In or ParameterKind.Readonly)
        {
            if (pointerDepth == 1)
            {
                WriteLine(
                    $"var {argumentName} = {MarshalContextUtilsBlittableArray}<{typeStrResult.Type}>({parameter.Name}, ref {_spanBufferCursorName});");
            }
            else
            {
                WriteLine(
                    $"var {argumentName} = ({originalTypeStr}){MarshalContextUtilsBlittableArray}<{typeStrResult.Type}>({parameter.Name}, ref {_spanBufferCursorName});");
            }

        }
        else if (parameter.ParameterKind == ParameterKind.Ref)
        {
            WriteOutputArray(argumentName, typeStrResult.Type, arrayLength);

            PostActions.Enqueue(() => ConvertPointerToArrayOfNativeType(parameter, argumentName, typeStrResult.Type, arrayLength));
        }
        else if (parameter.ParameterKind == ParameterKind.Out)
        {
            WriteOutputArray(argumentName, typeStrResult.Type, arrayLength);
            PostActions.Enqueue(() => ConvertPointerToArrayOfNativeType(parameter, argumentName, typeStrResult.Type, arrayLength));
        }
        
        CreateNativeParameter(parameter, argumentName, null);
    }
    
    protected void ConvertPointerToArrayOfNativeType(Parameter parameter, string argumentName, string typeStrResult, string arrayLength)
    {
        if (parameter.ParameterKind == ParameterKind.Out)
        {
            // out T[] : the caller receives a fresh array, so assigning the newly unmarshalled array is correct.
            WriteLine($"{parameter.Name} = new {typeStrResult}[{arrayLength}];");
            WriteLine($"{parameter.Name} = {MarshalContextUtilsUnmarshalBlittableArray}({argumentName}, (long){arrayLength});");
        }
        else
        {
            // ref/in-out : the managed parameter is a caller-owned Span<T>. It is passed BY VALUE, so reassigning it
            // (as an array) is lost - the native data must be copied INTO the caller's buffer instead.
            WriteLine($"{MarshalContextUtilsCopyNativeToSpan}({argumentName}, (long){arrayLength}, {parameter.Name});");
        }
    }
    
    protected void WritePointerToPrimitiveType(Parameter parameter, string argumentName)
    {
        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        TypePrinter.PushParameter(parameter);
        var interopType = parameter.Type.Visit(TypePrinter);
        TypePrinter.PopParameter();
        TypePrinter.PopMarshalType();
        if (parameter.ParameterKind is ParameterKind.In or ParameterKind.Readonly || parameter.Type.IsPointerToSimpleType() || parameter.IsOverload)
        {
            WriteLine($"var {argumentName} = {StackAlloc} {interopType.Type}[1];");
            if (parameter.ParameterKind != ParameterKind.Out)
            {
                WriteLine($"*{argumentName} = {parameter.Name};");
            }
        }

        if (parameter.ParameterKind is ParameterKind.Ref or ParameterKind.Out && (parameter.Type.IsPointerToSimpleType() || parameter.IsOverload))
        {
            PostActions.Enqueue(() => ConvertOutPrimitiveTypePointerToValue(parameter, argumentName));
        }
    }
    
    protected void WritePointerToArrayOfPrimitiveTypes(Parameter parameter, ArrayType arrayType, string argumentName)
    {
        if (parameter.ParameterKind is ParameterKind.Out)
        {
            TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
            TypePrinter.PushParameter(parameter);
            var interopType = parameter.Type.Visit(TypePrinter);
            TypePrinter.PopParameter();
            TypePrinter.PopMarshalType();
            var arrayLength = arrayType.Size.ToString();
            if (arrayType.ArraySizeSource != null)
            {
                arrayLength = arrayType.ArraySizeSource;
            }
            
            WriteLine($"{interopType} {argumentName} = null;");
            WriteLine($"if ({arrayLength} < {StackAllocThresholdPropertyName})");
            WriteOpenBraceAndIndent();
            WriteLine($"{interopType} {argumentName}1 = {StackAlloc} {interopType.Type}[(int){arrayLength}];");
            WriteLine($"{argumentName} = {argumentName}1;");
            UnindentAndWriteCloseBrace();
            WriteLine($"else");
            WriteOpenBraceAndIndent();
            WriteLine($"{argumentName} = ({interopType})NativeMemory.Alloc((nuint){arrayLength});");
            UnindentAndWriteCloseBrace();

            PostActions.Enqueue(() => ConvertOutPointerToArrayOfPrimitiveTypes(parameter, argumentName, arrayType));
        }

        if (parameter.ParameterKind is ParameterKind.Ref)
        {
            PostActions.Enqueue(() => ConvertOutPrimitiveTypePointerToValue(parameter, argumentName));
        }
    }

    void ConvertOutPointerToArrayOfPrimitiveTypes(Parameter parameter, string argumentName, ArrayType arrayType)
    {
        TypePrinter.PushMarshalType(MarshalTypes.MethodParameter);
        TypePrinter.PushParameter(parameter);
        var parameterType = parameter.Type.Visit(TypePrinter);
        TypePrinter.PopParameter();
        TypePrinter.PopMarshalType();
        
        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        TypePrinter.PushParameter(parameter);
        var interopType = parameter.Type.Visit(TypePrinter);
        TypePrinter.PopParameter();
        TypePrinter.PopMarshalType();
        
        var arrayLength = arrayType.Size.ToString();
        if (arrayType.ArraySizeSource != null)
        {
            arrayLength = arrayType.ArraySizeSource;
        }
        
        WriteLine($"{parameter.Name} = new {parameterType.Type}[{arrayLength}];");
        WriteLine($"{UnsafeClassName}.CopyBlock(ref {parameter.Name}[0], ref {argumentName}[0], (uint){arrayLength});");
        
        WriteLine($"if ({arrayLength}  > {StackAllocThresholdPropertyName})");
        PushIndent();
        FreeNativePointer(argumentName);
        PopIndent();
    }
    
    void ConvertOutPrimitiveTypePointerToValue(Parameter parameter, string argumentName)
    {
        WriteLine($"{parameter.Name} = *{argumentName};");
    }
    
    /// <summary>Writes into a native structure the fields whose values are known before the call - a Vulkan structure's
    /// sType - as its wrapper writes them: a structure the callee fills still goes in naming what it is.</summary>
    protected void WritePredefinedFields(string argumentName, Class nativeStruct)
    {
        foreach (var field in nativeStruct.Fields)
        {
            if (field.HasPredefinedValue)
            {
                WriteLine($"{argumentName}.{field.Name} = {field.GetPredefinedValue()};");
            }
        }
    }

    /// <summary>The same for every element of a native array the callee fills.</summary>
    protected void WritePredefinedFieldsOfArray(string argumentName, Class nativeStruct, string arrayLength)
    {
        if (nativeStruct == null || !nativeStruct.Fields.Any(field => field.HasPredefinedValue))
        {
            return;
        }

        WriteLine($"for (var i = 0; i < (int){arrayLength}; ++i)");
        WriteOpenBraceAndIndent();
        WritePredefinedFields($"{argumentName}[i]", nativeStruct);
        UnindentAndWriteCloseBrace();
    }

    protected void ConvertOutStructToClass(Parameter parameter, string argumentName, Class classDecl)
    {
        var wrapperType = classDecl.Name;
            
        var pointer = parameter.Type as PointerType;
        var depth = pointer.GetDepth();
        if (depth > 1)
        {
            WriteLine($"if ({argumentName} is not null)");
            WriteOpenBraceAndIndent();
            if (classDecl.IsWrapper)
            {
                WriteLine($"{parameter.Name} = new {wrapperType}(*{argumentName});");
            }
            else if (classDecl.IsSimpleType)
            {
                WriteLine($"{parameter.Name} = *{argumentName};");
            }

            UnindentAndWriteCloseBrace();
            WriteLine($"else");
            WriteOpenBraceAndIndent();
            WriteLine($"{parameter.Name} = {Default};");
            UnindentAndWriteCloseBrace();
        }
        else
        {
            if (classDecl.ClassType == ClassType.Class || classDecl.IsWrapper)
            {
                WriteLine($"{parameter.Name} = new {wrapperType}({argumentName});");
                if (classDecl.ClassType == ClassType.Class && classDecl.IsDispatchable && !classDecl.IsDispatchTableOwner)
                {
                    WriteLine($"{parameter.Name}.{classDecl.DispatchFieldName} = this.{classDecl.DispatchFieldName};");
                }
            }
            else if (classDecl.IsSimpleType)
            {
                WriteLine($"{parameter.Name} = {argumentName};");
            }
        }
    }
    
    protected void WriteEnumeration(Parameter parameter, string argumentName, Enumeration enumeration)
    {
        TypePrinter.PushMarshalType(MarshalTypes.NativeParameter);
        var nativeType = parameter.Type.Visit(TypePrinter);
        TypePrinter.PopMarshalType();
        if (parameter.Type.IsPointerToArray())
        {
            if (parameter.Type.IsDoublePointer())
            {
                WriteLine($"var pData{parameter.Name} = {MarshalContextUtilsBlittableArray}<{enumeration.FullName}>({parameter.Name}, ref {_spanBufferCursorName});");
                WriteLine($"var {argumentName} = stackalloc {enumeration.FullName}*[{parameter.Name}.Length];");
                WriteLine($"for (int i = 0; i < {parameter.Name}.Length; i++)");
                WriteOpenBraceAndIndent();
                WriteLine($"{argumentName}[i] = pData{parameter.Name} + i;");
                UnindentAndWriteCloseBrace();
            }
            else
            {
                WriteLine(
                    $"var {argumentName} = {MarshalContextUtilsBlittableArray}<{enumeration.FullName}>({parameter.Name}, ref {_spanBufferCursorName});");
            }
            
            var pointerType = (PointerType)parameter.Type;
            var arrayType = (ArrayType)pointerType.Pointee;
            var arraySizeSource = arrayType.ArraySizeSource;
            var arrayLength = $"{parameter.Name}.Length";
            if (!string.IsNullOrEmpty(arraySizeSource))
            {
                arrayLength = arraySizeSource;
            }
            
            if (parameter.ParameterKind is ParameterKind.Ref or ParameterKind.Out)
            {
                PostActions.Enqueue(() => ConvertPointerToArrayOfEnums(parameter, argumentName, enumeration, arrayLength));
            }

            CreateNativeParameter(parameter, argumentName, enumeration);
        }
        else if (parameter.Type.IsPointer())
        {
            if (parameter.Type.IsDoublePointer())
            {
                WriteLine($"var pValue{parameter.Name} = {StackAlloc} {enumeration.FullName}[1];");
                WriteLine($"*pValue{parameter.Name} = {parameter.Name};");
                WriteLine($"var {argumentName} = {StackAlloc} {enumeration.FullName}*[1];");
                WriteLine($"*{argumentName} = pValue{parameter.Name};");
            }
            else
            {
                WriteLine($"var {argumentName} = {StackAlloc} {enumeration.FullName}[1];");
                if (parameter.ParameterKind != ParameterKind.Out)
                {
                    WriteLine($"*{argumentName} = {parameter.Name};");
                }
            }
            
            if (parameter.ParameterKind is ParameterKind.Ref or ParameterKind.Out)
            {
                PostActions.Enqueue(() => ConvertPointerToEnum(parameter, argumentName));
            }

            CreateNativeParameter(parameter, argumentName, enumeration);
        }
        else if (parameter.Type.IsConstArray(out var arraySize))
        {
            WriteLine(
                $"if ({parameter.Name} == null || {parameter.Name}.Length != {arraySize})");
            WriteOpenBraceAndIndent();
            WriteLine(
                $"throw new ArgumentOutOfRangeException(\"{parameter.Name}\", \"The dimensions of the provided array don't match the required size. Size should be = {arraySize}\");");
            UnindentAndWriteCloseBrace();
            
            CreateNativeParameter(parameter, argumentName, parameter.Type.Declaration);
            
            WriteConstArray(parameter, argumentName);
        }
        else
        {
            CreateNativeParameter(parameter, parameter.Name, enumeration);
        }
    }
   
    void ConvertPointerToArrayOfEnums(Parameter parameter, string argumentName, Enumeration enumeration, string arrayLength)
    {
        WriteLine($"var {argumentName}SourceSpan = new {ReadonlySpanClassName}<{enumeration.FullName}>({argumentName}, (int){arrayLength});");
        if (parameter.ParameterKind is ParameterKind.Ref)
        {
            WriteLine($"if(!{parameter.Name}.IsEmpty)");
            PushIndent();
            WriteLine($"{argumentName}SourceSpan.CopyTo({parameter.Name});");
            PopIndent();
        }
        else
        {
            WriteLine($"{parameter.Name} = {SpanClassName}<{enumeration.FullName}>({argumentName}, (int){arrayLength});");
        }
    }
    
    void ConvertPointerToEnum(Parameter parameter, string argumentName)
    {
        WriteLine($"if ({argumentName} is not null)");
        WriteOpenBraceAndIndent();
        WriteLine($"{parameter.Name} = *{argumentName};");
        UnindentAndWriteCloseBrace();
        WriteDefaultOutParameterInitialization(parameter);
    }

    protected void CreateNativeParameter(Parameter parameter, string argumentName, Declaration decl)
    {
        var clonedType = (BindingType)parameter.Type.Clone();
        clonedType.Declaration = decl;

        NativeParameters.Add(new Parameter()
        {
            Name = argumentName, 
            IsOverload = parameter.IsOverload, 
            ParameterKind = parameter.ParameterKind,
            OriginalParameter = parameter.OriginalParameter,
            Type = clonedType
        });
    }

    private void ConvertReturnType()
    {
        TypePrinter.PushMarshalType(MarshalTypes.MethodParameter);
        var wrappedType = Method.ReturnType.Visit(TypePrinter);
        TypePrinter.PopMarshalType();
        if (Method.ReturnType.Declaration is Class classDecl)
        {
            if (classDecl is { IsWrapper: true })
            {
                WriteLine($"var wrappedResult = new {wrappedType.Type}(*result);");
                FreeNativePointer("result");
                WriteLine("return wrappedResult;");
            }
            else if (classDecl.ClassType == ClassType.Class)
            {
                WriteLine($"var classResult = *result;");
                FreeNativePointer("result");
                WriteLine("return classResult;");
            }
        }
    }
    
    protected void FreeNativePointer(string argumentName)
    {
        WriteLine($"NativeUtils.Free({argumentName});");
    }
}