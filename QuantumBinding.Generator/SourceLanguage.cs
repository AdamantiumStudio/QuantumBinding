namespace QuantumBinding.Generator;

/// <summary>The language the headers are read as.</summary>
public enum SourceLanguage
{
    Cpp,

    /// <summary>For a C API whose headers carry C++ wrappers under <c>__cplusplus</c>, which reading as C leaves out
    /// together with the C++ standard headers they include.</summary>
    C,

    /// <summary>For the frameworks of Apple's SDKs: their classes and protocols become classes.</summary>
    ObjectiveC
}
