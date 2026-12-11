// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using Steeltoe.Common.Certificates;
using Steeltoe.Security.Authorization.Certificate.Test;

[assembly: AssemblyFixture(typeof(GeneratedCertificatesFixture))]

namespace Steeltoe.Security.Authorization.Certificate.Test;

/// <summary>
/// Deletes the certificates that earlier test runs generated on disk, so that every run starts from the same state: the first test that needs the CA and
/// intermediate certificates creates them, and the other tests load them. Without this, which of the two code paths runs depends on whether the tests have
/// been run on this machine before.
/// </summary>
internal sealed class GeneratedCertificatesFixture : IAsyncLifetime
{
    public ValueTask InitializeAsync()
    {
        // Shared by all projects in the parent directory: the CA and intermediate certificates.
        DeleteDirectory(Directory.GetParent(LocalCertificateWriter.SystemCertPath)!.FullName);

        // Specific to this project: the instance certificate.
        DeleteDirectory(Path.Combine(LocalCertificateWriter.AppBasePath, LocalCertificateWriter.CertificateDirectoryName));

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
    }
}
