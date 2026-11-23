using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FastRestore.Core.FastTransfer;

/// <summary>Whether FastRestore may start a FastTransfer.exe, from its Authenticode signature.</summary>
public static class FastTransferTrust
{
    /// <summary>The organization (<c>O=</c>) of the certificate that signs the FastTransfer releases.</summary>
    public const string Publisher = "Architecture & Performance";

    /// <param name="validSignature">The file has a valid Authenticode signature (WinVerifyTrust).</param>
    /// <param name="signerSubject">Subject of the signing certificate, when signed.</param>
    /// <param name="allowUnsigned">Option for development builds of FastTransfer.</param>
    /// <returns>The reason not to run it, or null.</returns>
    public static string? Check(bool validSignature, string? signerSubject, bool allowUnsigned)
    {
        if (!validSignature)
        {
            return allowUnsigned
                ? null
                : "FastTransfer.exe has no valid digital signature. For a development build of FastTransfer, enable \"Allow an unsigned FastTransfer\" in the FastRestore options.";
        }

        // The organization itself, not a subject that merely contains the name.
        if (!Organizations(signerSubject).Contains(Publisher, StringComparer.Ordinal))
        {
            return $"FastTransfer.exe is signed by \"{signerSubject}\", not by {Publisher}, the publisher of FastTransfer.";
        }

        return null;
    }

    /// <summary>The values of the <c>O=</c> parts of a distinguished name (<c>CN=x, O="a, b", C=FR</c>).</summary>
    internal static IReadOnlyCollection<string> Organizations(string? subject)
    {
        var organizations = new List<string>();
        if (string.IsNullOrEmpty(subject)) return organizations;

        foreach (string part in SplitParts(subject!))
        {
            int equals = part.IndexOf('=');
            if (equals <= 0) continue;
            if (!string.Equals(part.Substring(0, equals).Trim(), "O", StringComparison.OrdinalIgnoreCase)) continue;

            string value = part.Substring(equals + 1).Trim();
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                value = value.Substring(1, value.Length - 2).Replace("\"\"", "\"");
            organizations.Add(value);
        }

        return organizations;
    }

    /// <summary>Splits at the commas (or semicolons) that are not inside quotes.</summary>
    private static IEnumerable<string> SplitParts(string subject)
    {
        var part = new StringBuilder();
        bool quoted = false;
        foreach (char c in subject)
        {
            if (c == '"') quoted = !quoted;
            if (!quoted && c is ',' or ';')
            {
                yield return part.ToString();
                part.Clear();
                continue;
            }

            part.Append(c);
        }

        yield return part.ToString();
    }
}
