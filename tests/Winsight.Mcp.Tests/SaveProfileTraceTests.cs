// Copyright 2026 Julien Bombled
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>The trace names save_app_profile after its public method.</summary>
public sealed class SaveProfileTraceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Save_app_profile_is_traced_under_its_own_name()
    {
        using GuardrailScope scope = new();
        scope.Set(TraceRecorder.TraceDirectoryVariable, _directory);

        ProfileStep step = new(
            new ElementLocator(Name: "Save"), "activate",
            new SceneExpectation("exists", Locator: new ElementLocator(Name: "Save")));
        JsonElement saved = GuardrailScope.Parse(ApplicationProfileTool.Save(
            new ApplicationProfiles(Path.Combine(_directory, "profiles")), new SessionTarget(), "traced", [step],
            Environment.ProcessId));
        saved.GetProperty("success").GetBoolean().Should().BeTrue(saved.ToString());

        string trace = string.Concat(Directory.GetFiles(_directory, "*.jsonl").Select(File.ReadAllText));
        trace.Should().Contain("\"Save\"").And.NotContain("SaveSteps");
    }
}
