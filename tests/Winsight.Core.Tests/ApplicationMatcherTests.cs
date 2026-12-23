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
using Winsight.Core.Modules.Lifecycle;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class ApplicationMatcherTests
{
    private const string CalculatorId = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";

    private static readonly InstalledApplication Calculator =
        new("Calculatrice", CalculatorId, PackageFamily: "Microsoft.WindowsCalculator_8wekyb3d8bbwe");

    private static readonly InstalledApplication Editor =
        new("Editor", "{guid}\\Editor\\editor.exe", @"C:\Program Files\Editor\editor.exe");

    private static ApplicationResolution Resolve(string request, params InstalledApplication[] applications) =>
        ApplicationMatcher.Resolve(applications, request, _ => true);

    private static JsonElement Data(ApplicationResolution resolution)
    {
        resolution.Match.Should().BeNull();
        resolution.Failure!.Success.Should().BeFalse();
        return JsonSerializer.SerializeToElement(resolution.Failure.Data);
    }

    [Theory]
    [InlineData("calculatrice")]
    [InlineData("microsoft.windowscalculator_8wekyb3d8bbwe!app")]
    public void A_name_or_an_app_id_picks_the_entry_whatever_the_case(string request) =>
        Resolve(request, Editor, Calculator).Match.Should().Be(Calculator);

    [Theory]
    [InlineData("editor.exe")]
    [InlineData("EDITOR")]
    public void The_executable_name_picks_the_entry_with_or_without_extension(string request) =>
        Resolve(request, Calculator, Editor with { Name = "Text tool" }).Match!.AppId.Should().Be(Editor.AppId);

    [Fact]
    public void An_exact_app_id_wins_over_a_display_name()
    {
        InstalledApplication namedLikeAnId = Editor with { Name = CalculatorId, AppId = "other" };

        Resolve(CalculatorId, namedLikeAnId, Calculator).Match.Should().Be(Calculator);
    }

    [Fact]
    public void Two_entries_that_start_the_same_program_are_one_application() =>
        Resolve("Editor", Editor, Editor with { AppId = "second" }).Match.Should().Be(Editor);

    [Fact]
    public void Two_different_programs_under_one_name_are_ambiguous()
    {
        InstalledApplication other = Editor with { AppId = "second", TargetPath = @"C:\other\editor.exe" };

        JsonElement data = Data(Resolve("Editor", Editor, other));

        data.GetProperty("code").GetString().Should().Be("app_ambiguous");
        data.GetProperty("installedCount").GetInt32().Should().Be(2);
        data.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("appId").GetString())
            .Should().Equal(Editor.AppId, "second");
    }

    [Fact]
    public void A_partial_name_starts_nothing_and_lists_candidates()
    {
        ApplicationResolution resolution = Resolve("calcul", Editor, Calculator);

        JsonElement data = Data(resolution);
        data.GetProperty("code").GetString().Should().Be("app_not_found");
        data.GetProperty("candidates").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("name").GetString().Should().Be("Calculatrice");
        resolution.Failure!.Error.Should().Contain("appId");
    }

    [Fact]
    public void Candidates_are_capped_and_refused_entries_are_left_out()
    {
        InstalledApplication[] many = Enumerable.Range(0, 30)
            .Select(i => new InstalledApplication($"Tool {i}", $"id{i}", $@"C:\tools\t{i}.exe"))
            .ToArray();

        JsonElement data = Data(ApplicationMatcher.Resolve(many, "Tool", a => a.AppId != "id0"));

        JsonElement[] candidates = data.GetProperty("candidates").EnumerateArray().ToArray();
        candidates.Should().HaveCount(ApplicationMatcher.MaxCandidates);
        candidates[0].GetProperty("appId").GetString().Should().Be("id1");
        data.GetProperty("installedCount").GetInt32().Should().Be(30);
    }

    [Theory]
    [InlineData(@"C:\docs\help.chm")]
    [InlineData(@"C:\windows\system32\services.msc")]
    [InlineData("https://example.test/setup.exe")]
    public void Only_a_local_program_is_an_executable(string target) =>
        new InstalledApplication("x", "x", target).Executable.Should().BeNull();
}
