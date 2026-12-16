// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Steeltoe.Common;
using Steeltoe.Common.Extensions;
using Steeltoe.Management.Endpoint.Actuators.Health;
using Steeltoe.Management.Endpoint.Configuration;

#pragma warning disable S107 // Methods should not have too many parameters

namespace Steeltoe.Management.Endpoint.SpringBootAdminClient;

internal sealed partial class SpringBootAdminRefreshRunner
{
    private readonly AppUrlCalculator _appUrlCalculator;
    private readonly SpringBootAdminApiClient _springBootAdminApiClient;
    private readonly IOptionsMonitor<SpringBootAdminClientOptions> _clientOptionsMonitor;
    private readonly IOptionsMonitor<ManagementOptions> _managementOptionsMonitor;
    private readonly IOptionsMonitor<HealthEndpointOptions> _healthOptionsMonitor;
    private readonly TimeProvider _timeProvider;
    private readonly IApplicationInstanceInfo _applicationInstanceInfo;
    private readonly ILogger<SpringBootAdminRefreshRunner> _logger;

    private volatile string? _lastRegistrationId;
    private volatile SpringBootAdminClientOptions? _lastGoodOptions;

    internal string? LastRegistrationId => _lastRegistrationId;
    internal SpringBootAdminClientOptions? LastGoodOptions => _lastGoodOptions;
    internal event EventHandler? CycleCompleted;

    public SpringBootAdminRefreshRunner(AppUrlCalculator appUrlCalculator, SpringBootAdminApiClient springBootAdminApiClient,
        IOptionsMonitor<SpringBootAdminClientOptions> clientOptionsMonitor, IOptionsMonitor<ManagementOptions> managementOptionsMonitor,
        IOptionsMonitor<HealthEndpointOptions> healthOptionsMonitor, TimeProvider timeProvider, IApplicationInstanceInfo applicationInstanceInfo,
        ILogger<SpringBootAdminRefreshRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(appUrlCalculator);
        ArgumentNullException.ThrowIfNull(springBootAdminApiClient);
        ArgumentNullException.ThrowIfNull(clientOptionsMonitor);
        ArgumentNullException.ThrowIfNull(managementOptionsMonitor);
        ArgumentNullException.ThrowIfNull(healthOptionsMonitor);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(applicationInstanceInfo);
        ArgumentNullException.ThrowIfNull(logger);

        _appUrlCalculator = appUrlCalculator;
        _springBootAdminApiClient = springBootAdminApiClient;
        _clientOptionsMonitor = clientOptionsMonitor;
        _managementOptionsMonitor = managementOptionsMonitor;
        _healthOptionsMonitor = healthOptionsMonitor;
        _timeProvider = timeProvider;
        _applicationInstanceInfo = applicationInstanceInfo;
        _logger = logger;
    }

    public async Task RunAsync(bool isFirstTime, CancellationToken cancellationToken)
    {
        try
        {
            LogValidatingOptions();
            SpringBootAdminClientOptions clientOptions = _clientOptionsMonitor.CurrentValue;

            if (!isFirstTime && clientOptions.RefreshInterval <= TimeSpan.Zero)
            {
                // Periodic refresh was turned off since this cycle got scheduled. Skip it, using the very same options snapshot that
                // made this decision, so a stale tick can never end up registering with a server that a concurrent configuration
                // change just switched away from (which reading a separately-updated flag, like a timer's Period, could allow).
                return;
            }

            ValidateAndSetOptions(clientOptions);

            if (_lastGoodOptions?.Url != null && !string.Equals(_lastGoodOptions.Url, clientOptions.Url, StringComparison.OrdinalIgnoreCase))
            {
                LogUrlChanged(_lastGoodOptions.Url, clientOptions.Url);
                await SafeUnregisterAsync(_lastGoodOptions, cancellationToken);
            }

            await RegisterAsync(clientOptions, isFirstTime, cancellationToken);
        }
        finally
        {
            CycleCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ValidateAndSetOptions(SpringBootAdminClientOptions options)
    {
        // Not using IConfigureOptions here, because the calculation of BaseUrl requires that ASP.NET dynamic port bindings have been assigned,
        // which happens just before the app has fully started. Instead of lazily binding each time configuration has changed
        // (which may happen too soon, and then never again), we rebind on each registration to ensure configuration changes are taken into account.

        List<string> errors = [];

        if (string.IsNullOrEmpty(options.Url))
        {
            errors.Add($"{nameof(SpringBootAdminClientOptions.Url)} must be configured");
        }
        else if (!Uri.IsWellFormedUriString(options.Url, UriKind.Absolute))
        {
            errors.Add($"{nameof(SpringBootAdminClientOptions.Url)} must be configured as an absolute URL");
        }

        if (options.BaseScheme is not null and not "http" and not "https")
        {
            errors.Add($"{nameof(SpringBootAdminClientOptions.BaseScheme)} must be null, 'http' or 'https'");
        }

        if (options.BasePort is not null and not (> 0 and < 65536))
        {
            errors.Add($"{nameof(SpringBootAdminClientOptions.BasePort)} must be in range 1-65535");
        }

        if (options.BasePath != null && (options.BasePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            options.BasePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            // In Steeltoe v4, the BasePath setting was renamed to BaseUrl, and the meaning of BasePath changed.
            errors.Add($"Use {nameof(SpringBootAdminClientOptions.BaseUrl)} instead of {nameof(SpringBootAdminClientOptions.BasePath)} " +
                $"to configure the absolute URL to register with");
        }
        else
        {
            options.ApplicationName ??= _applicationInstanceInfo.ApplicationName;
            options.BaseUrl ??= _appUrlCalculator.AutoDetectAppUrl(options);

            if (string.IsNullOrEmpty(options.BaseUrl))
            {
                errors.Add($"{nameof(SpringBootAdminClientOptions.BaseUrl)} must be configured");
            }
            else if (!Uri.IsWellFormedUriString(options.BaseUrl, UriKind.Absolute))
            {
                errors.Add($"{nameof(SpringBootAdminClientOptions.BaseUrl)} must be configured as an absolute URL");
            }
        }

        ValidateMetadata(options, errors);

        if (errors.Count > 0)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(SpringBootAdminClientOptions), errors);
        }
    }

    private static void ValidateMetadata(SpringBootAdminClientOptions options, List<string> errors)
    {
        // Spring Boot Admin expects metadata to be a string map. Since v4, a value that is an object or array is rejected, and the
        // result of sending null differs between versions. Instead of guessing a conversion, require string values.
        foreach ((string key, object? value) in options.Metadata)
        {
            if (value is not string)
            {
                errors.Add($"{nameof(SpringBootAdminClientOptions.Metadata)} value for key '{key}' must be a string");
            }
        }
    }

    private async Task RegisterAsync(SpringBootAdminClientOptions clientOptions, bool isFirstTime, CancellationToken cancellationToken)
    {
        Application app = CreateApplication(new Uri(clientOptions.BaseUrl!), clientOptions);

        if (isFirstTime)
        {
            LogRegisteringFirstTime(clientOptions.Url);
        }
        else
        {
            LogRegisteringNotFirstTime(clientOptions.Url);
        }

        _lastRegistrationId = await _springBootAdminApiClient.RegisterAsync(app, clientOptions, cancellationToken);
        _lastGoodOptions = clientOptions;
    }

    private Application CreateApplication(Uri baseUri, SpringBootAdminClientOptions clientOptions)
    {
        ManagementOptions managementOptions = _managementOptionsMonitor.CurrentValue;
        HealthEndpointOptions healthOptions = _healthOptionsMonitor.CurrentValue;

        var healthUriBuilder = new UriBuilder(baseUri)
        {
            Path = healthOptions.GetEndpointPath(managementOptions.Path)
        };

        var managementUriBuilder = new UriBuilder(baseUri)
        {
            Path = managementOptions.Path
        };

        var metadata = new Dictionary<string, object>
        {
            ["startup"] = _timeProvider.GetUtcNow().UtcDateTime
        };

        foreach ((string key, object value) in clientOptions.Metadata)
        {
            metadata[key] = value;
        }

        return new Application(clientOptions.ApplicationName!, managementUriBuilder.Uri, healthUriBuilder.Uri, baseUri, metadata);
    }

    public async Task CleanupAsync(CancellationToken cancellationToken)
    {
        if (_lastGoodOptions != null)
        {
            await SafeUnregisterAsync(_lastGoodOptions, cancellationToken);
        }
    }

    private async Task SafeUnregisterAsync(SpringBootAdminClientOptions clientOptions, CancellationToken cancellationToken)
    {
        if (_lastRegistrationId != null)
        {
            try
            {
                LogUnregistering(clientOptions.Url);
                await _springBootAdminApiClient.UnregisterAsync(_lastRegistrationId, clientOptions, cancellationToken);
                _lastRegistrationId = null;
            }
            catch (Exception exception)
            {
                if (!exception.IsCancellation())
                {
                    LogUnregisterFailed(exception, clientOptions.Url);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Validating options.")]
    private partial void LogValidatingOptions();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Spring Boot Admin Server URL changed from {LastUrl} to {NewUrl}, unregistering first.")]
    private partial void LogUrlChanged(string? lastUrl, string? newUrl);

    [LoggerMessage(Level = LogLevel.Information, Message = "Registering with Spring Boot Admin Server at {Url}.")]
    private partial void LogRegisteringFirstTime(string? url);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Registering with Spring Boot Admin Server at {Url}.")]
    private partial void LogRegisteringNotFirstTime(string? url);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Unregistering from Spring Boot Admin Server at {Url}.")]
    private partial void LogUnregistering(string? url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to unregister from Spring Boot Admin server at {Url}.")]
    private partial void LogUnregisterFailed(Exception exception, string? url);
}
