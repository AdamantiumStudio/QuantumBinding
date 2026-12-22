namespace QuantumBinding.Generator.AST;

/// <summary>The Objective-C message a function sends in place of calling an exported symbol.</summary>
public class Message
{
    public Message(string selector, MessageReceiver receiver, string propertyName)
    {
        Selector = selector;
        Receiver = receiver;
        PropertyName = propertyName;
    }

    public string Selector { get; }

    public MessageReceiver Receiver { get; }

    /// <summary>The declared property the message reads or writes; empty for a plain method.</summary>
    public string PropertyName { get; }
}
