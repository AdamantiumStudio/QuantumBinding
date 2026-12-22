#if NET
namespace QuantumBinding.Utils;

/// <summary>An error an Objective-C library reports.</summary>
public class NSError : NSObject
{
    private static readonly nuint DomainSelector = ObjectiveCRuntime.GetSelector("domain");
    private static readonly nuint CodeSelector = ObjectiveCRuntime.GetSelector("code");
    private static readonly nuint DescriptionSelector = ObjectiveCRuntime.GetSelector("localizedDescription");

    public NSError(nuint instance, bool isOwned) : base(instance, isOwned)
    {
    }

    /// <summary>The library or part of it whose codes the code is of.</summary>
    public string Domain => NSString.Read(ObjectiveCRuntime.Send(NativePointer, DomainSelector), false);

    public long Code => (long)ObjectiveCRuntime.Send(NativePointer, CodeSelector);

    public string Description => NSString.Read(ObjectiveCRuntime.Send(NativePointer, DescriptionSelector), false);
}
#endif
