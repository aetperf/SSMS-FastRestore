using System;
using System.Collections.Generic;
using System.IO;

namespace FastRestore.Core.FastTransfer;

/// <summary>A FastTransfer installation checked for FastRestore: version, bundled backup driver, license.</summary>
public sealed class FastTransferInstallation
{
    public static readonly Version MinimumVersion = new(1, 1, 0);

    public const string TrialUrl = "https://arpe.io/get-trial?product=FastTransfer";

    public const string DriverFileName = "arpemsbackup_adbc_driver.dll";

    private FastTransferInstallation(string executable, Version? version, string? driverPath, string? licensePath, string? problem)
    {
        Executable = executable;
        Version = version;
        DriverPath = driverPath;
        LicensePath = licensePath;
        Problem = problem;
    }

    public string Executable { get; }

    public Version? Version { get; }

    /// <summary>
    /// The ArpeMSBackup driver bundled with FastTransfer, which the engine loads to read table definitions: next to
    /// FastTransfer.exe (a development build), or taken out of it into a cache folder (a release, one single file).
    /// </summary>
    public string? DriverPath { get; }

    public string? LicensePath { get; }

    /// <summary>Why FastRestore cannot use this installation; null when it can.</summary>
    public string? Problem { get; }

    public bool IsUsable => Problem is null;

    /// <param name="executable">FastTransfer.exe, as configured.</param>
    /// <param name="licensePath">The license file, as configured; default <c>FastTransfer.lic</c> next to the executable.</param>
    /// <param name="bundledFile">
    /// For a release, a single <c>FastTransfer.exe</c> with the drivers packed inside: (executable, file name) → the
    /// path the file was extracted to, or null (see <see cref="SingleFileBundle.Extract"/>).
    /// </param>
    public static FastTransferInstallation Inspect(string? executable, string? licensePath, Func<string, bool> fileExists, Func<string, Version?> fileVersion,
        Func<string, string, string?>? bundledFile = null)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathRooted(executable) || !fileExists(executable!))
            return new FastTransferInstallation(executable ?? string.Empty, null, null, null, "FastTransfer.exe not found: set its location in the FastRestore options.");

        string exe = Path.GetFullPath(executable);
        string directory = Path.GetDirectoryName(exe)!;
        Version? version = fileVersion(exe);
        if (version is null || version < MinimumVersion)
            return new FastTransferInstallation(exe, version, null, null, $"FastTransfer {MinimumVersion} or later is needed (found {version?.ToString() ?? "an unknown version"}).");

        string? driver = null;
        foreach (string candidate in DriverCandidates(directory))
        {
            if (fileExists(candidate))
            {
                driver = candidate;
                break;
            }
        }

        string? bundleProblem = null;
        if (driver is null && bundledFile is not null)
        {
            try
            {
                driver = bundledFile(exe, DriverFileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                bundleProblem = ex.Message;
            }
        }

        if (driver is null)
            return new FastTransferInstallation(exe, version, null, null, bundleProblem is null
                ? $"{DriverFileName} not found in or next to FastTransfer.exe: reinstall FastTransfer."
                : $"{DriverFileName} could not be taken out of FastTransfer.exe: {bundleProblem}");

        string license = string.IsNullOrWhiteSpace(licensePath) ? Path.Combine(directory, "FastTransfer.lic") : licensePath!;
        if (!Path.IsPathRooted(license) || !fileExists(license))
            return new FastTransferInstallation(exe, version, driver, null, "No FastTransfer license found: set its location in the FastRestore options, or get a trial license.");

        return new FastTransferInstallation(exe, version, driver, Path.GetFullPath(license), null);
    }

    private static IEnumerable<string> DriverCandidates(string directory)
    {
        yield return Path.Combine(directory, DriverFileName);
        yield return Path.Combine(directory, "runtimes", "win-x64", "native", DriverFileName);
    }
}
