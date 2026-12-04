// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Steeltoe.Management.Endpoint.Configuration;

namespace Steeltoe.Management.Endpoint.Actuators.LogFile;

/// <summary>
/// Rejects an invalid log file path while the log file actuator is enabled. Because this also runs when the configuration changes at runtime, code that
/// reads the options fails until the path is fixed.
/// </summary>
internal sealed class ValidateLogFileEndpointOptions : IValidateOptions<LogFileEndpointOptions>
{
    private const string FilePathKey = "Management:Endpoints:LogFile:FilePath";

    private static readonly char[] InvalidPathCharacters = Path.GetInvalidPathChars();

    // Wildcards are invalid in file names on Windows, but they are allowed here to select the most recent matching file.
    private static readonly char[] InvalidFileNameCharacters = [.. Path.GetInvalidFileNameChars().Except(LogFileEndpointHandler.WildcardCharacters)];

    private readonly IOptionsMonitor<ManagementOptions> _managementOptionsMonitor;
    private readonly IFileProvider _fileProvider;

    public ValidateLogFileEndpointOptions(IOptionsMonitor<ManagementOptions> managementOptionsMonitor,
        [FromKeyedServices(LogFileEndpointHandler.FileProviderServiceKey)] IFileProvider fileProvider)
    {
        ArgumentNullException.ThrowIfNull(managementOptionsMonitor);
        ArgumentNullException.ThrowIfNull(fileProvider);

        _managementOptionsMonitor = managementOptionsMonitor;
        _fileProvider = fileProvider;
    }

    public ValidateOptionsResult Validate(string? name, LogFileEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // A path that is left behind for a turned-off endpoint shouldn't block startup. Without a path, the endpoint logs a warning and returns 404.
        if (options.FilePath == null || !options.IsEnabled(_managementOptionsMonitor.CurrentValue))
        {
            return ValidateOptionsResult.Success;
        }

        string? error = ValidateFilePath(options.FilePath, _fileProvider);
        return error == null ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(error);
    }

    /// <summary>
    /// Checks that the configured file path isn't empty, only contains valid characters, has wildcards only in the file name, and doesn't refer to a
    /// directory.
    /// </summary>
    /// <returns>
    /// A description of the problem, or <c>null</c> when the path is valid.
    /// </returns>
    internal static string? ValidateFilePath(string filePath, IFileProvider fileProvider)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return $"'{FilePathKey}' must not be empty or whitespace.";
        }

        if (filePath.AsSpan().ContainsAny(InvalidPathCharacters) || Path.GetFileName(filePath.AsSpan()).ContainsAny(InvalidFileNameCharacters))
        {
            return $"'{FilePathKey}' contains characters that are not valid in a path.";
        }

        string fullPath = LogFileEndpointHandler.GetFullPath(filePath);
        string fileName = Path.GetFileName(fullPath);
        string? directory = Path.GetDirectoryName(fullPath);

        if (directory == null || fileName.Length == 0)
        {
            return $"'{FilePathKey}' must include a file name, but was '{filePath}'.";
        }

        // Skip the root, because extended-length paths on Windows start with \\?\.
        string? root = Path.GetPathRoot(directory);

        if (directory.AsSpan(root?.Length ?? 0).ContainsAny(LogFileEndpointHandler.WildcardCharacters))
        {
            return $"'{FilePathKey}' can only contain wildcards in the file name, but was '{filePath}'.";
        }

        // A file name with wildcards only matches files, so this only applies to a plain path.
        if (!fileName.AsSpan().ContainsAny(LogFileEndpointHandler.WildcardCharacters) && fileProvider.GetDirectoryContents(fullPath).Exists)
        {
            return $"'{FilePathKey}' must refer to a file, but '{filePath}' is a directory.";
        }

        return null;
    }
}
