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

using System.ComponentModel;
using System.Runtime.InteropServices;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Identifiers;
using FlaUI.UIA3;
using FluentAssertions;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class UiaFailuresTests
{
    private const int ElementNotAvailableHResult = unchecked((int)0x80040201);

    private static Exception ComFailure() => Marshal.GetExceptionForHR(ElementNotAvailableHResult)!;

    public static TheoryData<Exception> Transient() => new()
    {
        new ElementNotAvailableException(),
        ComFailure(),
        new TimeoutException(),
        new Win32Exception(),
        new UnauthorizedAccessException(),
    };

    [Theory]
    [MemberData(nameof(Transient))]
    public void Uia_failures_are_recognized_whatever_type_the_library_raises(Exception exception)
    {
        UiaFailures.IsTransient(exception).Should().BeTrue();
    }

    [Fact]
    public void A_programming_error_is_not_swallowed()
    {
        UiaFailures.IsTransient(new InvalidOperationException()).Should().BeFalse();
    }

    [Fact]
    public void A_walk_that_drops_a_branch_is_incomplete_and_keeps_code_and_cause()
    {
        WalkHealth health = new();

        health.TryRead<int>(() => throw new ElementNotAvailableException(), out _).Should().BeFalse();

        health.Complete.Should().BeFalse();
        health.Failure!.Code.Should().Be(FailureClassifier.ElementGoneCode);
        health.Describe().Should().Contain("element_gone").And.Contain(nameof(ElementNotAvailableException));
    }

    [Fact]
    public void An_unreadable_password_flag_counts_as_a_password_field()
    {
        SafeUiaProperties.ReadIsPassword(() => throw ComFailure()).Should().BeTrue();
    }

    [Fact]
    public void A_provider_without_the_password_property_is_not_a_password_field()
    {
        using UIA3Automation automation = new();
        PropertyId property = automation.PropertyLibrary.Element.IsPassword;

        SafeUiaProperties.ReadIsPassword(
            () => throw new PropertyNotSupportedException(property)).Should().BeFalse();
    }

    [Fact]
    public void An_unreadable_focus_is_refused_with_focus_unknown()
    {
        Action read = () => FocusedElementReader.RequireFocus<object>(() => throw ComFailure());

        read.Should().Throw<InvalidOperationException>().WithMessage("focus_unknown: *COMException*");
    }

    [Fact]
    public void A_failed_focus_read_does_not_speak_of_input()
    {
        Action read = () => FocusedElementReader.RequireFocus<object>(() => throw ComFailure());

        read.Should().Throw<InvalidOperationException>().Which.Message.Should()
            .NotContain("input").And.NotContain("WebView2");
    }

    [Fact]
    public void An_unreadable_focus_stops_input_that_needs_the_WebView2_check()
    {
        Action read = () => FocusedElementReader.FocusBeforeInput(
            () => FocusedElementReader.RequireFocus<object>(() => throw ComFailure()), allowWebView2Input: false);

        read.Should().Throw<InvalidOperationException>().WithMessage("focus_unknown:*No input was sent.");
    }

    [Fact]
    public void An_unreadable_focus_does_not_stop_input_that_skips_the_WebView2_check()
    {
        FocusedElementReader.FocusBeforeInput(
            () => FocusedElementReader.RequireFocus<object>(() => throw ComFailure()), allowWebView2Input: true)
            .Should().BeNull();
    }

    [Fact]
    public void No_reported_focus_stays_no_focus()
    {
        FocusedElementReader.RequireFocus<object>(() => null).Should().BeNull();
    }
}
