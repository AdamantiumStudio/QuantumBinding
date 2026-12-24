using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using QuantumBinding.Generator.AST;
using QuantumBinding.Generator.CodeGeneration;
using QuantumBinding.Generator.Extensions;
using QuantumBinding.Generator.Parser;

namespace QuantumBinding.Generator;

public class Module
{
    public Module() : this(string.Empty)
    {
    }

    public Module(string libraryName)
    {
        LibraryName = libraryName;
        Files = new List<string>();
        IncludeDirs = new List<string>();
        FallbackIncludeDirs = new List<string>();
        Defines = new List<string>();
        _namespaceMapping = new List<NamespaceMapping>();
        TranslationUnits = new List<TranslationUnit>();
        GeneratorSpecializations = GeneratorSpecializations.All;
        CleanPreviousGeneration = true;
    }

    private readonly List<NamespaceMapping> _namespaceMapping;

    internal List<TranslationUnit> TranslationUnits { get; }

    public string Name { get; set; }

    public List<string> Files { get; set; }

    public List<string> IncludeDirs { get; set; }

    /// <summary>Directories searched last, for a header that neither <see cref="IncludeDirs"/> nor the system has: a
    /// compiler's own arm_neon.h, for one, which clang's builtin headers here do not include.</summary>
    public List<string> FallbackIncludeDirs { get; set; }
        
    public GeneratorMode GeneratorMode { get; set; }
        
    public bool EachTypeInSeparateFile { get; set; }
        
    public bool CleanPreviousGeneration { get; set; }
        
    public string FileHeader { get; set; }

    public string OutputPath { get; set; }

    public string OutputFileName { get; set; }

    public string OutputNamespace { get; set; }
        
    public string InteropSubNamespace { get; set; } 

    public string LibraryName { get; set; }

    public string MethodClassName { get; set; }

    public string InteropClassName { get; set; }

    public bool ForceCallingConvention { get; set; }

    public bool SkipGenerationForSimpleTypes { get; set; }

    public AccessSpecifier InteropClassAccessSpecifier { get; set; }

    public CallingConvention CallingConvention { get; set; }

    public GeneratorSpecializations GeneratorSpecializations { get; set; }

    public bool CharAsBoolForMethods { get; set; }
        
    public TargetRuntime TargetRuntime { get; set; }

    /// <summary>
    /// The platform the headers are read for, Windows by default. Set it to the platform the bindings are for, not
    /// the one the generator runs on: read for Windows on a Linux machine, the bindings come out as they do on Windows.
    /// </summary>
    public TargetPlatform TargetPlatform { get; set; } = TargetPlatform.Windows;

    /// <summary>The architecture the headers are read for, x64 by default.</summary>
    public TargetArchitecture TargetArchitecture { get; set; } = TargetArchitecture.x64;

    /// <summary>The language the headers are read as, C++ by default.</summary>
    public SourceLanguage SourceLanguage { get; set; } = SourceLanguage.Cpp;

    /// <summary>Whether an error clang reports while reading the headers fails the module; off by default, when the
    /// errors are printed and the bindings are made from what clang could read.</summary>
    public bool FailOnParseErrors { get; set; }

    /// <summary>Whether clang searches the machine's own system headers, on by default. Off, it reads only the module's
    /// include directories and clang's builtin headers, so the bindings come out the same on any machine.</summary>
    public bool UseHostSystemHeaders { get; set; } = true;

    /// <summary>The SDK clang takes the system headers and frameworks from; empty, it looks where the host keeps
    /// them.</summary>
    public string SdkPath { get; set; } = string.Empty;

    /// <summary>Whether the headers' documentation comments go into the bindings, on by default.</summary>
    public bool KeepComments { get; set; } = true;

    public IMetadataProvider MetadataProvider { get; set; }
    
    public string WrapperInteropSourceName { get; set; } = "InteropSource";
        
    /// <summary>
    /// Create overloads for functions, which contains input arrays
    /// </summary>
    public bool GenerateOverloadsForArrayParams { get; set; }

    public static string UtilsNamespace => "QuantumBinding.Utils";

    public List<string> Defines { get; set; }

    public ReadOnlyCollection<NamespaceMapping> NamespaceMapping => _namespaceMapping.AsReadOnly();

    public ReadOnlyCollection<TranslationUnit> Units => TranslationUnits.AsReadOnly();

    public void AddNamespaceMapping(string fileName, string subNamespace, string outputFilePath, bool replaceBaseNamespace = false)
    {
        var @namespace = new NamespaceMapping() { FileName = fileName, SubNamespace = subNamespace, OutputPath = outputFilePath, ReplaceBaseNameSpace = replaceBaseNamespace};
        _namespaceMapping.Add(@namespace);
    }

    public static Module Create(string libraryName, bool createDefaultParser = true)
    {
        var module = new Module(libraryName);
        if (createDefaultParser)
        {
            module.WithDefaultParser();
        }
        return module;
    }
}