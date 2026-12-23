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

using System.Runtime.ExceptionServices;

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>Runs a shell call on its own single-threaded apartment, and stops waiting after a limit.</summary>
internal static class StaThread
{
    public static T Run<T>(Func<T> work, TimeSpan limit, string description)
    {
        T result = default!;
        ExceptionDispatchInfo? fault = null;
        Thread thread = new(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                // Rethrown on the caller's thread: an escaping exception would end the server.
                fault = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(limit))
        {
            throw new TimeoutException($"{description} did not answer within {limit.TotalSeconds:0} s.");
        }
        fault?.Throw();
        return result;
    }
}
