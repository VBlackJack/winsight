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
using Winsight.Core.Modules.Lifecycle;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class ApplicationProgramMatchTests
{
    private const string DocumentArguments = @"C:\apps\lua\celua.txt";

    private static readonly InstalledApplication Documentation =
        new("Lua documentation", "lua-doc", @"C:\Windows\notepad.exe", DocumentArguments);

    private static readonly InstalledApplication Notepad =
        new("Bloc-notes", "Vendor.Notepad_abc!App", PackageFamily: "Vendor.Notepad_abc");

    private static readonly InstalledApplication Other =
        new("Store App", "Vendor.App_abc!App", PackageFamily: "Vendor.App_abc");

    private readonly List<string> _reads = [];

    private ApplicationResolution Resolve(string request, params InstalledApplication[] applications) =>
        ApplicationMatcher.Resolve(applications, request, _ => true, application =>
        {
            _reads.Add(application.AppId);
            return application.AppId == Notepad.AppId ? "Notepad.exe" : null;
        });

    private static JsonElement Data(ApplicationResolution resolution)
    {
        resolution.Match.Should().BeNull();
        return JsonSerializer.SerializeToElement(resolution.Failure!.Data);
    }

    private static JsonElement[] Candidates(ApplicationResolution resolution) =>
        [.. Data(resolution).GetProperty("candidates").EnumerateArray()];

    [Theory]
    [InlineData("notepad")]
    [InlineData("NOTEPAD.EXE")]
    public void The_program_is_picked_rather_than_a_shortcut_that_opens_a_document(string request) =>
        Resolve(request, Documentation, Other, Notepad).Match.Should().Be(Notepad);

    [Theory]
    [InlineData("notepad")]
    [InlineData("Notepad.exe")]
    public void A_program_reached_only_with_arguments_is_offered_and_not_started(string request)
    {
        ApplicationResolution resolution = Resolve(request, Other, Documentation);

        Data(resolution).GetProperty("code").GetString().Should().Be("app_not_found");
        JsonElement candidate = Candidates(resolution).Should().ContainSingle().Which;
        candidate.GetProperty("appId").GetString().Should().Be("lua-doc");
        candidate.GetProperty("arguments").GetString().Should().Be(DocumentArguments);
    }

    [Theory]
    [InlineData("lua-doc")]
    [InlineData("lua documentation")]
    public void A_shortcut_is_still_picked_by_its_id_or_its_name(string request)
    {
        Resolve(request, Documentation, Notepad).Match.Should().Be(Documentation);
        _reads.Should().BeEmpty();
    }

    [Fact]
    public void A_shortcut_with_arguments_stays_a_candidate_within_the_limit()
    {
        InstalledApplication[] many =
        [
            .. Enumerable.Range(0, ApplicationMatcher.MaxCandidates)
                .Select(i => new InstalledApplication($"Notepad tool {i}", $"id{i}", $@"C:\tools\t{i}.exe")),
            Documentation,
        ];

        Candidates(Resolve("notepad", many))[0].GetProperty("appId").GetString().Should().Be("lua-doc");
    }

    [Fact]
    public void A_partial_executable_name_lists_classic_and_packaged_entries()
    {
        ApplicationResolution resolution = Resolve("otepa", Documentation, Other, Notepad);

        Candidates(resolution).Select(c => c.GetProperty("appId").GetString())
            .Should().Equal("lua-doc", Notepad.AppId);
        Candidates(resolution)[1].TryGetProperty("arguments", out _).Should().BeFalse();
    }

    [Fact]
    public void Each_manifest_is_read_once_for_a_miss()
    {
        Resolve("nothing", Documentation, Other, Notepad);

        _reads.Should().BeEquivalentTo([Other.AppId, Notepad.AppId]);
    }

    [Fact]
    public void Two_plain_entries_for_one_program_name_are_ambiguous()
    {
        InstalledApplication classic = new("Old", "old", @"C:\Windows\notepad.exe");

        Data(Resolve("notepad", classic, Notepad)).GetProperty("code").GetString().Should().Be("app_ambiguous");
    }

    [Fact]
    public void An_ambiguity_without_candidates_does_not_ask_for_the_same_call_again()
    {
        ApplicationResolution resolution = ApplicationMatcher.Resolve(
            [
                new("Release Notes", "notes-a", @"C:\apps\a.html"),
                new("Release Notes", "notes-b", @"C:\apps\b.html"),
            ],
            "Release Notes",
            _ => false);

        Data(resolution).GetProperty("code").GetString().Should().Be("app_ambiguous");
        Candidates(resolution).Should().BeEmpty();
        resolution.Failure!.Error.Should().NotContain("data.candidates")
            .And.NotContain("display name").And.Contain("do not retry");
    }

    [Fact]
    public void A_miss_without_candidates_does_not_point_at_them()
    {
        ApplicationResolution resolution = Resolve("nothing", Documentation);

        Candidates(resolution).Should().BeEmpty();
        resolution.Failure!.Error.Should().NotContain("data.candidates")
            .And.Contain("Start menu").And.Contain("path");
    }
}
