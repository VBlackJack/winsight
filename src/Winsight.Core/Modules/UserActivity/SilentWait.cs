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
/// A wait made with an injection window open and nothing sent. While it lasts,
/// every sample, background ones included, must not take the open window as proof
/// that a newer input is Winsight's.
/// </summary>
internal sealed class SilentWait
{
    public static readonly SilentWait Shared = new();

    private const long None = -1;
    private long _since = None;

    /// <summary>The last input tick before the wait in progress, or null outside one.</summary>
    public uint? Since => Interlocked.Read(ref _since) is var since && since == None ? null : (uint)since;

    public IDisposable Begin(uint inputTickBefore)
    {
        Interlocked.Exchange(ref _since, inputTickBefore);
        return new Scope(this);
    }

    private sealed class Scope(SilentWait wait) : IDisposable
    {
        public void Dispose() => Interlocked.Exchange(ref wait._since, None);
    }
}
