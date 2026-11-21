using System;

namespace FastRestore.Core.FastTransfer;

/// <summary>Whether FastRestore may start a FastTransfer.exe, from its Authenticode signature.</summary>
public static class FastTransferTrust
{
    /// <param name="validSignature">The file has a valid Authenticode signature (WinVerifyTrust).</param>
    /// <param name="signerSubject">Subject of the signing certificate, when signed.</param>
    /// <param name="allowUnsigned">Option for development builds of FastTransfer.</param>
    /// <param name="expectedPublisher">When set, the signer's subject must contain it.</param>
    /// <returns>The reason not to run it, or null.</returns>
    public static string? Check(bool validSignature, string? signerSubject, bool allowUnsigned, string? expectedPublisher)
    {
        if (!validSignature)
        {
            return allowUnsigned
                ? null
                : "FastTransfer.exe has no valid digital signature. For a development build of FastTransfer, enable \"Allow an unsigned FastTransfer\" in the FastRestore options.";
        }

        if (!string.IsNullOrWhiteSpace(expectedPublisher)
            && (signerSubject is null || signerSubject.IndexOf(expectedPublisher!.Trim(), StringComparison.OrdinalIgnoreCase) < 0))
        {
            return $"FastTransfer.exe is signed by \"{signerSubject}\", not by the expected publisher \"{expectedPublisher}\".";
        }

        return null;
    }
}
