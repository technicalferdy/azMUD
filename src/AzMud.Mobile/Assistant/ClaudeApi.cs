using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AzMud.App.Claude;
using AzMud.Core.Model;

namespace AzMud.Mobile.Assistant;

/// <summary>A model the assistant can use, as Anthropic's API names it.</summary>
public sealed record AssistantModel(string Id, string Name);

/// <summary>
/// The assistant's own settings, kept on this device only (never in a session, so never in an export or a backup of the
/// settings): the user's Anthropic API key and the model.
/// </summary>
public static class AssistantSettings
{
    public static readonly IReadOnlyList<AssistantModel> Models =
    [
        new("claude-sonnet-5-5", "Sonnet 5.5 (balanced)"),
        new("claude-opus-5-5", "Opus 5.5 (most capable, costs more)"),
        new("claude-haiku-5-5", "Haiku 5.5 (fastest, costs least)"),
    ];

    private static string KeyFile => Path.Combine(MobilePaths.Home, "assistant-api-key");

    private static string ModelFile => Path.Combine(MobilePaths.Home, "assistant-model");

    public static string? ApiKey
    {
        get => Read(KeyFile);
        set => Write(KeyFile, value);
    }

    public static string Model
    {
        get => Read(ModelFile) is { } id && Models.Any(m => m.Id == id) ? id : Models[0].Id;
        set => Write(ModelFile, value);
    }

    private static string? Read(string file)
    {
        try { return File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } text ? text : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void Write(string file, string? value)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }
            Directory.CreateDirectory(MobilePaths.Home);
            File.WriteAllText(file, value.Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>One conversation: what has been said (as the API takes it), the probes, and the last proposal.</summary>
public sealed class AssistantConversation
{
    public List<JsonObject> Messages { get; } = [];

    public ClaudeProbeStore Probes { get; } = new();
}

/// <summary>What a turn ended with: Claude's words, and the valid proposals it made (settings, classes).</summary>
public sealed record AssistantReply(string Text, ProposalResult? Proposal, IReadOnlyList<ClassChange>? ClassChanges);

/// <summary>A turn that could not be done (the API's answer, or the network), said for the user.</summary>
public sealed class AssistantException(string message) : Exception(message);

/// <summary>
/// The settings assistant through Anthropic's Messages API: azMUD's own Claude tools (<see cref="AzMudMcpServer"/>, the
/// same server the desktop app gives the Claude Code program) are offered to Claude as API tools, and each tool call
/// Claude makes is answered by that server, until Claude has its answer. The live tools (send_to_mud, run_in_session,
/// probe) are left out: nothing here acts on the real session. Runs off the UI thread.
/// </summary>
public static class ClaudeApi
{
    private const string Endpoint = "https://api.anthropic.com/v1/messages";
    private const string ApiVersion = "2023-06-01";
    private const int MaxTokens = 8192;

    /// <summary>The most round trips one turn makes (each answers Claude's tool calls).</summary>
    private const int MaxRounds = 40;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>The tools left out: the ones that act on the live session.</summary>
    private static readonly HashSet<string> LeftOut = [.. AzMudMcpServer.LiveToolNames, "get_probe_results"];

    private const string MobileNote = """

        You are in azMUD's touch app (phone or tablet), talking to the user through Anthropic's API:
        - The tools have their plain names (get_reference, search_settings...): where these instructions say mcp__azmud__*,
          that means them.
        - send_to_mud, run_in_session and probe are not available here: nothing you do reaches the real session or the MUD.
          To find out what the MUD sends, ask the user, or read the scrollback.
        - When the user accepts a proposal it is applied to the session at once and saved (there is no package editor
          draft step), so propose only what the user asked for.
        - Classes (folders): get_classes lists them with whether each is on; propose_class_changes adds, renames, moves,
          turns on or off, or deletes them, on the same card as propose_settings (applied first). Use it when the user
          asks to organise, enable or disable classes; put settings into classes with propose_settings as usual.
        - The screen is small: keep replies short.
        """;

    /// <summary>
    /// Runs one turn of <paramref name="conversation"/>: the user's <paramref name="message"/>, then Claude and the tools
    /// until Claude stops. On failure or cancellation the conversation is left as it was before the turn.
    /// </summary>
    public static async Task<AssistantReply> RunTurnAsync(AssistantConversation conversation, string message,
        ClaudeContextSnapshot snapshot, ClaudeSimulator? simulator, ClassTools classTools, string apiKey, string model,
        Action<string>? progress, CancellationToken cancellation)
    {
        var server = new AzMudMcpServer(snapshot, null, simulator, null, cancellation, conversation.Probes);
        server.ToolCalled += name => progress?.Invoke(Describe(name));
        var tools = Tools(server);
        var system = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = ClaudePrompts.SystemFor(snapshot.DefaultLanguage) + MobileNote,
                ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            },
        };
        var start = conversation.Messages.Count;
        conversation.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = message });
        var words = new StringBuilder();
        try
        {
            for (var round = 0; round < MaxRounds; round++)
            {
                cancellation.ThrowIfCancellationRequested();
                progress?.Invoke(round == 0 ? "Thinking…" : "Thinking it over…");
                var answer = await SendAsync(apiKey, model, system, tools, conversation.Messages, cancellation).ConfigureAwait(false);
                var content = answer["content"] as JsonArray ?? [];
                conversation.Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = content.DeepClone() });
                var calls = new List<JsonObject>();
                foreach (var block in content.OfType<JsonObject>())
                {
                    switch ((string?)block["type"])
                    {
                        case "text" when (string?)block["text"] is { Length: > 0 } text:
                            if (words.Length > 0) words.AppendLine().AppendLine();
                            words.Append(text.Trim());
                            break;
                        case "tool_use":
                            calls.Add(block);
                            break;
                    }
                }
                if ((string?)answer["stop_reason"] != "tool_use" || calls.Count == 0)
                    return new AssistantReply(words.ToString(), server.Proposal is { IsValid: true } p ? p : null, classTools.Proposal);
                var results = new JsonArray();
                foreach (var call in calls) results.Add((JsonNode)Answer(server, classTools, call, progress));
                conversation.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = results });
            }
            throw new AssistantException("Claude took too many steps on this one. Try asking for something smaller.");
        }
        catch
        {
            conversation.Messages.RemoveRange(start, conversation.Messages.Count - start);
            throw;
        }
    }

    /// <summary>The server's tools as the API takes them (name, description, input_schema), the live ones left out.</summary>
    private static JsonArray Tools(AzMudMcpServer server)
    {
        var listed = JsonNode.Parse(server.HandleMessage("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""") ?? "{}");
        var tools = new JsonArray();
        // The touch app's own tools first (ClassTools), then azMUD's shared ones.
        foreach (var extra in ClassTools.Definitions()) tools.Add(extra?.DeepClone());
        foreach (var tool in (listed?["result"]?["tools"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var name = (string?)tool["name"] ?? "";
            if (name.Length == 0 || LeftOut.Contains(name)) continue;
            tools.Add((JsonNode)new JsonObject
            {
                ["name"] = name,
                ["description"] = tool["description"]?.DeepClone(),
                ["input_schema"] = tool["inputSchema"]?.DeepClone() ?? new JsonObject { ["type"] = "object" },
            });
        }
        // The tools and the instructions are the same every round: cached, they cost a tenth after the first.
        if (tools.Count > 0 && tools[^1] is JsonObject last) last["cache_control"] = new JsonObject { ["type"] = "ephemeral" };
        return tools;
    }

    /// <summary>Claude's tool call answered by the server, as a tool_result block.</summary>
    private static JsonObject Answer(AzMudMcpServer server, ClassTools classTools, JsonObject call, Action<string>? progress)
    {
        var id = (string?)call["id"] ?? "";
        var name = (string?)call["name"] ?? "";
        string text;
        var isError = false;
        if (ClassTools.Handles(name))
        {
            progress?.Invoke(name == ClassTools.GetClasses ? "Looking at your classes…" : "Writing up the class changes…");
            (text, isError) = classTools.Call(name, call["input"]);
        }
        else if (LeftOut.Contains(name))
        {
            text = $"{name} is not available in the touch app: nothing here acts on the real session.";
            isError = true;
        }
        else
        {
            var request = new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = name, ["arguments"] = call["input"]?.DeepClone() ?? new JsonObject() },
            };
            var response = JsonNode.Parse(server.HandleMessage(request.ToJsonString()) ?? "{}");
            if (response?["error"] is JsonObject error)
            {
                text = (string?)error["message"] ?? "The tool failed.";
                isError = true;
            }
            else
            {
                var result = response?["result"];
                text = string.Join("\n", (result?["content"] as JsonArray ?? []).OfType<JsonObject>()
                    .Where(c => (string?)c["type"] == "text").Select(c => (string?)c["text"] ?? ""));
                isError = result?["isError"]?.GetValue<bool>() == true;
            }
        }
        var block = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = text.Length > 0 ? text : "(no output)" };
        if (isError) block["is_error"] = true;
        return block;
    }

    private static async Task<JsonObject> SendAsync(string apiKey, string model, JsonArray system, JsonArray tools,
        List<JsonObject> messages, CancellationToken cancellation)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = MaxTokens,
            ["system"] = system.DeepClone(),
            ["tools"] = tools.DeepClone(),
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)m.DeepClone()).ToArray()),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Add("anthropic-version", ApiVersion);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new AssistantException($"Could not reach Claude ({ex.Message}). Check the connection and try again.");
        }
        catch (TaskCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new AssistantException("Claude took too long to answer. Try again.");
        }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            JsonObject? json = null;
            try { json = JsonNode.Parse(text) as JsonObject; }
            catch (JsonException) { }
            if (response.IsSuccessStatusCode && json is not null) return json;
            var detail = (string?)json?["error"]?["message"];
            throw new AssistantException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Your API key was refused. Check it in the assistant's settings (the gear).",
                HttpStatusCode.Forbidden => "Your API key may not use this model" + (detail is null ? "." : $": {detail}"),
                HttpStatusCode.TooManyRequests => "Too many requests for now (Anthropic's rate limit). Wait a minute and try again.",
                HttpStatusCode.PaymentRequired => "Your Anthropic account has no credit left. Add some at console.anthropic.com.",
                (HttpStatusCode)529 => "Claude is overloaded right now. Try again in a moment.",
                _ when detail?.Contains("credit balance", StringComparison.OrdinalIgnoreCase) == true =>
                    "Your Anthropic account has no credit left. Add some at console.anthropic.com.",
                _ => $"Claude's API answered {(int)response.StatusCode}" + (detail is null ? "." : $": {detail}"),
            });
        }
    }

    /// <summary>What a tool call is doing, for the progress line.</summary>
    private static string Describe(string tool) => tool switch
    {
        "get_reference" => "Reading azMUD's reference…",
        "get_session_info" => "Looking at the session…",
        "get_scrollback" => "Reading the recent output…",
        "get_variables" => "Reading your variables…",
        "search_settings" or "list_settings" or "get_setting" => "Looking through your settings…",
        "check_script" => "Checking a script…",
        "check_pattern" => "Checking a pattern…",
        "simulate" => "Testing in the sandbox…",
        "propose_settings" => "Writing up the changes…",
        _ => $"Using {tool}…",
    };
}
