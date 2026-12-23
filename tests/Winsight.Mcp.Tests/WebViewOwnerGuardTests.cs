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

using FluentAssertions;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A WebView2 window belongs to the application that shows it.</summary>
public sealed class WebViewOwnerGuardTests : IDisposable
{
    private const string Denied = ToolAccessPolicy.DeniedProcessNamesVariable;
    private const int ViewPid = 999_999_880;
    private const int OwnerPid = 999_999_870;

    private readonly GuardrailScope _scope = new GuardrailScope();
    private readonly GuardSeams _seams = new();
    private int _lookups;

    public WebViewOwnerGuardTests()
    {
        _scope.Set(Denied, null).Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == ViewPid ? "msedgewebview2" : "clientapp");
        ToolAccessPolicy.IsOwnHost = _ => false;
        Owner(new WebViewOwner(true, OwnerPid));
    }

    public void Dispose()
    {
        _seams.Dispose();
        _scope.Dispose();
    }

    [Fact]
    public void A_denied_owner_denies_the_window_and_the_drop_on_it()
    {
        _scope.Set(Denied, "clientapp");

        ToolAccessPolicy.TryAuthorizeProcess(ViewPid, out string error).Should().BeFalse();

        error.Should().StartWith("policy_denied:");
        ToolAccessPolicy.DropRecipientRefusal(ViewPid).Should().StartWith("policy_denied:");
    }

    [Fact]
    public void An_allow_list_needs_the_owner_too()
    {
        // The id lists look up a real process, so the view is this one.
        int view = Environment.ProcessId;
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == view ? "msedgewebview2" : "clientapp");
        _scope.Set(Denied, null).Set(ToolAccessPolicy.AllowedProcessIdsVariable, $"{view}");

        ToolAccessPolicy.TryAuthorizeProcess(view, out string error).Should().BeFalse();
        error.Should().StartWith("policy_denied:");

        Owner(new WebViewOwner(true, view));
        ToolAccessPolicy.TryAuthorizeProcess(view, out _).Should().BeTrue();
    }

    [Fact]
    public void A_window_of_the_hosting_client_takes_no_input()
    {
        ToolAccessPolicy.IsOwnHost = id => id == OwnerPid;

        ToolAccessPolicy.TryAuthorizeProcess(ViewPid, out _).Should().BeTrue();
        ToolAccessPolicy.TryAuthorizeInput(ViewPid, out string error).Should().BeFalse();

        error.Should().StartWith("own_host_protected:");
        ToolAccessPolicy.DropRecipientRefusal(ViewPid).Should().StartWith("own_host_protected:");
    }

    [Fact]
    public void An_unreadable_owner_is_refused_only_while_a_deny_list_is_set()
    {
        Owner(new WebViewOwner(false, null));

        ToolAccessPolicy.TryAuthorizeInput(ViewPid, out _).Should().BeTrue();
        _scope.Set(Denied, "other");
        ToolAccessPolicy.TryAuthorizeProcess(ViewPid, out string error).Should().BeFalse();

        error.Should().StartWith("policy_denied:");
    }

    [Fact]
    public void Without_a_running_owner_the_answer_is_unchanged()
    {
        _scope.Set(Denied, "clientapp");
        Owner(new WebViewOwner(true, null));

        ToolAccessPolicy.TryAuthorizeInput(ViewPid, out _).Should().BeTrue();
    }

    [Fact]
    public void Other_processes_pay_no_lookup()
    {
        _scope.Set(Denied, "other");

        ToolAccessPolicy.TryAuthorizeInput(OwnerPid, out _).Should().BeTrue();

        _lookups.Should().Be(0);
    }

    private void Owner(WebViewOwner owner) => ToolAccessPolicy.ReadWebViewOwner = _ =>
    {
        _lookups++;
        return owner;
    };
}
