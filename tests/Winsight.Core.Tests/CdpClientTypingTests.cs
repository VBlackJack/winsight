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
using FluentAssertions;
using Winsight.Core.Modules.Cdp;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>The client against a scripted endpoint on the loopback: what is sent, and in which order.</summary>
public sealed class CdpClientTypingTests
{
    // U+1F600, outside the basic plane.
    private const string Emoji = "\ud83d\ude00";

    [Fact]
    public async Task A_surrogate_pair_is_inserted_between_the_key_events_around_it()
    {
        await using FakeCdpEndpoint endpoint = FakeCdpEndpoint.Start();
        int sent;
        await using (CdpClient client = await endpoint.ConnectAsync())
        {
            sent = await client.TypeTextAsync("a" + Emoji + "b", "#field", TestContext.Current.CancellationToken);
        }

        sent.Should().Be(5);
        (await endpoint.ReceivedAsync()).Should().Equal(
            "Runtime.evaluate",
            "Input.dispatchKeyEvent keyDown a",
            "Input.dispatchKeyEvent keyUp ",
            "Input.insertText " + Emoji,
            "Input.dispatchKeyEvent keyDown b",
            "Input.dispatchKeyEvent keyUp ");
    }

    [Fact]
    public async Task A_refused_text_touches_nothing_not_even_the_focus()
    {
        await using FakeCdpEndpoint endpoint = FakeCdpEndpoint.Start();
        await using (CdpClient client = await endpoint.ConnectAsync())
        {
            Func<Task> act = () => client.TypeTextAsync("ab\ud83d", "#field", TestContext.Current.CancellationToken);

            await act.Should().ThrowAsync<ArgumentException>();
        }

        (await endpoint.ReceivedAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_cancellation_releases_the_key_in_flight_and_sends_nothing_more()
    {
        using CancellationTokenSource caller = new();
        int keyDowns = 0;
        await using FakeCdpEndpoint endpoint = FakeCdpEndpoint.Start(command =>
        {
            // Cancelled before the reply to the second key press: that key is down.
            if (command.Contains("keyDown", StringComparison.Ordinal) && ++keyDowns == 2)
            {
                caller.Cancel();
            }
        });
        await using (CdpClient client = await endpoint.ConnectAsync())
        {
            Func<Task> act = () => client.TypeTextAsync("ab" + Emoji + "cd", cancellationToken: caller.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        (await endpoint.ReceivedAsync()).Should().Equal(
            "Input.dispatchKeyEvent keyDown a",
            "Input.dispatchKeyEvent keyUp ",
            "Input.dispatchKeyEvent keyDown b",
            "Input.dispatchKeyEvent keyUp ");
    }

    [Fact]
    public async Task A_cancellation_does_not_wait_for_a_page_that_stopped_answering()
    {
        // A page that opens a dialog on Enter answers the key press only once it is closed.
        using CancellationTokenSource caller = new();
        await using FakeCdpEndpoint endpoint = FakeCdpEndpoint.Start(_ => caller.Cancel(), replies: static _ => false);
        await using CdpClient client = await endpoint.ConnectAsync();
        Stopwatch elapsed = Stopwatch.StartNew();

        Func<Task> act = () => client.TypeTextAsync("\n", cancellationToken: caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        elapsed.ElapsedMilliseconds.Should().BeLessThan(CdpDefaults.FallbackCommandTimeoutMs / 2);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\t")]
    public async Task A_lone_enter_or_tab_is_typed(string text)
    {
        await using FakeCdpEndpoint endpoint = FakeCdpEndpoint.Start();
        await using CdpClient client = await endpoint.ConnectAsync();

        int sent = await client.TypeTextAsync(text, cancellationToken: TestContext.Current.CancellationToken);

        sent.Should().Be(2);
    }
}
