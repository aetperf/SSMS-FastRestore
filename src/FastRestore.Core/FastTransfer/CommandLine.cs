using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FastRestore.Core.FastTransfer;

public static class CommandLine
{
    /// <summary>
    /// Quotes one argument for a Windows command line as <c>CommandLineToArgvW</c> and the .NET runtime parse it:
    /// quotes around anything with a space, tab or quote, quotes inside escaped, backslashes before a quote doubled.
    /// </summary>
    public static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return argument;

        var result = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                result.Append('\\', backslashes * 2 + 1).Append('"');
            }
            else
            {
                result.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        result.Append('\\', backslashes * 2).Append('"');
        return result.ToString();
    }

    public static string Join(IEnumerable<string> arguments) => string.Join(" ", arguments.Select(Quote));

    /// <summary>A PowerShell line running the executable with these arguments (for scripts and display).</summary>
    public static string ToPowerShell(string executable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? masked = null)
    {
        static string Single(string s) => "'" + s.Replace("'", "''") + "'";
        var lines = new List<string> { "& " + Single(executable) };
        for (int i = 0; i < arguments.Count; i++)
        {
            string arg = arguments[i];
            bool isOption = arg.StartsWith("--", System.StringComparison.Ordinal);
            if (isOption && i + 1 < arguments.Count && !arguments[i + 1].StartsWith("--", System.StringComparison.Ordinal))
            {
                string value = masked is not null && masked.TryGetValue(arg, out var replacement) ? replacement : Single(arguments[i + 1]);
                lines.Add("  " + arg + " " + value);
                i++;
            }
            else
            {
                lines.Add("  " + (isOption ? arg : Single(arg)));
            }
        }

        return string.Join(" `\n", lines);
    }
}
