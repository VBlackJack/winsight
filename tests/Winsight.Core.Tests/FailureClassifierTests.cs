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
using System.Globalization;
using System.Runtime.InteropServices;
using FlaUI.Core.Exceptions;
using FluentAssertions;
using Winsight.Core.Modules.Diagnostics;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class FailureClassifierTests
{
    public static TheoryData<Exception, string> Cases()
    {
#pragma warning disable CA2201 // Simulates runtime-originated COM failures.
        return new TheoryData<Exception, string>
        {
            { new TimeoutException("desktop_busy: another instance is using this desktop."), "desktop_busy" },
            { new InvalidOperationException("foreground_changed: the window moved."), "foreground_changed" },
            { new COMException("gone", unchecked((int)0x80040201)), "element_gone" },
            { new COMException("disabled", unchecked((int)0x80040200)), "element_disabled" },
            { new COMException("nowhere", unchecked((int)0x80040202)), "no_clickable_point" },
            { new ElementNotAvailableException(), "element_gone" },
            { new ElementNotEnabledException(), "element_disabled" },
            { new NoClickablePointException(), "no_clickable_point" },
            { new TimeoutException("too slow"), "timeout" },
            { new COMException("no answer", unchecked((int)0x80131505)), "timeout" },
            { new TargetNotRespondingException(0x2a, 7, "it cannot be read"), "target_not_responding" },
            { new UnauthorizedAccessException("no"), "access_denied" },
            { new COMException("denied", unchecked((int)0x80070005)), "access_denied" },
            { new Win32Exception(5), "access_denied" },
            { new Win32Exception(87), "unexpected_error" },
            { new ArgumentOutOfRangeException("x"), "invalid_arguments" },
            { new InvalidOperationException("Warning: nothing special"), "unexpected_error" },
        };
#pragma warning restore CA2201
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Gives_a_stable_code_and_a_cause(Exception exception, string code)
    {
        ClassifiedFailure failure = FailureClassifier.Classify(exception);

        failure.Code.Should().Be(code);
        failure.Cause.Should().Contain(exception.GetType().Name).And.Contain("0x" + exception.HResult.ToString("X8", CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_message_is_replaced_by_a_sentence_naming_code_and_cause(string message)
    {
        TimeoutException exception = new(message);

        string text = FailureClassifier.Describe(exception);

        text.Should().Contain("timeout").And.Contain(nameof(TimeoutException));
    }

    [Fact]
    public void A_message_is_kept_as_it_is()
    {
        FailureClassifier.Describe(new InvalidOperationException("boom")).Should().Be("boom");
    }
}
