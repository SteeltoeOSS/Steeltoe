// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Steeltoe.Management.Endpoint.Configuration;

namespace Steeltoe.Management.Endpoint.Actuators.LogFile;

/// <summary>
/// Fails at startup when the log file actuator is enabled, but its file path is invalid. This doesn't use <see cref="IValidateOptions{TOptions}" />,
/// because that also runs when the configuration changes at runtime, which would break all code that reads the options until the path is fixed.
/// </summary>
internal sealed class LogFileStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        ArgumentNullException.ThrowIfNull(next);

        return app =>
        {
            ValidateFilePath(app.ApplicationServices);
            next.Invoke(app);
        };
    }

    private static void ValidateFilePath(IServiceProvider serviceProvider)
    {
        LogFileEndpointOptions endpointOptions = serviceProvider.GetRequiredService<IOptionsMonitor<LogFileEndpointOptions>>().CurrentValue;
        ManagementOptions managementOptions = serviceProvider.GetRequiredService<IOptionsMonitor<ManagementOptions>>().CurrentValue;

        // Without a file path, the endpoint is turned off by default, and it logs a warning when it is enabled anyway.
        if (!endpointOptions.IsEnabled(managementOptions) || string.IsNullOrWhiteSpace(endpointOptions.FilePath))
        {
            return;
        }

        string? error = LogFileEndpointHandler.ValidateFilePath(endpointOptions.FilePath);

        if (error != null)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(LogFileEndpointOptions), [error]);
        }
    }
}
