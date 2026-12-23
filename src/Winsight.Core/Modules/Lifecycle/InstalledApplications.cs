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

using Winsight.Core.Models;

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>
/// One entry of the shell application folder. A classic entry has a
/// <see cref="TargetPath"/> (a program, a document or an address); a packaged one
/// has a <see cref="PackageFamily"/> and no target.
/// </summary>
public sealed record InstalledApplication(
    string Name,
    string AppId,
    string? TargetPath = null,
    string? Arguments = null,
    string? PackageFamily = null)
{
    private const string ExecutableExtension = ".exe";

    /// <summary>The program this entry starts, or null when its target is not one.</summary>
    public string? Executable =>
        TargetPath is { } target &&
        target.EndsWith(ExecutableExtension, StringComparison.OrdinalIgnoreCase) &&
        Path.IsPathFullyQualified(target)
            ? target
            : null;

    /// <summary>True for an entry that only package activation can start.</summary>
    public bool IsPackaged => TargetPath is null && PackageFamily is not null;

    /// <summary>What an answer says about this entry.</summary>
    public ApplicationSummary Summary() =>
        new(Name, AppId, string.IsNullOrEmpty(Arguments) ? null : Arguments);
}

/// <summary>The entry a request names, or the failure that says why none was picked.</summary>
public sealed record ApplicationResolution(InstalledApplication? Match, OperationResult? Failure);

internal interface IApplicationCatalog
{
    IReadOnlyList<InstalledApplication> List();

    /// <summary>The file name of the program a packaged entry runs, or null when it cannot be read.</summary>
    string? PackagedExecutableName(InstalledApplication application);
}

/// <summary>
/// Picks an installed application by id, display name or executable name. Never on a partial
/// match, and never by executable name through an entry that passes arguments to the program.
/// </summary>
internal static class ApplicationMatcher
{
    public const string NotFoundCode = "app_not_found";
    public const string AmbiguousCode = "app_ambiguous";
    public const int MaxCandidates = 10;

    public static ApplicationResolution Resolve(
        IReadOnlyList<InstalledApplication> applications,
        string request,
        Func<InstalledApplication, bool> listable,
        Func<InstalledApplication, string?>? packagedExecutableName = null)
    {
        Func<InstalledApplication, string?> executableName = ExecutableNames(packagedExecutableName);
        List<InstalledApplication> matches = FirstTier(applications, request, executableName);
        List<InstalledApplication> targets = matches.DistinctBy(Identity, StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count == 1)
        {
            return new ApplicationResolution(targets[0], null);
        }

        if (targets.Count > 1)
        {
            return Refused(
                AmbiguousCode,
                $"Several installed applications match \"{request}\".",
                targets,
                applications.Count,
                listable);
        }

        return Refused(
            NotFoundCode,
            $"No installed application is named \"{request}\".",
            Near(applications, request, executableName),
            applications.Count,
            listable);
    }

    // The file name of the program an entry runs. A manifest is read at most once per request.
    private static Func<InstalledApplication, string?> ExecutableNames(
        Func<InstalledApplication, string?>? packagedExecutableName)
    {
        Dictionary<string, string?> read = new(StringComparer.OrdinalIgnoreCase);
        return application =>
        {
            if (application.Executable is { } executable)
            {
                return Path.GetFileName(executable);
            }
            if (!application.IsPackaged || packagedExecutableName is null)
            {
                return null;
            }
            if (!read.TryGetValue(application.AppId, out string? name))
            {
                read[application.AppId] = name = packagedExecutableName(application);
            }
            return name;
        };
    }

    private static List<InstalledApplication> FirstTier(
        IReadOnlyList<InstalledApplication> applications,
        string request,
        Func<InstalledApplication, string?> executableName)
    {
        Func<InstalledApplication, bool>[] tiers =
        [
            a => Same(a.AppId, request),
            a => Same(a.Name, request),
            a => string.IsNullOrEmpty(a.Arguments) && IsProgram(executableName(a), request),
        ];
        return tiers
            .Select(tier => applications.Where(tier).ToList())
            .FirstOrDefault(found => found.Count > 0) ?? [];
    }

    // Entries that run the requested program with arguments come first, so that the limit keeps them.
    private static IEnumerable<InstalledApplication> Near(
        IReadOnlyList<InstalledApplication> applications,
        string request,
        Func<InstalledApplication, string?> executableName)
    {
        bool RunsWithArguments(InstalledApplication a) =>
            !string.IsNullOrEmpty(a.Arguments) && IsProgram(executableName(a), request);

        return applications
            .Where(RunsWithArguments)
            .Concat(applications.Where(a => !RunsWithArguments(a) &&
                (Contains(a.Name, request) || Contains(a.AppId, request) ||
                 (executableName(a) is { } name && Contains(name, request)))));
    }

    private static bool IsProgram(string? fileName, string request) =>
        fileName is not null &&
        (Same(fileName, request) || Same(Path.GetFileNameWithoutExtension(fileName), request));

    // Two entries that start the same thing are one application.
    private static string Identity(InstalledApplication application) =>
        application.TargetPath is { } target ? $"{target}\n{application.Arguments}" : application.AppId;

    private static ApplicationResolution Refused(
        string code,
        string reason,
        IEnumerable<InstalledApplication> candidates,
        int installedCount,
        Func<InstalledApplication, bool> listable)
    {
        List<ApplicationSummary> listed = candidates
            .Where(listable)
            .Take(MaxCandidates)
            .Select(a => a.Summary())
            .ToList();
        string advice = Advice(code, listed.Count);
        return new(null, OperationResult.FailureWith(
            $"{reason} Nothing was started. {advice}",
            new { code, candidates = listed, installedCount }));
    }

    // An ambiguity with nothing to list matched only entries that cannot be started.
    private static string Advice(string code, int listedCount) =>
        listedCount > 0
            ? "Call launch_app again with app set to the exact appId of one of data.candidates."
            : code == AmbiguousCode
                ? "None of them can be started by launch_app: do not retry with this name."
                : "Call launch_app again with app set to the display name shown in the Start menu, or use path.";

    private static bool Same(string value, string request) =>
        string.Equals(value, request, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string value, string request) =>
        value.Contains(request, StringComparison.OrdinalIgnoreCase);
}
