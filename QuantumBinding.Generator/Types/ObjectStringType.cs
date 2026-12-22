namespace QuantumBinding.Generator.Types;

/// <summary>A pointer to an <c>NSString</c>.</summary>
public class ObjectStringType : BindingType
{
    public ObjectStringType()
    {
    }

    public ObjectStringType(ObjectStringType type) : base(type)
    {
    }

    public override T Visit<T>(ITypeVisitor<T> typeVisitor)
    {
        return typeVisitor.VisitObjectStringType(this);
    }

    public override object Clone()
    {
        return new ObjectStringType(this);
    }

    public override string ToString()
    {
        return "NSString";
    }
}
