// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

namespace Steeltoe.Management.GitProperties.Build.Test;

public sealed class TemporaryCoverageOriginPrefixBranchTest : GitPropertiesTestBase
{
    [Fact]
    public async Task Test()
    {
        string branch = await BuildDetachedWithBranchVariableAsync("origin/feature/from-ci");
        branch.Should().Be("feature/from-ci");
    }

    private async Task<string> BuildDetachedWithBranchVariableAsync(string value)
    {
        GitRepository repository = await Workspace.CreateGitRepositoryAsync("repo", 1);
        string commitId = await repository.GetCommitIdAsync();
        await repository.RunGitAsync("checkout", "--quiet", commitId);

        await repository.TestApp.BuildAsync(0, new Dictionary<string, string>
        {
            ["GITHUB_HEAD_REF"] = value
        });

        Dictionary<string, string> properties = await repository.TestApp.ReadDebugPropertiesAsync();
        return properties["git.branch"];
    }
}
