using System;
using System.Globalization;

namespace FastRestore.Core.FastTransfer;

/// <summary>
/// FastTransfer's <c>--degree</c> for one table: <c>1</c> is one stream (method None, no <c>--degree</c>); <c>-N</c> is
/// the cores of the machine divided by N, <c>N &gt; 1</c> is N streams (method Physical).
/// </summary>
public static class ParallelDegree
{
    public const long SmallTableBytes = 500L * 1024 * 1024;

    public const long LargeTableBytes = 10L * 1024 * 1024 * 1024;

    public const int MinDegree = -64;

    public const int MaxDegree = 256;

    /// <summary>
    /// The default for a table of the backup, from the size of its data: below 500 MB one stream; up to 10 GB a quarter
    /// of the cores (<c>-4</c>); above, a third (<c>-3</c>). Unknown size (no statistics): <c>-4</c>.
    /// </summary>
    public static int Default(long? dataBytes) => dataBytes switch
    {
        null => -4,
        < SmallTableBytes => 1,
        < LargeTableBytes => -4,
        _ => -3,
    };

    /// <summary>The degree typed in the grid, or null with the problem.</summary>
    public static int? Parse(string? text, out string? problem)
    {
        problem = null;
        string value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            problem = "The degree is empty: 1 for one stream, -N for the cores / N, N for N streams.";
            return null;
        }

        if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int degree) || degree == 0 || degree < MinDegree || degree > MaxDegree)
        {
            problem = $"The degree must be 1 (one stream), -1 to {MinDegree} (the cores / N) or 2 to {MaxDegree} (N streams).";
            return null;
        }

        return degree;
    }

    public static string Format(int degree) => degree.ToString(CultureInfo.InvariantCulture);

    /// <summary>For a tooltip: what this degree does.</summary>
    public static string Describe(int degree) => degree switch
    {
        1 => "one stream (method None)",
        < 0 => $"the cores / {-degree} (method Physical)",
        _ => $"{degree} streams (method Physical)",
    };
}
