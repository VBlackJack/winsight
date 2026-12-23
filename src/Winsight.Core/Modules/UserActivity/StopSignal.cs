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

/// <summary>Whether the person stopped Winsight, and since when if that can be read.</summary>
public readonly record struct StopReading(bool Stopped, DateTime? SinceUtc);

/// <summary>
/// The person's stop switch: one flag file per user, shared by every Winsight
/// server. While it exists no action that changes the screen runs.
/// </summary>
public sealed class StopSignal
{
    private const string DirectoryName = "Winsight";
    private const string FileName = "stop";

    private static readonly AsyncLocal<StopSignal?> Replacement = new();

    private static readonly StopSignal PerUser = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DirectoryName, FileName));

    private readonly Func<string, FileAttributes> _readAttributes;

    public StopSignal(string path)
        : this(path, File.GetAttributes)
    {
    }

    internal StopSignal(string path, Func<string, FileAttributes> readAttributes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FilePath = path;
        _readAttributes = readAttributes;
    }

    /// <summary>The switch every action reads.</summary>
    public static StopSignal Current => Replacement.Value ?? PerUser;

    public string FilePath { get; }

    /// <summary>Replace <see cref="Current"/> for the calling test, and no other.</summary>
    internal static void Replace(StopSignal? signal) => Replacement.Value = signal;

    /// <summary>A missing file means running; a file that cannot be checked means stopped.</summary>
    public StopReading Read()
    {
        try
        {
            _ = _readAttributes(FilePath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new StopReading(false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or System.Security.SecurityException)
        {
            return new StopReading(true, null);
        }
        return new StopReading(true, SinceUtc());
    }

    /// <summary>Stop. A stop already in place keeps its time.</summary>
    public void Set()
    {
        if (File.Exists(FilePath))
        {
            return;
        }
        string? directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        using FileStream _ = File.Open(FilePath, FileMode.OpenOrCreate, FileAccess.Write);
    }

    /// <summary>Resume. Does nothing when not stopped.</summary>
    public void Clear()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (DirectoryNotFoundException)
        {
            // No directory, so no stop to clear.
        }
    }

    private DateTime? SinceUtc()
    {
        try
        {
            return File.GetLastWriteTimeUtc(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
