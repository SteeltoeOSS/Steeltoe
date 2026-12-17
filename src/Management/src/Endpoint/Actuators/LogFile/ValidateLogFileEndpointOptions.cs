// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Steeltoe.Common;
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
    private readonly IHostEnvironment _hostEnvironment;

    public ValidateLogFileEndpointOptions(IOptionsMonitor<ManagementOptions> managementOptionsMonitor,
        [FromKeyedServices(LogFileEndpointHandler.FileProviderServiceKey)] IFileProvider fileProvider, IHostEnvironment hostEnvironment)
    {
        ArgumentNullException.ThrowIfNull(managementOptionsMonitor);
        ArgumentNullException.ThrowIfNull(fileProvider);
        ArgumentNullException.ThrowIfNull(hostEnvironment);

        _managementOptionsMonitor = managementOptionsMonitor;
        _fileProvider = fileProvider;
        _hostEnvironment = hostEnvironment;
    }

    public ValidateOptionsResult Validate(string? name, LogFileEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // A path that is left behind for a turned-off endpoint shouldn't block startup. Without a path, the endpoint logs a warning and returns 404.
        if (options.FilePath == null || !options.IsEnabled(_managementOptionsMonitor.CurrentValue))
        {
            return ValidateOptionsResult.Success;
        }

        string? errorMessage = ValidateFilePath(options.FilePath, _hostEnvironment.ContentRootPath, _fileProvider);
        return errorMessage == null ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errorMessage);
    }

    /// <summary>
    /// Checks that the configured file path isn't empty, only contains valid characters, has wildcards only in the file name, and doesn't refer to a
    /// directory.
    /// </summary>
    /// <returns>
    /// A description of the problem, or <c>null</c> when the path is valid.
    /// </returns>
    internal static string? ValidateFilePath(string filePath, string contentRootPath, IFileProvider fileProvider)
    {
        ReadOnlySpan<char> filePathSpan = filePath.AsSpan();

        if (filePathSpan.IsEmpty || filePathSpan.IsWhiteSpace())
        {
            return $"'{FilePathKey}' must not be empty or whitespace.";
        }

        ReadOnlySpan<char> fileNameSpan = Path.GetFileName(filePathSpan);

        if (filePathSpan.ContainsAny(InvalidPathCharacters) || fileNameSpan.ContainsAny(InvalidFileNameCharacters))
        {
            return $"'{FilePathKey}' contains characters that are not valid in a path.";
        }

        string fullPath = Path.GetFullPath(filePath, contentRootPath);

        if (fileNameSpan.Length == 0 || IsExistingDirectory(fullPath, fileProvider))
        {
            return $"'{FilePathKey}' must refer to a file, but '{filePath}' is a directory.";
        }

        // Skip the root on Windows, because extended-length paths start with \\?\.
        ReadOnlySpan<char> directorySpan = Path.GetDirectoryName(fullPath.AsSpan());
        ReadOnlySpan<char> safeDirectorySpan = Platform.IsWindows ? StripRootFromPath(directorySpan) : directorySpan;

        if (safeDirectorySpan.ContainsAny(LogFileEndpointHandler.WildcardCharacters))
        {
            return $"'{FilePathKey}' can only contain wildcards in the file name, but was '{filePath}'.";
        }

        return null;
    }

    private static bool IsExistingDirectory(string fullPath, IFileProvider fileProvider)
    {
        try
        {
            IDirectoryContents contents = fileProvider.GetDirectoryContents(fullPath);
            return contents.Exists;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static ReadOnlySpan<char> StripRootFromPath(ReadOnlySpan<char> pathSpan)
    {
        ReadOnlySpan<char> rootSpan = Path.GetPathRoot(pathSpan);
        return pathSpan[rootSpan.Length..];
    }
}
