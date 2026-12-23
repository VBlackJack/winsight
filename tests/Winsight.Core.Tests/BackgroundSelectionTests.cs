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

using System.Runtime.InteropServices;
using System.Text.Json;
using FlaUI.Core.Exceptions;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>What a background-only selection refuses or reports, without a window.</summary>
public sealed class BackgroundSelectionTests
{
    private const string Failure = "Selection of the item \"Beta\" failed in ComboBox";

    private const int RpcServerUnavailable = unchecked((int)0x800706BA);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly List<string> _calls = new();

    [Fact]
    public void A_list_that_closes_by_a_click_is_refused_before_anything_is_called()
    {
        OperationResult result = ActionInvoker.SelectInBackground(
            closesByClick: true, Failure, () => _calls.Add("scroll"), Selected);

        Refused(result).Should().Contain("pointer click");
        _calls.Should().BeEmpty();
    }

    [Fact]
    public void A_missing_pattern_is_refused_as_unsupported_in_the_background()
    {
        OperationResult result = ActionInvoker.SelectInBackground(
            closesByClick: false,
            Failure,
            () => _calls.Add("scroll"),
            () => throw new PatternNotSupportedException());

        Refused(result).Should().Contain("select_item").And.Contain("without backgroundOnly");
    }

    [Fact]
    public void A_failed_pattern_call_is_reported_with_the_control_type_read_before_it()
    {
        Exception gone = Marshal.GetExceptionForHR(RpcServerUnavailable)!;
        OperationResult result = ActionInvoker.SelectInBackground(
            closesByClick: false,
            Failure,
            () => _calls.Add("scroll"),
            () => throw gone);

        result.Success.Should().BeFalse();
        result.Error.Should().Be($"{Failure} ({gone.Message}).");
    }

    [Fact]
    public void A_selection_is_scrolled_to_then_made_and_marked_as_background()
    {
        OperationResult result = ActionInvoker.SelectInBackground(
            closesByClick: false, Failure, () => _calls.Add("scroll"), Selected);

        result.Success.Should().BeTrue(result.Error);
        JsonSerializer.SerializeToElement(result.Data, Web).GetProperty("background").GetBoolean().Should().BeTrue();
        _calls.Should().Equal("scroll", "select");
    }

    private static string Refused(OperationResult result)
    {
        result.Success.Should().BeFalse();
        result.Error.Should().StartWith($"{ActionInvoker.BackgroundUnsupportedCode}: ").And.Contain("Nothing was sent.");
        JsonElement data = JsonSerializer.SerializeToElement(result.Data, Web);
        data.GetProperty("code").GetString().Should().Be(ActionInvoker.BackgroundUnsupportedCode);
        data.GetProperty("retryable").GetBoolean().Should().BeFalse();
        return result.Error!;
    }

    private OperationResult Selected()
    {
        _calls.Add("select");
        return OperationResult.OkWith(new SelectItemResult("Beta"));
    }
}
