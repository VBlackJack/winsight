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

namespace Winsight.Core.Modules.Diagnostics;

/// <summary>
/// What a UI Automation read raises when the element or its window changed
/// under it, or when the provider refuses it. FlaUI turns most COMExceptions
/// into its own types, so catching COMException alone misses them.
/// </summary>
public static class UiaFailures
{
    // UIA_E_TIMEOUT. FlaUI turns it into a TimeoutException, of the same value, for some calls only.
    private const int UiaTimeout = unchecked((int)0x80131505);

    public static bool IsTransient(Exception exception) => exception is
        FlaUIException or COMException or TimeoutException or Win32Exception or UnauthorizedAccessException;

    /// <summary>The provider did not answer within the limit of UI Automation.</summary>
    public static bool IsTimeout(Exception exception) =>
        exception is TimeoutException or COMException { HResult: UiaTimeout };
}
