namespace QuantumBinding.Generator.Types;

public interface ITypeVisitor<out T>
{
    T VisitArrayType(ArrayType array);
    T VisitPointerType(PointerType pointer);
    T VisitBuiltinType(BuiltinType builtin);
    T VisitCustomType(CustomType customType);
    T VisitDelegateType(DelegateType delegateType);
    T VisitDependentNameType(DependentNameType dependentNameType);
    T VisitDispatchTableType(DispatchTableType dispatchTableType);
    T VisitObjectType(ObjectType objectType);
    T VisitObjectStringType(ObjectStringType objectStringType);
    T VisitObjectArrayType(ObjectArrayType objectArrayType);
    T VisitBlockType(BlockType blockType);
    T VisitVectorType(VectorType vectorType);
}