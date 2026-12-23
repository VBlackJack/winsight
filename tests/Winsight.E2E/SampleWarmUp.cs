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

using System.Diagnostics;

namespace Winsight.E2E;

/// <summary>
/// On a fresh runner the first application once took more than the 10 s limit of the first test,
/// so one start with a longer limit is paid before the first scenario.
/// </summary>
public sealed class SampleWarmUp
{
    private const int ReadyTimeoutMs = 60_000;

    public SampleWarmUp()
    {
        try
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            using (WpfLabSession.Start(ReadyTimeoutMs, []))
            {
                Console.Error.WriteLine($"Warm-up: the WPF lab was ready after {elapsed.ElapsedMilliseconds} ms.");
            }
        }
        catch (Exception ex)
        {
            // The warm-up never fails the run: the scenarios judge.
            Console.Error.WriteLine($"Warm-up failed: {ex.Message}");
        }
    }
}
