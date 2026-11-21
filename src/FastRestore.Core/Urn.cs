using System;
using System.Collections.Generic;
using System.Text;

namespace FastRestore.Core;

/// <summary>One step of an SMO URN, e.g. <c>Table[@Name='Orders' and @Schema='dbo']</c>.</summary>
public sealed class UrnSegment
{
    public UrnSegment(string type, IReadOnlyDictionary<string, string> attributes)
    {
        Type = type;
        Attributes = attributes;
    }

    public string Type { get; }

    public IReadOnlyDictionary<string, string> Attributes { get; }

    public string? this[string attribute] => Attributes.TryGetValue(attribute, out var value) ? value : null;
}

/// <summary>
/// Parses the SMO URNs Object Explorer gives as a node's navigation context:
/// <c>Server[@Name='SRV\INST']/Database[@Name='Sales']/Table[@Name='Orders' and @Schema='dbo']</c>.
/// Values are quoted with <c>'</c>, a quote inside a value is doubled, and a <c>/</c> or <c>]</c> inside a value
/// is part of the value.
/// </summary>
public static class Urn
{
    public static IReadOnlyList<UrnSegment> Parse(string urn)
    {
        if (urn is null) throw new ArgumentNullException(nameof(urn));

        var segments = new List<UrnSegment>();
        int i = 0;
        while (i < urn.Length)
        {
            int start = i;
            while (i < urn.Length && urn[i] != '[' && urn[i] != '/') i++;
            string type = urn.Substring(start, i - start).Trim();
            if (type.Length == 0) throw Error(urn, start, "segment type expected");

            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (i < urn.Length && urn[i] == '[')
            {
                i++;
                ParsePredicate(urn, ref i, attributes);
            }

            segments.Add(new UrnSegment(type, attributes));

            if (i < urn.Length)
            {
                if (urn[i] != '/') throw Error(urn, i, "'/' expected");
                i++;
            }
        }

        return segments;
    }

    private static void ParsePredicate(string urn, ref int i, Dictionary<string, string> attributes)
    {
        while (true)
        {
            SkipSpaces(urn, ref i);
            if (i >= urn.Length) throw Error(urn, i, "']' expected");
            if (urn[i] == ']')
            {
                i++;
                return;
            }

            if (attributes.Count > 0)
            {
                if (string.Compare(urn, i, "and", 0, 3, StringComparison.OrdinalIgnoreCase) != 0)
                    throw Error(urn, i, "'and' expected");
                i += 3;
                SkipSpaces(urn, ref i);
            }

            if (i >= urn.Length || urn[i] != '@') throw Error(urn, i, "'@' expected");
            i++;
            int nameStart = i;
            while (i < urn.Length && urn[i] != '=' && !char.IsWhiteSpace(urn[i])) i++;
            string name = urn.Substring(nameStart, i - nameStart);
            if (name.Length == 0) throw Error(urn, nameStart, "attribute name expected");

            SkipSpaces(urn, ref i);
            if (i >= urn.Length || urn[i] != '=') throw Error(urn, i, "'=' expected");
            i++;
            SkipSpaces(urn, ref i);
            if (i >= urn.Length || urn[i] != '\'') throw Error(urn, i, "quoted value expected");
            i++;

            var value = new StringBuilder();
            while (true)
            {
                if (i >= urn.Length) throw Error(urn, i, "unterminated value");
                char c = urn[i++];
                if (c != '\'')
                {
                    value.Append(c);
                    continue;
                }

                if (i < urn.Length && urn[i] == '\'')
                {
                    value.Append('\'');
                    i++;
                    continue;
                }

                break;
            }

            attributes[name] = value.ToString();
        }
    }

    private static void SkipSpaces(string urn, ref int i)
    {
        while (i < urn.Length && char.IsWhiteSpace(urn[i])) i++;
    }

    private static FormatException Error(string urn, int position, string message) =>
        new FormatException($"Invalid URN at position {position}: {message}. URN: {urn}");
}
