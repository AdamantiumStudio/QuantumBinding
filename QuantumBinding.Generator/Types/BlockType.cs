using System.Collections.Generic;

namespace QuantumBinding.Generator.Types;

/// <summary>An Objective-C block that returns nothing: a callback together with what it captured.</summary>
public class BlockType : BindingType
{
    public BlockType(IReadOnlyList<BindingType> argumentTypes)
    {
        ArgumentTypes = argumentTypes;
    }

    public BlockType(BlockType type) : base(type)
    {
        ArgumentTypes = type.ArgumentTypes;
    }

    public IReadOnlyList<BindingType> ArgumentTypes { get; }

    public override T Visit<T>(ITypeVisitor<T> typeVisitor)
    {
        return typeVisitor.VisitBlockType(this);
    }

    public override object Clone()
    {
        return new BlockType(this);
    }

    public override string ToString()
    {
        return $"block({string.Join(", ", ArgumentTypes)})";
    }
}
