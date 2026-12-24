namespace QuantumBinding.Generator.Types;

/// <summary>Numbers a register holds together, as simd_float4 does.</summary>
public class VectorType : BindingType
{
    public VectorType(BuiltinType elementType, long size)
    {
        ElementType = elementType;
        Size = size;
    }

    public VectorType(VectorType type) : base(type)
    {
        ElementType = type.ElementType;
        Size = type.Size;
    }

    public BuiltinType ElementType { get; }

    /// <summary>In bytes, with what it is padded by.</summary>
    public long Size { get; }

    public override T Visit<T>(ITypeVisitor<T> typeVisitor)
    {
        return typeVisitor.VisitVectorType(this);
    }

    public override object Clone()
    {
        return new VectorType(this);
    }

    public override string ToString()
    {
        return $"{ElementType} vector of {Size} bytes";
    }
}
