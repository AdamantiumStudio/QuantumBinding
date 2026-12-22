namespace QuantumBinding.Generator.Types;

/// <summary>An <c>NSArray</c> of one kind of object.</summary>
public class ObjectArrayType : BindingType
{
    public ObjectArrayType(BindingType elementType)
    {
        ElementType = elementType;
    }

    public ObjectArrayType(ObjectArrayType type) : base(type)
    {
        ElementType = type.ElementType;
    }

    public BindingType ElementType { get; }

    public override T Visit<T>(ITypeVisitor<T> typeVisitor)
    {
        return typeVisitor.VisitObjectArrayType(this);
    }

    public override object Clone()
    {
        return new ObjectArrayType(this);
    }

    public override string ToString()
    {
        return $"{ElementType}[]";
    }
}
