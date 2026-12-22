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

namespace Winsight.Core.Modules.UserActivity;

/// <summary>
/// The one door for physical mouse and keyboard dispatch. It records the ticks
/// just before and just after each send, which is how a later lease recognises
/// the last input as Winsight's own. Only the send belongs inside: a wait put
/// there would widen the bracket over a person's input.
/// </summary>
internal static class SyntheticInput
{
    public static void Send(Action dispatch) =>
        Send(dispatch, UserActivityMonitor.TickNow, InputLedger.MarkDispatch);

    public static T Send<T>(Func<T> dispatch) =>
        Send(dispatch, UserActivityMonitor.TickNow, InputLedger.MarkDispatch);

    internal static void Send(Action dispatch, Func<uint> tickNow, Action<uint, uint> record) =>
        Send(
            () =>
            {
                dispatch();
                return true;
            },
            tickNow,
            record);

    internal static T Send<T>(Func<T> dispatch, Func<uint> tickNow, Action<uint, uint> record)
    {
        uint start = tickNow();
        try
        {
            return dispatch();
        }
        finally
        {
            record(start, tickNow());
        }
    }
}
