// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Microsoft.Extensions.Options;

namespace Steeltoe.Management.Endpoint.Actuators.LogFile;

/// <summary>
/// Rejects a misconfigured log file path at startup, instead of failing silently when the endpoint is invoked.
/// </summary>
internal sealed class ValidateLogFileEndpointOptions : IValidateOptions<LogFileEndpointOptions>
{
    public ValidateOptionsResult Validate(string? name, LogFileEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Without a file path, the endpoint is turned off by default, and it logs a warning when it is enabled anyway.
        if (string.IsNullOrWhiteSpace(options.FilePath))
        {
            return ValidateOptionsResult.Success;
        }

        string? error = ValidateFilePath(options.FilePath);
        return error == null ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(error);
    }

    private static string? ValidateFilePath(string filePath)
    {
        string fullPath;

        try
        {
            fullPath = LogFileEndpointHandler.GetFullPath(filePath);
        }
        catch (ArgumentException exception)
        {
            return $"'Management:Endpoints:LogFile:FilePath' contains an invalid path: {exception.Message}";
        }

        string? directory = Path.GetDirectoryName(fullPath);

        if (directory == null || Path.GetFileName(fullPath).Length == 0)
        {
            return $"'Management:Endpoints:LogFile:FilePath' must include a file name, but was '{filePath}'.";
        }

        // Skip the root, because extended-length paths on Windows start with \\?\.
        string? root = Path.GetPathRoot(directory);

        if (directory.AsSpan(root?.Length ?? 0).ContainsAny(LogFileEndpointHandler.WildcardCharacters))
        {
            return $"'Management:Endpoints:LogFile:FilePath' can only contain wildcards in the file name, but was '{filePath}'.";
        }

        return null;
    }
}
