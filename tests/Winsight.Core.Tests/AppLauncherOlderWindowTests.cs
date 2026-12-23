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

/// <summary>A window of someone else is never taken for the launched one.</summary>
public sealed class AppLauncherOlderWindowTests
{
    private const string Family = "Vendor.Suite_abc";
    private const string AppId = Family + "!Wanted";
    private const string SiblingAppId = Family + "!Other";
    private const string CoreWindowClass = "Windows.UI.Core.CoreWindow";
    private const int OldPid = 901;
    private const int TimeoutMs = 600;

    private static readonly InstalledApplication Packaged = new("Wanted", AppId, PackageFamily: Family);

    private static ApplicationDesktop With(string? appId, bool exited = false, string className = "Window")
    {
        ApplicationDesktop desktop = new() { Exited = exited };
        desktop.Add(ApplicationDesktop.Window(OldPid, 1, className: className, title: "Old"));
        desktop.Families[OldPid] = Family;
        if (appId is not null)
        {
            desktop.AppIds[OldPid] = appId;
        }
        return desktop;
    }

    private static OperationResult Activate(ApplicationDesktop desktop, string? title = null) =>
        new AppLauncher(desktop).Activate(Packaged, waitForWindowTitle: title, timeoutMs: TimeoutMs);

    private static JsonElement Data(OperationResult result) => JsonSerializer.SerializeToElement(result.Data);

    [Theory]
    [InlineData(null)]
    [InlineData("Old")]
    public void A_live_process_never_gets_a_window_that_was_already_open(string? title)
    {
        ApplicationDesktop desktop = With(AppId.ToUpperInvariant());

        OperationResult result = Activate(desktop, title);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("window_timeout");
        JsonElement candidate = Data(result).GetProperty("candidates").EnumerateArray().Should().ContainSingle()
            .Which;
        candidate.GetProperty("processId").GetInt32().Should().Be(OldPid);
        candidate.GetProperty("windowHandle").GetInt64().Should().Be(1);
        candidate.EnumerateObject().Should().HaveCount(2);
        result.Error.Should().Contain("open before the call");
    }

    [Theory]
    [InlineData(false, "window_timeout")]
    [InlineData(true, "exited_during_startup")]
    public void Another_application_of_the_package_is_never_the_launched_one(bool exited, string code)
    {
        ApplicationDesktop desktop = With(SiblingAppId, exited);

        OperationResult result = Activate(desktop);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be(code);
        Data(result).GetProperty("retryable").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void A_new_window_of_another_application_of_the_package_is_not_taken()
    {
        ApplicationDesktop desktop = new();
        desktop.Families[OldPid] = Family;
        desktop.AppIds[OldPid] = SiblingAppId;
        desktop.Sleeping = () =>
        {
            desktop.Sleeping = null;
            desktop.Add(ApplicationDesktop.Window(OldPid, 1));
        };

        Activate(desktop).Success.Should().BeFalse();
    }

    [Fact]
    public void A_core_window_that_was_already_open_is_not_taken()
    {
        ApplicationDesktop desktop = With(appId: null, className: CoreWindowClass);

        Activate(desktop).Success.Should().BeFalse();
    }
}
