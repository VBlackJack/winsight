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
using System.Text.RegularExpressions;
using FlaUI.Core.Exceptions;

namespace Winsight.Core.Modules.Diagnostics;

/// <summary>A stable failure code and what raised it (exception type and HRESULT, never a stack).</summary>
public sealed record ClassifiedFailure(string Code, string Cause);

/// <summary>
/// Turns an exception into a code an agent can branch on: exception messages
/// are localized or empty often enough that the text alone cannot be matched.
/// </summary>
public static partial class FailureClassifier
{
    public const string ElementGoneCode = "element_gone";
    public const string ElementDisabledCode = "element_disabled";
    public const string NoClickablePointCode = "no_clickable_point";
    public const string TimeoutCode = "timeout";
    public const string AccessDeniedCode = "access_denied";
    public const string InvalidArgumentsCode = "invalid_arguments";
    public const string UnexpectedErrorCode = "unexpected_error";

    private const int UiaElementNotEnabled = unchecked((int)0x80040200);
    private const int UiaElementNotAvailable = unchecked((int)0x80040201);
    private const int UiaNoClickablePoint = unchecked((int)0x80040202);
    private const int AccessDeniedHResult = unchecked((int)0x80070005);
    private const int Win32AccessDenied = 5;

    public static ClassifiedFailure Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return new ClassifiedFailure(
            CodeFor(exception),
            string.Create(
                CultureInfo.InvariantCulture, $"{exception.GetType().Name} (HRESULT 0x{exception.HResult:X8})"));
    }

    /// <summary>The exception message, or a sentence naming code and cause when it says nothing.</summary>
    public static string Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (!string.IsNullOrWhiteSpace(exception.Message))
        {
            return exception.Message;
        }

        ClassifiedFailure failure = Classify(exception);
        return $"The operation failed with {failure.Code}, raised by {failure.Cause}, without a message.";
    }

    private static string CodeFor(Exception exception)
    {
        // A refusal raised by Winsight itself already names its code.
        Match prefix = CodePrefix().Match(exception.Message);
        if (prefix.Success)
        {
            return prefix.Groups[1].Value;
        }

        return exception switch
        {
            ElementNotAvailableException or COMException { HResult: UiaElementNotAvailable } => ElementGoneCode,
            ElementNotEnabledException or COMException { HResult: UiaElementNotEnabled } => ElementDisabledCode,
            NoClickablePointException or COMException { HResult: UiaNoClickablePoint } => NoClickablePointCode,
            _ when UiaFailures.IsTimeout(exception) => TimeoutCode,
            UnauthorizedAccessException or { HResult: AccessDeniedHResult }
                or Win32Exception { NativeErrorCode: Win32AccessDenied } => AccessDeniedCode,
            ArgumentException => InvalidArgumentsCode,
            _ => UnexpectedErrorCode,
        };
    }

    // At least one underscore, so that a sentence starting with "Warning:" is not read as a code.
    [GeneratedRegex("^([a-z][a-z0-9]*(?:_[a-z0-9]+)+):")]
    private static partial Regex CodePrefix();
}
