using System.Collections.Generic;

namespace QuantumBinding.Generator.AST;

public class Constructor
{
    public Constructor()
    {
        AccessSpecifier = AccessSpecifier.Public;
        InputParameters = new List<Parameter>();
    }

    public AccessSpecifier AccessSpecifier { get; set; }

    public bool IsDefault { get; set; }

    public bool IsStatic { get; set; }

    public Class Class { get; set; }

    /// <summary>The function that makes the native object, set on the constructors of Objective-C classes.</summary>
    public Function Function { get; set; }

    public List<Parameter> InputParameters { get; }
}