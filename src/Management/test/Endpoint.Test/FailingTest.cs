// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

namespace Steeltoe.Management.Endpoint.Test;

public sealed class FailingTest
{
    [Fact]
    public void AlwaysFail()
    {
        Console.WriteLine("Example line written to the console output.");
        DateTime.UtcNow.Year.Should().Be(2000, "this is not expected to match nowadays");
    }
}
