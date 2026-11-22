using System;
using System.Text.RegularExpressions;

namespace FastRestore.Core.Sql;

public static class SqlIdentifier
{
    public const int MaxLength = 128;

    /// <summary><c>QUOTENAME</c>: <c>[name]</c>, a <c>]</c> inside doubled.</summary>
    public static string Quote(string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (name.Length == 0 || name.Length > MaxLength) throw new ArgumentException($"Invalid identifier length: {name.Length}.", nameof(name));
        return "[" + name.Replace("]", "]]") + "]";
    }

    /// <summary><c>[schema].[table]</c>.</summary>
    public static string Quote(string schema, string table) => Quote(schema) + "." + Quote(table);

    /// <summary>A T-SQL string literal, <c>N'...'</c>.</summary>
    public static string Literal(string value) => "N'" + (value ?? throw new ArgumentNullException(nameof(value))).Replace("'", "''") + "'";
}

/// <summary>The name of the restored table: the source table name and a suffix with date tokens.</summary>
public static class RestoreNaming
{
    public const string DefaultSuffix = "_restore_{yyyyMMdd}";

    private static readonly Regex Token = new(@"\{(yyyyMMdd|HHmm|yyyyMMdd_HHmm)\}", RegexOptions.CultureInvariant);
    private static readonly Regex AllowedSuffix = new(@"^[A-Za-z0-9_\-$#@]+$", RegexOptions.CultureInvariant);

    /// <summary>Replaces the tokens with the restore point's date (its backup finish date).</summary>
    public static string ExpandSuffix(string suffixTemplate, DateTime restorePoint) =>
        Token.Replace(suffixTemplate ?? string.Empty, m => restorePoint.ToString(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The problem with this suffix, or null when it is usable.</summary>
    /// <param name="allowEmpty">An empty suffix keeps the source name: only when the target is another database.</param>
    public static string? CheckSuffix(string? suffixTemplate, bool allowEmpty = false)
    {
        if (string.IsNullOrWhiteSpace(suffixTemplate)) return allowEmpty ? null : "The suffix is empty (it may be empty only when restoring into another database).";
        string expanded = ExpandSuffix(suffixTemplate!, new DateTime(2000, 1, 1));
        if (expanded.IndexOf('{') >= 0 || expanded.IndexOf('}') >= 0) return "Unknown token: use {yyyyMMdd}, {HHmm} or {yyyyMMdd_HHmm}.";
        if (!AllowedSuffix.IsMatch(expanded)) return "The suffix may only hold letters, digits and _ - $ # @.";
        return null;
    }

    /// <summary>The target table name, or the problem with it.</summary>
    public static string? TargetName(string table, string suffixTemplate, DateTime restorePoint, out string? problem, bool allowEmptySuffix = false)
    {
        problem = CheckSuffix(suffixTemplate, allowEmptySuffix);
        if (problem is not null) return null;
        string name = table + ExpandSuffix(suffixTemplate ?? string.Empty, restorePoint);
        if (name.Length > SqlIdentifier.MaxLength)
        {
            problem = $"The name is longer than {SqlIdentifier.MaxLength} characters.";
            return null;
        }

        return name;
    }
}
