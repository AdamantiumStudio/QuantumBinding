#if NET
using System;

namespace QuantumBinding.Utils;

/// <summary>Thrown when an Objective-C call fails with an NSError.</summary>
public class NSErrorException : Exception
{
    public NSErrorException(string message, string domain, long code) : base(message)
    {
        Domain = domain;
        Code = code;
    }

    /// <summary>The library or part of it whose codes the code is of; empty when the call gave no error.</summary>
    public string Domain { get; }

    public long Code { get; }

    /// <summary>Makes the exception of a failed call from the native error it gave, zero for none.</summary>
    public static NSErrorException Create(nuint instance)
    {
        if (instance == 0)
        {
            return new NSErrorException("The call failed and gave no error.", string.Empty, 0);
        }

        var error = new NSError(instance, false);
        return new NSErrorException(error.Description, error.Domain, error.Code);
    }
}
#endif
