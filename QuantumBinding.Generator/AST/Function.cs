using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using QuantumBinding.Generator.Types;

namespace QuantumBinding.Generator.AST;

public class Function : DeclarationUnit
{
    public Function()
    {
        AccessSpecifier = AccessSpecifier.Internal;
        Parameters = new List<Parameter>();
    }

    public string DllName { get; set; }

    public string EntryPoint { get; set; }

    public CallingConvention CallingConvention { get; set; }

    public AccessSpecifier AccessSpecifier { get; set; }

    public BindingType ReturnType { get; set; }

    public bool IsPtrToConstChar { get; set; }

    public List<Parameter> Parameters { get; }

    public Class Class { get; set; }

    /// <summary>The Objective-C message the function sends; null for a function called by its symbol.</summary>
    public Message Message { get; set; }

    /// <summary>Whether the caller owns the returned Objective-C object and has to release it.</summary>
    public bool ReturnsOwned { get; set; }

    /// <summary>Whether the last native argument is an <c>NSError **</c>, which the binding throws as an exception.</summary>
    public bool ReportsError { get; set; }

    public override string ToString()
    {
        return $"{AccessSpecifier} {ReturnType} {Name}";
    }

    public void AddParameter(Parameter parameter)
    {
        var lastIndex = Parameters.Count == 0 ? 0: Parameters.Last().Index;
        if (Parameters.Count > 0)
        {
            lastIndex++;
        }
        parameter.Index = lastIndex;
        Parameters.Add(parameter);
    }

    public override T Visit<T>(IDeclarationVisitor<T> visitor)
    {
        return visitor.VisitFunction(this);
    }

    public override object Clone()
    {
        var func = new Function
        {
            AccessSpecifier = AccessSpecifier,
            DllName = DllName,
            EntryPoint = EntryPoint,
            CallingConvention = CallingConvention,
            ReturnType = ReturnType,
            IsPtrToConstChar = IsPtrToConstChar,
            Class = Class,
            Message = Message,
            ReturnsOwned = ReturnsOwned,
            ReportsError = ReportsError,
            Name = Name,
            OriginalName = OriginalName,
            Location = Location,
            Comment = (Comment)Comment?.Clone(),
            Owner = Owner,
            IsIgnored = IsIgnored,
            Id = Id
        };
        func.Parameters.AddRange(Parameters);

        return func;
    }
}