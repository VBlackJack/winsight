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
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Mcp.Serialization;
using Winsight.Mcp.Tools;

namespace Winsight.Mcp.Contract;

/// <summary>
/// Call-tool filter in front of every tool: an argument the tool does not know
/// is never silently dropped by an acting tool, and a missing or mistyped one
/// is named instead of failing inside the SDK binder, before the tool body and
/// its <see cref="ToolSafety"/> guard.
/// </summary>
internal static class CallContractFilter
{
    private const string UnknownArgumentCode = "unknown_argument";
    private const string IgnoredArgumentCode = "unknown_argument_ignored";
    private const string JoinedArgumentsCode = "arguments_joined";
    private const string ArgumentsMember = "arguments";
    private const string BrokenTextItem = "winsight.brokenText";

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Apply(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        (context, cancellationToken) => InvokeAsync(next, context, cancellationToken);

    /// <summary>
    /// Incoming message filter. The SDK fails on half a surrogate pair while it
    /// reads the call, before any call filter, and answers with a bare protocol
    /// error. The arguments are set aside here and the call is refused by name.
    /// </summary>
    public static McpMessageHandler Screen(McpMessageHandler next) =>
        (context, cancellationToken) =>
        {
            if (context.JsonRpcMessage is JsonRpcRequest { Method: RequestMethods.ToolsCall, Params: JsonObject call } &&
                call[ArgumentsMember] is { } arguments &&
                ArgumentContract.FindHalfSurrogate(arguments, path: string.Empty) is { } path)
            {
                context.Items[BrokenTextItem] = new ContractIssue(
                    ContractIssueKind.BrokenText, path.Length == 0 ? ArgumentsMember : path, []);
                call[ArgumentsMember] = new JsonObject();
            }

            return next(context, cancellationToken);
        };

    private static async ValueTask<CallToolResult> InvokeAsync(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        RequestContext<CallToolRequestParams> context,
        CancellationToken cancellationToken)
    {
        if (context.Params is not { } parameters || context.MatchedPrimitive is not McpServerTool tool)
        {
            return await next(context, cancellationToken).ConfigureAwait(false);
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        Tool declared = tool.ProtocolTool;
        if (context.Items.TryGetValue(BrokenTextItem, out object? screened) && screened is ContractIssue broken)
        {
            return Refuse(declared.Name, stopwatch.Elapsed, Explain(broken), Details(broken));
        }

        ContractResult check = ArgumentContract.Check(declared.Name, declared.InputSchema, parameters.Arguments);
        bool readOnly = declared.Annotations?.ReadOnlyHint == true;
        ContractIssue? unknown = check.Issues.FirstOrDefault(issue => issue.Kind == ContractIssueKind.UnknownArgument);
        ContractIssue? refused = check.Issues.FirstOrDefault(issue => issue.Kind == ContractIssueKind.BrokenText) ??
            (readOnly
                ? check.Issues.FirstOrDefault(issue => issue.Kind == ContractIssueKind.InvalidArgument)
                : unknown ?? (check.Issues.Count > 0 ? check.Issues[0] : null));
        if (refused is not null)
        {
            return Refuse(declared.Name, stopwatch.Elapsed, Explain(refused), Details(refused));
        }

        if (check.Changed)
        {
            parameters.Arguments = check.Arguments;
        }

        CallToolResult result;
        try
        {
            result = await next(context, cancellationToken).ConfigureAwait(false);
        }
        // Tool bodies are guarded by ToolSafety, so what still throws here is the binder.
        catch (Exception ex) when (ex is ArgumentException or JsonException or NotSupportedException
            or FormatException or InvalidCastException or OverflowException)
        {
            Console.Error.WriteLine($"[winsight] {declared.Name}: arguments could not be bound ({ex.GetType().Name}).");
            return Refuse(
                declared.Name,
                stopwatch.Elapsed,
                $"The arguments of '{declared.Name}' could not be read. Check each value against the input schema. " +
                "Nothing was executed.",
                new { code = FailureClassifier.InvalidArgumentsCode, accepted = Accepted(declared.InputSchema) });
        }

        if (unknown is not null)
        {
            Append(result, new
            {
                warning = new
                {
                    code = IgnoredArgumentCode,
                    message = $"Ignored unknown argument '{unknown.Path}'.{Hint(unknown)}",
                    path = unknown.Path,
                    suggestion = unknown.Suggestion,
                    accepted = unknown.Accepted,
                    ignored = check.Issues.Select(issue => issue.Path).ToArray(),
                },
            });
        }

        if (check.JoinedCommandLine is { } commandLine)
        {
            Append(result, new { note = new { code = JoinedArgumentsCode, commandLine } });
        }

        return result;
    }

    private static string Explain(ContractIssue issue)
    {
        if (issue.Kind == ContractIssueKind.UnknownArgument)
        {
            return $"Unknown argument '{issue.Path}'.{Hint(issue)} Nothing was executed.";
        }

        if (issue.Kind == ContractIssueKind.BrokenText)
        {
            return $"Argument '{issue.Path}' holds half of a surrogate pair. Send whole characters. Nothing was executed.";
        }

        return issue.Received is null
            ? $"Missing required argument '{issue.Path}' ({issue.Expected}). Nothing was executed."
            : $"Argument '{issue.Path}' must be {issue.Expected}, received {issue.Received}. Nothing was executed.";
    }

    private static string Hint(ContractIssue issue) =>
        issue.Suggestion is null ? string.Empty : $" Did you mean '{issue.Suggestion}'?";

    private static object Details(ContractIssue issue) => new
    {
        code = issue.Kind == ContractIssueKind.UnknownArgument
            ? UnknownArgumentCode
            : FailureClassifier.InvalidArgumentsCode,
        path = issue.Path,
        expected = issue.Expected,
        received = issue.Received,
        suggestion = issue.Suggestion,
        // Broken text has no list of accepted names, and an empty one would say that none is.
        accepted = issue.Kind == ContractIssueKind.BrokenText ? null : issue.Accepted,
    };

    private static string[] Accepted(JsonElement schema) =>
        schema.TryGetProperty("properties", out JsonElement properties)
            ? properties.EnumerateObject().Select(property => property.Name).ToArray()
            : [];

    // A refusal never reaches ToolSafety, so it is traced here.
    private static CallToolResult Refuse(string toolName, TimeSpan elapsed, string error, object details)
    {
        CallToolResult result = new() { IsError = true };
        Append(result, OperationResult.FailureWith(error, details));
        TraceRecorder.RecordContentResult(toolName, elapsed, result);
        return result;
    }

    private static void Append(CallToolResult result, object block) =>
        result.Content =
        [
            .. result.Content ?? [],
            new TextContentBlock { Text = JsonSerializer.Serialize(block, JsonOptions.Default) },
        ];
}
