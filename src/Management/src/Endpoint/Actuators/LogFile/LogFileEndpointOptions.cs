// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Steeltoe.Management.Configuration;

namespace Steeltoe.Management.Endpoint.Actuators.LogFile;

public sealed class LogFileEndpointOptions : EndpointOptions
{
    /// <summary>
    /// Gets or sets the permissions required to access this endpoint, when running on Cloud Foundry. Default value: Full.
    /// </summary>
    public override EndpointPermissions RequiredPermissions { get; set; } = EndpointPermissions.Full;

    /// <summary>
    /// Gets or sets the path to the log file on disk. A relative path is resolved from the base directory of the application, not the current directory. The
    /// file name (but not the directory) can contain the wildcards * and ?, in which case the matching file with the most recent last modified time is
    /// returned. When not set, this endpoint is turned off, unless it is explicitly enabled.
    /// </summary>
    public string? FilePath { get; set; }
}
