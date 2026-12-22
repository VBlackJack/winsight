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
using System.IO.Pipes;
using System.Runtime.InteropServices;
using FluentAssertions;
using Microsoft.Win32.SafeHandles;
using Winsight.Core.Modules.Lifecycle;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>
/// The handle flags on handles of our own, never on those of the test host.
/// Nothing is started: the start itself is the delegate.
/// </summary>
public sealed class ProtocolSafeStartTests
{
    private const uint HandleFlagInherit = 0x00000001;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_pipe_is_not_inheritable_during_the_start_and_gets_its_flag_back(bool inheritable)
    {
        using AnonymousPipeServerStream pipe = new(PipeDirection.Out);
        IntPtr handle = Prepare(pipe, inheritable);
        uint before = Flags(handle);
        ProcessStartInfo startInfo = new("unused.exe");

        // Twice the same handle, as when standard output and error share one.
        uint during = ProtocolSafeStart.Start(startInfo, [handle, handle], _ => Flags(handle));

        (during & HandleFlagInherit).Should().Be(0u);
        Flags(handle).Should().Be(before);
        startInfo.CreateNoWindow.Should().BeTrue();
    }

    [Fact]
    public void A_failed_start_gives_the_flag_back()
    {
        using AnonymousPipeServerStream pipe = new(PipeDirection.Out);
        IntPtr handle = Prepare(pipe, inheritable: true);

        Action act = () => ProtocolSafeStart.Start<int>(
            new ProcessStartInfo("unused.exe"), [handle], _ => throw new Win32Exception(2));

        act.Should().Throw<Win32Exception>();
        (Flags(handle) & HandleFlagInherit).Should().Be(HandleFlagInherit);
    }

    [Fact]
    public void Without_a_pipe_or_a_file_the_start_is_left_as_it_was()
    {
        using SafeFileHandle device = File.OpenHandle("NUL");
        ProcessStartInfo startInfo = new("unused.exe");

        ProtocolSafeStart.Start(
            startInfo, [IntPtr.Zero, new IntPtr(-1), device.DangerousGetHandle()], _ => 0);

        startInfo.CreateNoWindow.Should().BeFalse();
    }

    private static IntPtr Prepare(AnonymousPipeServerStream pipe, bool inheritable)
    {
        IntPtr handle = pipe.SafePipeHandle.DangerousGetHandle();
        SetHandleInformation(handle, HandleFlagInherit, inheritable ? HandleFlagInherit : 0).Should().BeTrue();
        return handle;
    }

    private static uint Flags(IntPtr handle)
    {
        GetHandleInformation(handle, out uint flags).Should().BeTrue();
        return flags;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetHandleInformation(IntPtr handle, out uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
}
