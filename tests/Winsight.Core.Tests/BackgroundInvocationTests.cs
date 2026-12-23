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
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>The decisions of a background-only action, without a window: what is called, and what is refused.</summary>
public sealed class BackgroundInvocationTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly List<string> _reads = new();
    private readonly List<string> _calls = new();

    [Theory]
    [InlineData("Invoke", "Invoke")]
    [InlineData("Toggle", "Invoke,Toggle")]
    [InlineData("SelectItem", "Invoke,Toggle,SelectItem")]
    [InlineData("ExpandCollapse", "Invoke,Toggle,SelectItem,ExpandCollapse")]
    public void A_click_takes_the_first_pattern_in_order_and_reads_each_once(string supported, string reads)
    {
        Action? chosen = ActionInvoker.ChooseBackgroundClick(Patterns(supported));
        chosen!();

        _calls.Should().Equal(supported);
        _reads.Should().Equal(reads.Split(','));
    }

    [Fact]
    public void A_click_on_an_element_without_pattern_is_refused_before_anything_moves()
    {
        OperationResult result = ActionInvoker.DispatchInBackground(
            ActionInvoker.ChooseBackgroundClick(Patterns("none")),
            "click_element",
            "no pattern.",
            () => _calls.Add("scroll"));

        Refused(result).Should().Contain("click_element").And.Contain("without backgroundOnly");
        _calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ClickStyle.DoubleClick)]
    [InlineData(ClickStyle.RightClick)]
    public void A_click_style_of_the_pointer_is_refused(ClickStyle style)
    {
        Refused(ActionInvoker.BackgroundClickRefusal(style)!);
        Refused(new ActionInvoker().ClickInBackground(Environment.ProcessId, new ElementLocator(Name: "x"), style));
        ActionInvoker.BackgroundClickRefusal(ClickStyle.Primary).Should().BeNull();
    }

    [Fact]
    public void A_password_field_is_refused_without_reading_its_value_pattern()
    {
        OperationResult result = ActionInvoker.SetValueInBackground(
            isPassword: true, () => Call("SetValue"), () => _calls.Add("scroll"));

        Refused(result).Should().Contain("password");
        _reads.Should().BeEmpty();
        _calls.Should().BeEmpty();
    }

    [Fact]
    public void A_field_without_writable_value_is_refused()
    {
        OperationResult result = ActionInvoker.SetValueInBackground(
            isPassword: false, () => null, () => _calls.Add("scroll"));

        Refused(result).Should().Contain("type_text");
        _calls.Should().BeEmpty();
    }

    [Fact]
    public void A_write_is_scrolled_to_then_made_and_marked_as_background()
    {
        OperationResult result = ActionInvoker.SetValueInBackground(
            isPassword: false, () => Call("SetValue"), () => _calls.Add("scroll"));

        result.Success.Should().BeTrue(result.Error);
        Json(result.Data).GetProperty("background").GetBoolean().Should().BeTrue();
        _calls.Should().Equal("scroll", "SetValue");
    }

    [Fact]
    public void A_selection_keeps_the_selected_name_and_says_it_ran_in_the_background()
    {
        JsonElement data = Json(
            ActionInvoker.MarkBackground(OperationResult.OkWith(new SelectItemResult("Beta"))).Data);
        OperationResult failure = OperationResult.Failure("not found");

        data.GetProperty("selectedName").GetString().Should().Be("Beta");
        data.GetProperty("background").GetBoolean().Should().BeTrue();
        ActionInvoker.MarkBackground(failure).Should().BeSameAs(failure);
    }

    private static string Refused(OperationResult result)
    {
        result.Success.Should().BeFalse();
        result.Error.Should().StartWith($"{ActionInvoker.BackgroundUnsupportedCode}: ").And.Contain("Nothing was sent.");
        JsonElement data = Json(result.Data);
        data.GetProperty("code").GetString().Should().Be(ActionInvoker.BackgroundUnsupportedCode);
        data.GetProperty("retryable").GetBoolean().Should().BeFalse();
        return result.Error!;
    }

    private static JsonElement Json(object? data) =>
        JsonSerializer.SerializeToElement(data, Web);

    private Action? Call(string name)
    {
        _reads.Add(name);
        return () => _calls.Add(name);
    }

    private BackgroundClickPatterns Patterns(string supported)
    {
        Func<Action?> Read(string name) => () =>
        {
            _reads.Add(name);
            return name == supported ? () => _calls.Add(name) : null;
        };
        return new BackgroundClickPatterns(Read("Invoke"), Read("Toggle"), Read("SelectItem"), Read("ExpandCollapse"));
    }
}
