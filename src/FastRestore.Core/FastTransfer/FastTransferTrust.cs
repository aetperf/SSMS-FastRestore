using System;

namespace FastRestore.Core.FastTransfer;

/// <summary>Whether FastRestore may start a FastTransfer.exe, from its Authenticode signature.</summary>
public static class FastTransferTrust
{
    /// <summary>The organization (<c>O=</c>/<c>CN=</c>) of the certificate that signs the FastTransfer releases.</summary>
    public const string DefaultPublisher = "Architecture & Performance";

    /// <param name="validSignature">The file has a valid Authenticode signature (WinVerifyTrust).</param>
    /// <param name="signerSubject">Subject of the signing certificate, when signed.</param>
    /// <param name="allowUnsigned">Option for development builds of FastTransfer.</param>
    /// <param name="expectedPublisher">The signer's subject must contain it; null or empty: <see cref="DefaultPublisher"/>.</param>
    /// <returns>The reason not to run it, or null.</returns>
    public static string? Check(bool validSignature, string? signerSubject, bool allowUnsigned, string? expectedPublisher)
    {
        if (string.IsNullOrWhiteSpace(expectedPublisher)) expectedPublisher = DefaultPublisher;

        if (!validSignature)
        {
            return allowUnsigned
                ? null
                : "FastTransfer.exe has no valid digital signature. For a development build of FastTransfer, enable \"Allow an unsigned FastTransfer\" in the FastRestore options.";
        }

        if (signerSubject is null || signerSubject.IndexOf(expectedPublisher!.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
        {
            return $"FastTransfer.exe is signed by \"{signerSubject}\", not by the expected publisher \"{expectedPublisher}\".";
        }

        return null;
    }
}
