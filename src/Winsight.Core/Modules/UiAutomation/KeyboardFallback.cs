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

using Winsight.Core.Modules.UserActivity;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// The keyboard half of typing into an element: the keys go to whatever owns
/// the keyboard, so the element's window must be in front before and while they
/// are sent.
/// </summary>
internal static class KeyboardFallback
{
    /// <summary>Longest wait for the focused element's window to reach the foreground.</summary>
    public const int ForegroundWaitMs = 500;

    public const int ForegroundPollMs = 25;

    /// <summary>Poll until <paramref name="targeted"/> holds, for at most <see cref="ForegroundWaitMs"/>.</summary>
    public static bool WaitForTarget(Func<bool> targeted, Action<int> wait)
    {
        for (int waited = 0; !targeted(); waited += ForegroundPollMs)
        {
            if (waited >= ForegroundWaitMs)
            {
                return false;
            }
            wait(ForegroundPollMs);
        }
        return true;
    }

    /// <summary>
    /// Send the characters one by one while <paramref name="targeted"/> holds and
    /// the person has not stopped Winsight. Returns how many were sent.
    /// </summary>
    public static int Send(string text, Func<bool> targeted, Action<char> send)
    {
        int sent = 0;
        while (sent < text.Length && !StopSignal.Current.Read().Stopped && targeted())
        {
            send(text[sent]);
            sent++;
        }
        return sent;
    }
}
