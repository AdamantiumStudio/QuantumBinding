#if NET
namespace QuantumBinding.Utils;

/// <summary>Passes text to Objective-C and back.</summary>
public static unsafe class NSString
{
    private static readonly nuint ClassObject = ObjectiveCRuntime.GetClass("NSString", ObjectiveCRuntime.FoundationPath);
    private static readonly nuint InitializeSelector = ObjectiveCRuntime.GetSelector("initWithCharacters:length:");
    private static readonly nuint LengthSelector = ObjectiveCRuntime.GetSelector("length");
    private static readonly nuint CharactersSelector = ObjectiveCRuntime.GetSelector("getCharacters:range:");

    /// <summary>Makes a native string for the caller to release, zero for null.</summary>
    public static nuint Create(string text)
    {
        if (text == null)
        {
            return 0;
        }

        fixed (char* characters = text)
        {
            var instance = ObjectiveCRuntime.Allocate(ClassObject);
            return ObjectiveCRuntime.Send(instance, InitializeSelector, characters, (nuint)text.Length);
        }
    }

    /// <summary>The text of a native string, null for zero; one the caller owns is released.</summary>
    public static string Read(nuint instance, bool isOwned)
    {
        if (instance == 0)
        {
            return null;
        }

        var characters = new char[(int)ObjectiveCRuntime.Send(instance, LengthSelector)];
        fixed (char* destination = characters)
        {
            // The range goes as its two halves: a struct of two words is passed in the same registers.
            ObjectiveCRuntime.Send(instance, CharactersSelector, destination, 0, (nuint)characters.Length);
        }

        if (isOwned)
        {
            ObjectiveCRuntime.Release(instance);
        }

        return new string(characters);
    }
}
#endif
