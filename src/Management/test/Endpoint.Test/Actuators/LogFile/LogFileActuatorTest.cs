// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Core;
using Steeltoe.Common.TestResources;
using Steeltoe.Common.TestResources.IO;
using Steeltoe.Management.Configuration;
using Steeltoe.Management.Endpoint.Actuators.Hypermedia;
using Steeltoe.Management.Endpoint.Actuators.LogFile;

namespace Steeltoe.Management.Endpoint.Test.Actuators.LogFile;

public sealed class LogFileActuatorTest
{
    private const string LogFileContent = "0123456789";

    private static readonly string LogDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
    private static readonly string LogFilePath = Path.Combine(LogDirectory, "app.log");
    private static readonly DateTimeOffset BaseTime = 1.January(2026).At(12, 0).AsUtc();

    [Fact]
    public async Task Registers_dependent_services()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(FakeHostEnvironment.Instance);
        services.AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build());
        services.AddLogFileActuator();
        await using ServiceProvider serviceProvider = services.BuildServiceProvider(true);

        // ReSharper disable once AccessToDisposedClosure
        Action action = () => serviceProvider.GetRequiredService<LogFileEndpointMiddleware>();

        action.Should().NotThrow();
    }

    [Fact]
    public async Task Configures_default_settings()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(FakeHostEnvironment.Instance);
        services.AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build());
        services.AddLogFileActuator();
        await using ServiceProvider serviceProvider = services.BuildServiceProvider(true);

        LogFileEndpointOptions options = serviceProvider.GetRequiredService<IOptions<LogFileEndpointOptions>>().Value;

        options.FilePath.Should().BeNull();
        options.Enabled.Should().BeFalse();
        options.Id.Should().Be("logfile");
        options.Path.Should().Be("logfile");
        options.RequiredPermissions.Should().Be(EndpointPermissions.Full);

        options.GetSafeAllowedVerbs().Should().ContainSingle().Subject.Should().Be("GET");
        options.RequiresExactMatch().Should().BeTrue();
        options.GetPathMatchPattern("/actuators").Should().Be("/actuators/logfile");
    }

    [Fact]
    public async Task Configures_custom_settings()
    {
        var appSettings = new Dictionary<string, string?>
        {
            ["Management:Endpoints:LogFile:FilePath"] = "logs/app.log",
            ["Management:Endpoints:LogFile:Enabled"] = "true",
            ["Management:Endpoints:LogFile:Id"] = "test-actuator-id",
            ["Management:Endpoints:LogFile:Path"] = "test-actuator-path",
            ["Management:Endpoints:LogFile:RequiredPermissions"] = "restricted",
            ["Management:Endpoints:LogFile:AllowedVerbs:0"] = "post"
        };

        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(FakeHostEnvironment.Instance);
        services.AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().AddInMemoryCollection(appSettings).Build());
        services.AddLogFileActuator();
        await using ServiceProvider serviceProvider = services.BuildServiceProvider(true);

        LogFileEndpointOptions options = serviceProvider.GetRequiredService<IOptions<LogFileEndpointOptions>>().Value;

        options.FilePath.Should().Be("logs/app.log");
        options.Enabled.Should().BeTrue();
        options.Id.Should().Be("test-actuator-id");
        options.Path.Should().Be("test-actuator-path");
        options.RequiredPermissions.Should().Be(EndpointPermissions.Restricted);

        options.GetSafeAllowedVerbs().Should().ContainSingle().Subject.Should().Be("POST");
        options.RequiresExactMatch().Should().BeTrue();
        options.GetPathMatchPattern("/alt-actuators").Should().Be("/alt-actuators/test-actuator-path");
    }

    [Fact]
    public async Task Does_not_turn_off_endpoint_when_file_path_is_configured()
    {
        var appSettings = new Dictionary<string, string?>
        {
            ["Management:Endpoints:LogFile:FilePath"] = "logs/app.log"
        };

        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(FakeHostEnvironment.Instance);
        services.AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().AddInMemoryCollection(appSettings).Build());
        services.AddLogFileActuator();
        await using ServiceProvider serviceProvider = services.BuildServiceProvider(true);

        LogFileEndpointOptions options = serviceProvider.GetRequiredService<IOptions<LogFileEndpointOptions>>().Value;

        options.Enabled.Should().BeNull();
    }

    [Theory]
    [InlineData("", "'Management:Endpoints:LogFile:FilePath' must not be empty or whitespace.")]
    [InlineData(" ", "'Management:Endpoints:LogFile:FilePath' must not be empty or whitespace.")]
    [InlineData("logs/*/app.log", "'Management:Endpoints:LogFile:FilePath' can only contain wildcards in the file name, but was 'logs/*/app.log'.")]
    [InlineData("lo?s/app*.log", "'Management:Endpoints:LogFile:FilePath' can only contain wildcards in the file name, but was 'lo?s/app*.log'.")]
    [InlineData("/logs*/app.log", "'Management:Endpoints:LogFile:FilePath' can only contain wildcards in the file name, but was '/logs*/app.log'.")]
    [InlineData("logs/", "'Management:Endpoints:LogFile:FilePath' must refer to a file, but 'logs/' is a directory.")]
    public async Task Fails_at_startup_when_file_path_is_invalid(string filePath, string expectedError)
    {
        await using HostWrapper app = BuildHost(GetAppSettings(filePath));

        // ReSharper disable once AccessToDisposedClosure
        Func<Task> action = async () => await app.StartAsync(TestContext.Current.CancellationToken);

        OptionsValidationException exception = (await action.Should().ThrowExactlyAsync<OptionsValidationException>()).Which;
        exception.Failures.Should().ContainSingle().Which.Should().Be(expectedError);
    }

    [FactSkippedOnPlatform(nameof(OSPlatform.Linux), nameof(OSPlatform.OSX))]
    public async Task Fails_at_startup_when_file_path_is_network_share_without_file_name()
    {
        // Backslashes only separate path segments on Windows. Elsewhere, this is a valid file name.
        await using HostWrapper app = BuildHost(GetAppSettings(@"\\server\share"));

        // ReSharper disable once AccessToDisposedClosure
        Func<Task> action = async () => await app.StartAsync(TestContext.Current.CancellationToken);

        const string expectedError = @"'Management:Endpoints:LogFile:FilePath' must refer to a file, but '\\server\share' is a directory.";

        OptionsValidationException exception = (await action.Should().ThrowExactlyAsync<OptionsValidationException>()).Which;
        exception.Failures.Should().ContainSingle().Which.Should().Be(expectedError);
    }

    [Fact]
    public async Task Fails_at_startup_when_file_path_contains_invalid_characters()
    {
        await using HostWrapper app = BuildHost(GetAppSettings("logs/app\0.log"));

        // ReSharper disable once AccessToDisposedClosure
        Func<Task> action = async () => await app.StartAsync(TestContext.Current.CancellationToken);

        await action.Should().ThrowExactlyAsync<OptionsValidationException>()
            .WithMessage("'Management:Endpoints:LogFile:FilePath' contains characters that are not valid in a path.");
    }

    [Fact]
    public async Task Fails_at_startup_when_file_path_is_a_directory()
    {
        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeDirectory(LogDirectory);

        await using HostWrapper app = BuildHost(GetAppSettings(LogDirectory), fileProvider);

        // ReSharper disable once AccessToDisposedClosure
        Func<Task> action = async () => await app.StartAsync(TestContext.Current.CancellationToken);

        await action.Should().ThrowExactlyAsync<OptionsValidationException>()
            .WithMessage($"'Management:Endpoints:LogFile:FilePath' must refer to a file, but '{LogDirectory}' is a directory.");
    }

    [Fact]
    public async Task Fails_at_startup_when_relative_file_path_is_a_directory_in_content_root()
    {
        using var contentRoot = new Sandbox();

        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeDirectory(Path.Combine(contentRoot.FullPath, "logs"));

        await using HostWrapper app = BuildHost(GetAppSettings("logs"), fileProvider, contentRootPath: contentRoot.FullPath);

        // ReSharper disable once AccessToDisposedClosure
        Func<Task> action = async () => await app.StartAsync(TestContext.Current.CancellationToken);

        await action.Should().ThrowExactlyAsync<OptionsValidationException>()
            .WithMessage("'Management:Endpoints:LogFile:FilePath' must refer to a file, but 'logs' is a directory.");
    }

    [Theory]
    [InlineData("Management:Endpoints:LogFile:Enabled")]
    [InlineData("Management:Endpoints:Enabled")]
    public async Task Does_not_fail_at_startup_when_file_path_is_invalid_and_endpoint_is_turned_off(string enabledKey)
    {
        Dictionary<string, string?> appSettings = GetAppSettings("logs/*/app.log");
        appSettings[enabledKey] = "false";

        await using HostWrapper host = await StartHostAsync(appSettings);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(HostBuilderType.Host)]
    [InlineData(HostBuilderType.WebHost)]
    [InlineData(HostBuilderType.WebApplication)]
    public async Task Endpoint_returns_entire_log_file(HostBuilderType hostBuilderType)
    {
        const string fileContent = "Hello, wörld! 👋\n";
        byte[] fileBytes = Encoding.UTF8.GetBytes(fileContent);

        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeFile(LogFilePath, fileBytes);

        await using HostWrapper host = hostBuilderType.Build(builder =>
        {
            builder.ConfigureAppConfiguration(configurationBuilder => configurationBuilder.AddInMemoryCollection(GetAppSettings(LogFilePath)));

            builder.ConfigureServices(services =>
            {
                services.AddKeyedSingleton<IFileProvider>(LogFileEndpointHandler.FileProviderServiceKey, fileProvider);
                services.AddLogFileActuator();
            });
        });

        await host.StartAsync(TestContext.Current.CancellationToken);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await httpClient.GetAsync(new Uri("http://localhost/actuator/logfile"), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.AcceptRanges.Should().ContainSingle().Which.Should().Be("bytes");

        response.Content.Headers.ContentType.Should().NotBeNull();
        response.Content.Headers.ContentType.ToString().Should().Be("text/plain");
        response.Content.Headers.ContentLength.Should().Be(fileBytes.Length);
        response.Content.Headers.ContentRange.Should().BeNull();

        byte[] responseBody = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Equal(fileBytes);
    }

    [Theory]
    [InlineData("bytes=0-3", "0123", "bytes 0-3/10", 0)]
    [InlineData("bytes=6-", "6789", "bytes 6-9/10", 6)]
    [InlineData("bytes=-4", "6789", "bytes 6-9/10", 6)]
    [InlineData("bytes=8-100", "89", "bytes 8-9/10", 8)]
    [InlineData("bytes=-100", "0123456789", "bytes 0-9/10", 0)]
    [InlineData("bytes=9-9", "9", "bytes 9-9/10", 9)]
    [InlineData("bytes=0-9", "0123456789", "bytes 0-9/10", 0)]
    [InlineData("BYTES=2-4", "234", "bytes 2-4/10", 2)]
    public async Task Endpoint_returns_requested_byte_range(string rangeHeader, string expectedContent, string expectedContentRange, int offset)
    {
        using CapturingLoggerProvider loggerProvider = CreateLoggerProvider();
        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), CreateFileProvider(LogFileContent), loggerProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, rangeHeader);

        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        response.Headers.AcceptRanges.Should().ContainSingle().Which.Should().Be("bytes");
        response.Content.Headers.ContentType.Should().NotBeNull();
        response.Content.Headers.ContentType.ToString().Should().Be("text/plain");
        response.Content.Headers.ContentLength.Should().Be(expectedContent.Length);
        response.Content.Headers.ContentRange.Should().NotBeNull();
        response.Content.Headers.ContentRange.ToString().Should().Be(expectedContentRange);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be(expectedContent);

        IList<string> logMessages = loggerProvider.GetAll();

        logMessages.Should().ContainSingle().Which.Should().Be(
            $"DBUG {typeof(LogFileEndpointHandler)}: Returning {expectedContent.Length} bytes at offset {offset} from log file '{LogFilePath}'.");
    }

    [Theory]
    [InlineData("bytes=10-", LogFileContent, "bytes */10")]
    [InlineData("bytes=100-200", LogFileContent, "bytes */10")]
    [InlineData("bytes=-0", LogFileContent, "bytes */10")]
    [InlineData("bytes=0-1, 4-5", LogFileContent, "bytes */10")]
    [InlineData("bytes=0-", "", "bytes */0")]
    [InlineData("bytes=-300", "", "bytes */0")]
    public async Task Endpoint_rejects_unsatisfiable_byte_range(string rangeHeader, string fileContent, string expectedContentRange)
    {
        using CapturingLoggerProvider loggerProvider = CreateLoggerProvider();
        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), CreateFileProvider(fileContent), loggerProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, rangeHeader);

        response.StatusCode.Should().Be(HttpStatusCode.RequestedRangeNotSatisfiable);
        response.Content.Headers.ContentRange.Should().NotBeNull();
        response.Content.Headers.ContentRange.ToString().Should().Be(expectedContentRange);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().BeEmpty();

        IList<string> logMessages = loggerProvider.GetAll();

        logMessages.Should().ContainSingle().Which.Should().Be(
            $"DBUG {typeof(LogFileEndpointHandler)}: Range '{rangeHeader}' is not satisfiable for log file '{LogFilePath}' with length {fileContent.Length}.");
    }

    [Fact]
    public async Task Endpoint_returns_empty_response_for_empty_log_file()
    {
        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), CreateFileProvider(string.Empty));
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentLength.Should().Be(0);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().BeEmpty();
    }

    [Theory]
    [InlineData("lines=0-3")]
    [InlineData("bytes=invalid")]
    [InlineData("bytes=5-2")]
    public async Task Endpoint_ignores_unsupported_or_invalid_range_header(string rangeHeader)
    {
        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), CreateFileProvider(LogFileContent));
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, rangeHeader);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentRange.Should().BeNull();

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be(LogFileContent);
    }

    [Fact]
    public async Task Endpoint_supports_tailing_by_Spring_Boot_Admin()
    {
        MemoryFileProvider fileProvider = CreateFileProvider("line 1\nline 2\n");

        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        // Spring Boot Admin first requests the tail of the file. It then polls from the last byte of the last complete line it has seen, and starts
        // over when it receives a range that is not satisfiable with a different total length, which indicates that the file was rolled over.
        using (HttpResponseMessage response = await SendGetRequestAsync(httpClient, "bytes=-307200"))
        {
            response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
            response.Content.Headers.ContentRange.Should().NotBeNull();
            response.Content.Headers.ContentRange.ToString().Should().Be("bytes 0-13/14");

            string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            responseBody.Should().Be("line 1\nline 2\n");
        }

        fileProvider.ReplaceFile(LogFilePath, "line 1\nline 2\nline 3\n");

        using (HttpResponseMessage response = await SendGetRequestAsync(httpClient, "bytes=13-"))
        {
            response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
            response.Content.Headers.ContentRange.Should().NotBeNull();
            response.Content.Headers.ContentRange.ToString().Should().Be("bytes 13-20/21");

            string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            responseBody.Should().Be("\nline 3\n");
        }

        fileProvider.ReplaceFile(LogFilePath, "new\n");

        using (HttpResponseMessage response = await SendGetRequestAsync(httpClient, "bytes=20-"))
        {
            response.StatusCode.Should().Be(HttpStatusCode.RequestedRangeNotSatisfiable);
            response.Content.Headers.ContentRange.Should().NotBeNull();
            response.Content.Headers.ContentRange.ToString().Should().Be("bytes */4");

            string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            responseBody.Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData("app.log")]
    [InlineData("app*.log")]
    public async Task Endpoint_resolves_relative_path_from_content_root(string fileName)
    {
        using var contentRoot = new Sandbox();

        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeFile(Path.Combine(contentRoot.FullPath, "logs", "app.log"), LogFileContent);

        await using HostWrapper host =
            await StartHostAsync(GetAppSettings(Path.Combine("logs", fileName)), fileProvider, contentRootPath: contentRoot.FullPath);

        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be(LogFileContent);
    }

    [Fact]
    public async Task Endpoint_does_not_select_other_files_when_path_has_no_wildcard()
    {
        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeFile(LogFilePath, "first", BaseTime);
        fileProvider.IncludeFile(Path.Combine(LogDirectory, "app_001.log"), "second", BaseTime.AddHours(1));

        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be("first");
    }

    [Theory]
    [InlineData("app*.log")]
    [InlineData("app_00?.log")]
    [InlineData("*.log")]
    public async Task Endpoint_returns_newest_file_matching_wildcard(string fileName)
    {
        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeFile(LogFilePath, "oldest", BaseTime);
        fileProvider.IncludeFile(Path.Combine(LogDirectory, "app_001.log"), "newest", BaseTime.AddHours(2));
        fileProvider.IncludeFile(Path.Combine(LogDirectory, "app_002.log"), "middle", BaseTime.AddHours(1));
        fileProvider.IncludeFile(Path.Combine(LogDirectory, "app_003.txt"), "unrelated", BaseTime.AddHours(3));

        await using HostWrapper host = await StartHostAsync(GetAppSettings(Path.Combine(LogDirectory, fileName)), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be("newest");
    }

    [Fact]
    public async Task Endpoint_returns_alphabetically_last_file_when_matching_files_have_same_last_modified_time()
    {
        string fileToSelect = Path.Combine(LogDirectory, "app_002.log");
        const string contentToSelect = "second";

        using CapturingLoggerProvider loggerProvider = CreateLoggerProvider();
        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeFile(Path.Combine(LogDirectory, "app_001.log"), "first", BaseTime);
        fileProvider.IncludeFile(fileToSelect, contentToSelect, BaseTime);

        await using HostWrapper host = await StartHostAsync(GetAppSettings(Path.Combine(LogDirectory, "app_*.log")), fileProvider, loggerProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be(contentToSelect);

        IList<string> logMessages = loggerProvider.GetAll();

        logMessages.Should().ContainSingle().Which.Should().Be(
            $"DBUG {typeof(LogFileEndpointHandler)}: Returning {contentToSelect.Length} bytes at offset 0 from log file '{fileToSelect}'.");
    }

    [Fact]
    public async Task Endpoint_returns_newer_file_matching_wildcard_after_roll_over()
    {
        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeFile(LogFilePath, "first", BaseTime);

        await using HostWrapper host = await StartHostAsync(GetAppSettings(Path.Combine(LogDirectory, "app*.log")), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        using (HttpResponseMessage response = await SendGetRequestAsync(httpClient, null))
        {
            string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            responseBody.Should().Be("first");
        }

        fileProvider.IncludeFile(Path.Combine(LogDirectory, "app_001.log"), "second", BaseTime.AddMinutes(1));

        using (HttpResponseMessage response = await SendGetRequestAsync(httpClient, null))
        {
            string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            responseBody.Should().Be("second");
        }
    }

    [Fact]
    public async Task Endpoint_applies_byte_range_to_newest_file_matching_wildcard()
    {
        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeFile(LogFilePath, LogFileContent, BaseTime);
        fileProvider.IncludeFile(Path.Combine(LogDirectory, "app_001.log"), "abcdef", BaseTime.AddMinutes(1));

        await using HostWrapper host = await StartHostAsync(GetAppSettings(Path.Combine(LogDirectory, "app*.log")), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, "bytes=-2");

        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        response.Content.Headers.ContentRange.Should().NotBeNull();
        response.Content.Headers.ContentRange.ToString().Should().Be("bytes 4-5/6");

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be("ef");
    }

    [Fact]
    public async Task Endpoint_ignores_directories_matching_wildcard()
    {
        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeDirectory(Path.Combine(LogDirectory, "app_dir.log"));
        fileProvider.IncludeFile(LogFilePath, "file", BaseTime);

        await using HostWrapper host = await StartHostAsync(GetAppSettings(Path.Combine(LogDirectory, "app*.log")), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be("file");
    }

    [Fact]
    public async Task Endpoint_returns_not_found_when_log_file_does_not_exist()
    {
        using CapturingLoggerProvider loggerProvider = CreateLoggerProvider();
        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), new MemoryFileProvider(), loggerProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        IList<string> logMessages = loggerProvider.GetAll();
        logMessages.Should().ContainSingle().Which.Should().Be($"DBUG {typeof(LogFileEndpointHandler)}: Log file '{LogFilePath}' does not exist.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Endpoint_returns_not_found_when_no_file_matches_wildcard(bool directoryExists)
    {
        var fileProvider = new MemoryFileProvider();

        if (directoryExists)
        {
            fileProvider.IncludeFile(Path.Combine(LogDirectory, "other.txt"), "other", BaseTime);
        }

        await using HostWrapper host = await StartHostAsync(GetAppSettings(Path.Combine(LogDirectory, "app*.log")), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Endpoint_returns_not_found_and_logs_warning_when_path_is_a_directory()
    {
        using CapturingLoggerProvider loggerProvider = CreateLoggerProvider();
        var fileProvider = new MemoryFileProvider();
        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogDirectory), fileProvider, loggerProvider);
        using HttpClient httpClient = host.GetTestClient();

        // Startup fails when the path refers to an existing directory, so the directory is created afterward.
        fileProvider.IncludeDirectory(LogDirectory);

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        IList<string> logMessages = loggerProvider.GetAll();

        logMessages.Should().ContainSingle().Which.Should().Be(
            $"WARN {typeof(LogFileEndpointHandler)}: The log file actuator is enabled, but the configured log file path is invalid. " +
            $"'Management:Endpoints:LogFile:FilePath' must refer to a file, but '{LogDirectory}' is a directory.");
    }

    [Fact]
    public async Task Endpoint_returns_not_found_and_logs_warning_when_enabled_without_file_path()
    {
        var appSettings = new Dictionary<string, string?>
        {
            ["Management:Endpoints:Actuator:Exposure:Include:0"] = "logfile",
            ["Management:Endpoints:LogFile:Enabled"] = "true"
        };

        using CapturingLoggerProvider loggerProvider = CreateLoggerProvider();
        await using HostWrapper host = await StartHostAsync(appSettings, new MemoryFileProvider(), loggerProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        IList<string> logMessages = loggerProvider.GetAll();

        logMessages.Should().ContainSingle().Which.Should().Be(
            $"WARN {typeof(LogFileEndpointHandler)}: The log file actuator is enabled, but no log file is configured. " +
            "Set 'Management:Endpoints:LogFile:FilePath' to the path of the log file.");
    }

    [Fact]
    public async Task Actuators_fail_until_file_path_that_became_invalid_at_runtime_is_fixed()
    {
        const string validAppSettingsJson = """
            {
              "Management:Endpoints:Actuator:Exposure:Include:0": "logfile",
              "Management:Endpoints:LogFile:FilePath": "logs/app.log"
            }
            """;

        var appSettingsFileProvider = new MemoryFileProvider();
        appSettingsFileProvider.IncludeAppSettingsJsonFile(validAppSettingsJson);

        using var contentRoot = new Sandbox();

        var logFileProvider = new MemoryFileProvider();
        logFileProvider.IncludeFile(Path.Combine(contentRoot.FullPath, "logs", "app.log"), LogFileContent);

        await using HostWrapper host = await StartHostAsync(null, logFileProvider, configureBuilder: builder =>
        {
            builder.Configuration.AddInMemoryAppSettingsJsonFile(appSettingsFileProvider);
            builder.Services.AddHypermediaActuator();
        }, contentRootPath: contentRoot.FullPath);

        using HttpClient httpClient = host.GetTestClient();

        await AssertActuatorsRespondAsync(httpClient);

        appSettingsFileProvider.ReplaceAppSettingsJsonFile("""
            {
              "Management:Endpoints:Actuator:Exposure:Include:0": "logfile",
              "Management:Endpoints:LogFile:FilePath": "logs/*/app.log"
            }
            """);

        const string expectedError = "'Management:Endpoints:LogFile:FilePath' can only contain wildcards in the file name, but was 'logs/*/app.log'.";

#if NET11_0_OR_GREATER
        appSettingsFileProvider.NotifyChanged();
#else
        // Before .NET 11, configuration files are reloaded synchronously, so the options monitor throws while it handles the change notification.
        Action reloadAction = appSettingsFileProvider.NotifyChanged;
        reloadAction.Should().Throw<OptionsValidationException>().WithMessage(expectedError);
#endif

        Func<Task> logFileAction = async () =>
        {
            // ReSharper disable once AccessToDisposedClosure
            using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);
        };

        await logFileAction.Should().ThrowExactlyAsync<OptionsValidationException>().WithMessage(expectedError);

        Func<Task> linksAction = async () =>
        {
            // ReSharper disable once AccessToDisposedClosure
            using HttpResponseMessage response = await httpClient.GetAsync(new Uri("http://localhost/actuator"), TestContext.Current.CancellationToken);
        };

        await linksAction.Should().ThrowExactlyAsync<OptionsValidationException>().WithMessage(expectedError);

        appSettingsFileProvider.ReplaceAppSettingsJsonFile(validAppSettingsJson);
        appSettingsFileProvider.NotifyChanged();

        await AssertActuatorsRespondAsync(httpClient);

        static async Task AssertActuatorsRespondAsync(HttpClient httpClient)
        {
            using HttpResponseMessage logFileResponse = await SendGetRequestAsync(httpClient, null);
            logFileResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using HttpResponseMessage linksResponse = await httpClient.GetAsync(new Uri("http://localhost/actuator"), TestContext.Current.CancellationToken);
            linksResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException), HttpStatusCode.Forbidden)]
    [InlineData(typeof(IOException), HttpStatusCode.Forbidden)]
    [InlineData(typeof(FileNotFoundException), HttpStatusCode.NotFound)]
    [InlineData(typeof(DirectoryNotFoundException), HttpStatusCode.NotFound)]
    public async Task Endpoint_returns_status_code_for_log_file_that_cannot_be_opened(Type exceptionType, HttpStatusCode expectedStatusCode)
    {
        MemoryFileProvider fileProvider = CreateFileProvider(LogFileContent);
        fileProvider.OnCreateReadStream(() => throw (Exception)Activator.CreateInstance(exceptionType)!);

        using CapturingLoggerProvider loggerProvider = CreateLoggerProvider();
        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), fileProvider, loggerProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(expectedStatusCode);

        IList<string> logMessages = loggerProvider.GetAll();

        logMessages.Should().ContainSingle().Which.Should().Be(expectedStatusCode == HttpStatusCode.Forbidden
            ? $"WARN {typeof(LogFileEndpointHandler)}: Log file '{LogFilePath}' could not be read."
            : $"DBUG {typeof(LogFileEndpointHandler)}: Log file '{LogFilePath}' does not exist.");
    }

    [Fact]
    public async Task Endpoint_returns_forbidden_when_log_directory_cannot_be_listed()
    {
        MemoryFileProvider fileProvider = CreateFileProvider(LogFileContent);
        fileProvider.OnGetDirectoryContents(_ => throw new UnauthorizedAccessException());

        await using HostWrapper host = await StartHostAsync(GetAppSettings(Path.Combine(LogDirectory, "app*.log")), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Endpoint_aborts_response_when_log_file_is_truncated_while_it_is_being_sent()
    {
        MemoryFileProvider fileProvider = CreateFileProvider(LogFileContent);
        fileProvider.OnCreateReadStream(() => new TruncatedStream([.. "0123"u8], LogFileContent.Length));

        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), fileProvider);
        using HttpClient httpClient = host.GetTestClient();

        Func<Task> action = async () =>
        {
            // ReSharper disable once AccessToDisposedClosure
            using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        };

        HttpRequestException exception = (await action.Should().ThrowExactlyAsync<HttpRequestException>()).Which;
        exception.GetBaseException().Message.Should().Be("The application aborted the request.");
    }

    [Fact]
    public async Task Endpoint_rejects_incompatible_accept_header()
    {
        await using HostWrapper host = await StartHostAsync(GetAppSettings(LogFilePath), CreateFileProvider(LogFileContent));
        using HttpClient httpClient = host.GetTestClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("http://localhost/actuator/logfile"));
        request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));

        using HttpResponseMessage response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotAcceptable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Endpoint_is_only_available_when_file_path_is_configured(bool isFilePathConfigured)
    {
        var appSettings = new Dictionary<string, string?>
        {
            ["Management:Endpoints:Actuator:Exposure:Include:0"] = "logfile",
            ["Management:Endpoints:LogFile:FilePath"] = isFilePathConfigured ? LogFilePath : null
        };

        await using HostWrapper host = await StartHostAsync(appSettings, CreateFileProvider(LogFileContent),
            configureBuilder: builder => builder.Services.AddHypermediaActuator());

        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage logFileResponse = await SendGetRequestAsync(httpClient, null);
        logFileResponse.StatusCode.Should().Be(isFilePathConfigured ? HttpStatusCode.OK : HttpStatusCode.NotFound);

        using HttpResponseMessage linksResponse = await httpClient.GetAsync(new Uri("http://localhost/actuator"), TestContext.Current.CancellationToken);
        linksResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        string linksResponseBody = await linksResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        JsonNode? linksNode = JsonNode.Parse(linksResponseBody)?["_links"];

        linksNode.Should().NotBeNull();
        linksNode.AsObject().ContainsKey("logfile").Should().Be(isFilePathConfigured);
    }

    // The following tests use the real file system, because file sharing between the endpoint and the logger can't be faked.

    [Fact]
    public async Task Endpoint_can_read_log_file_while_it_is_open_for_writing()
    {
        using var logFile = new TempFile();

        await using var writeStream = new FileStream(logFile.FullPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(writeStream);
        await writer.WriteAsync("first entry\n");
        await writer.FlushAsync(TestContext.Current.CancellationToken);

        await using HostWrapper host = await StartHostAsync(GetAppSettings(logFile.FullPath));
        using HttpClient httpClient = host.GetTestClient();

        using (HttpResponseMessage response = await SendGetRequestAsync(httpClient, null))
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);

            string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            responseBody.Should().Be("first entry\n");
        }

        await writer.WriteAsync("second entry\n");
        await writer.FlushAsync(TestContext.Current.CancellationToken);

        using (HttpResponseMessage response = await SendGetRequestAsync(httpClient, "bytes=12-"))
        {
            response.StatusCode.Should().Be(HttpStatusCode.PartialContent);

            string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            responseBody.Should().Be("second entry\n");
        }
    }

    [Fact]
    public async Task Endpoint_does_not_prevent_logger_from_deleting_log_file_while_it_is_being_read()
    {
        using var logFile = new TempFile();
        await File.WriteAllTextAsync(logFile.FullPath, LogFileContent, TestContext.Current.CancellationToken);

        var fileProvider = new PhysicalLogFileProvider();
        await using Stream stream = fileProvider.GetFileInfo(logFile.FullPath).CreateReadStream();

        // On Windows, this throws an IOException when the file was opened without FileShare.Delete.
        File.Delete(logFile.FullPath);

        byte[] buffer = new byte[LogFileContent.Length];
        await stream.ReadExactlyAsync(buffer, TestContext.Current.CancellationToken);
        Encoding.UTF8.GetString(buffer).Should().Be(LogFileContent);
    }

    [Fact]
    public async Task Endpoint_returns_newest_file_after_Serilog_rolls_over_on_file_size_limit()
    {
        using var sandbox = new Sandbox();
        string logFilePath = Path.Combine(sandbox.FullPath, "app.log");

        WriteEntriesWithRollOver(logFilePath);

        string[] files = Directory.GetFiles(sandbox.FullPath, "app*.log");
        files.Length.Should().BeGreaterThan(1);

        string newestFileName = files.Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.Ordinal).First().Name;

        newestFileName.Should().NotBe("app.log");

        await using HostWrapper host = await StartHostAsync(GetAppSettings(Path.Combine(sandbox.FullPath, "app*.log")));
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        string newestFileContent = await File.ReadAllTextAsync(Path.Combine(sandbox.FullPath, newestFileName), TestContext.Current.CancellationToken);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Be(newestFileContent);
        responseBody.Should().Contain("Entry 19");
    }

    [Fact]
    public async Task Endpoint_returns_frozen_first_file_after_Serilog_rolls_over_when_path_has_no_wildcard()
    {
        using var sandbox = new Sandbox();
        string logFilePath = Path.Combine(sandbox.FullPath, "app.log");

        WriteEntriesWithRollOver(logFilePath);

        await using HostWrapper host = await StartHostAsync(GetAppSettings(logFilePath));
        using HttpClient httpClient = host.GetTestClient();

        using HttpResponseMessage response = await SendGetRequestAsync(httpClient, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        string responseBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        responseBody.Should().Contain("Entry 00");
        responseBody.Should().NotContain("Entry 19");
    }

    private static void WriteEntriesWithRollOver(string logFilePath)
    {
        // Each entry is 20 bytes, so Serilog rolls over to app_001.log, app_002.log, and so on, after every 5 entries.
        using Logger logger = new LoggerConfiguration().WriteTo.File(logFilePath, fileSizeLimitBytes: 100, rollOnFileSizeLimit: true,
            outputTemplate: "{Message}{NewLine}").CreateLogger();

        for (int index = 0; index < 20; index++)
        {
            logger.Information("Entry {Index:D2} 0123456789", index);
        }
    }

    private static Dictionary<string, string?> GetAppSettings(string filePath)
    {
        return new Dictionary<string, string?>
        {
            ["Management:Endpoints:Actuator:Exposure:Include:0"] = "logfile",
            ["Management:Endpoints:LogFile:FilePath"] = filePath
        };
    }

    private static MemoryFileProvider CreateFileProvider(string content)
    {
        var fileProvider = new MemoryFileProvider();
        fileProvider.IncludeFile(LogFilePath, content);
        return fileProvider;
    }

    private static CapturingLoggerProvider CreateLoggerProvider()
    {
        return new CapturingLoggerProvider((category, level) => category == typeof(LogFileEndpointHandler).FullName && level >= LogLevel.Debug);
    }

    private static async Task<HostWrapper> StartHostAsync(Dictionary<string, string?>? appSettings, IFileProvider? fileProvider = null,
        ILoggerProvider? loggerProvider = null, Action<WebApplicationBuilder>? configureBuilder = null, string? contentRootPath = null)
    {
        HostWrapper host = BuildHost(appSettings, fileProvider, loggerProvider, configureBuilder, contentRootPath);
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }

    private static HostWrapper BuildHost(Dictionary<string, string?>? appSettings, IFileProvider? fileProvider = null, ILoggerProvider? loggerProvider = null,
        Action<WebApplicationBuilder>? configureBuilder = null, string? contentRootPath = null)
    {
        var appOptions = new WebApplicationOptions
        {
            ContentRootPath = contentRootPath
        };

        WebApplicationBuilder builder = TestWebApplicationBuilderFactory.Create(appOptions);

        if (appSettings != null)
        {
            builder.Configuration.AddInMemoryCollection(appSettings);
        }

        if (loggerProvider != null)
        {
            builder.Logging.SetMinimumLevel(LogLevel.Debug);
            builder.Logging.AddProvider(loggerProvider);
        }

        if (fileProvider != null)
        {
            builder.Services.AddKeyedSingleton(LogFileEndpointHandler.FileProviderServiceKey, fileProvider);
        }

        builder.Services.AddLogFileActuator();
        configureBuilder?.Invoke(builder);

        return HostWrapper.Wrap(builder.Build());
    }

    private static async Task<HttpResponseMessage> SendGetRequestAsync(HttpClient httpClient, string? rangeHeader)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("http://localhost/actuator/logfile"));
        request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/plain"));

        if (rangeHeader != null)
        {
            request.Headers.TryAddWithoutValidation("Range", rangeHeader).Should().BeTrue();
        }

        return await httpClient.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Simulates a log file that is truncated after it was opened, by reporting a length that exceeds its content.
    /// </summary>
    private sealed class TruncatedStream(byte[] content, long lengthAtOpen)
        : MemoryStream(content)
    {
        public override long Length => lengthAtOpen;
    }
}
