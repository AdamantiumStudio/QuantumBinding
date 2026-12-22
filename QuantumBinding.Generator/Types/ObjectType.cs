namespace QuantumBinding.Generator.Types;

/// <summary>A pointer to an Objective-C object of a named class or protocol, whose class is the declaration.</summary>
public class ObjectType : BindingType
{
    public ObjectType(string name)
    {
        Name = name;
    }

    public ObjectType(ObjectType type) : base(type)
    {
        Name = type.Name;
    }

    /// <summary>The class or protocol as the headers name it.</summary>
    public string Name { get; }

    public override T Visit<T>(ITypeVisitor<T> typeVisitor)
    {
        return typeVisitor.VisitObjectType(this);
    }

    public override object Clone()
    {
        return new ObjectType(this);
    }

    public override string ToString()
    {
        return Name;
    }
}
