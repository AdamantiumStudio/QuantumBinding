using QuantumBinding.Generator.Types;
using QuantumBinding.Generator.Utils;

namespace QuantumBinding.Generator;

/// <summary>Prints the types of Objective-C calls: blittable on the native side, and a pointer to values as a span.</summary>
public class ObjectiveCTypePrinter : CSharpTypePrinter
{
    public ObjectiveCTypePrinter(BindingOptions options) : base(options)
    {
    }

    public override TypePrinterResult VisitBuiltinType(BuiltinType builtin)
    {
        // The runtime would marshal a bool as four bytes.
        return IsNativeType && builtin.Type == PrimitiveType.Bool ? "byte" : base.VisitBuiltinType(builtin);
    }

    public override TypePrinterResult VisitCustomType(CustomType customType)
    {
        return customType.Declaration == null ? base.VisitCustomType(customType) : customType.Declaration.FullName;
    }

    public override TypePrinterResult VisitPointerType(PointerType pointer)
    {
        if (pointer.IsUntyped())
        {
            return "nuint";
        }

        var pointee = pointer.Pointee switch
        {
            CustomType => pointer.Declaration.FullName,
            _ when pointer.IsText() => "byte",
            _ => pointer.Pointee.Visit(this).ToString()
        };
        if (IsNativeType || Parameter == null)
        {
            return $"{pointee}*";
        }

        if (pointer.IsObjectOutput())
        {
            return $"out {pointee}";
        }

        if (pointer.IsText() && pointer.IsInput())
        {
            return "string";
        }

        return pointer.IsInput() ? $"System.ReadOnlySpan<{pointee}>" : $"System.Span<{pointee}>";
    }
}
