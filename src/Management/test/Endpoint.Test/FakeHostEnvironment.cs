// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Steeltoe.Management.Endpoint.Test;

internal sealed class FakeHostEnvironment : IHostEnvironment
{
    public static FakeHostEnvironment Instance { get; } = new();

    public string EnvironmentName
    {
        get => Environments.Development;
        set => throw new NotSupportedException();
    }

    public string ApplicationName
    {
        get => "TestApp";
        set => throw new NotSupportedException();
    }

    public string ContentRootPath
    {
        get => AppContext.BaseDirectory;
        set => throw new NotSupportedException();
    }

    public IFileProvider ContentRootFileProvider
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    private FakeHostEnvironment()
    {
    }
}
