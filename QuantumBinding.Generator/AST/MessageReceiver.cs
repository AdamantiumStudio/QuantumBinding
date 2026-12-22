namespace QuantumBinding.Generator.AST;

/// <summary>What an Objective-C message is sent to.</summary>
public enum MessageReceiver
{
    /// <summary>An object of the class.</summary>
    Instance,

    /// <summary>The class itself.</summary>
    Class,

    /// <summary>A new object of the class that the message initializes.</summary>
    NewInstance
}
