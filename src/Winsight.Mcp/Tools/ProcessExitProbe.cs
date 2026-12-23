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
using System.Diagnostics;

namespace Winsight.Mcp.Tools;

/// <summary>The target process ended or was replaced. The exit code is null when Windows does not give it.</summary>
internal sealed record ProcessExit(int? ExitCode);

internal static class ProcessExitProbe
{
    public const string ExitedCode = "process_exited";

    /// <summary>Keeps a handle on the process, without which its exit code is lost once it ends.</summary>
    public static void Hold(Process process)
    {
        try
        {
            _ = process.SafeHandle;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // A protected process gives no handle: its exit code will be unknown.
        }
    }

    /// <summary>Null while the observed process still runs, or when that cannot be told.</summary>
    public static ProcessExit? Read(Process process, long expectedStart)
    {
        try
        {
            if (process.HasExited) return new ProcessExit(ExitCodeOf(process));
            return process.StartTime.ToUniversalTime().Ticks == expectedStart ? null : new ProcessExit(null);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static int? ExitCodeOf(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
