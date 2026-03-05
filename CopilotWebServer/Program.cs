using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using GitHub.Copilot.SDK;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// --- Resolve paths ---
var projectDir = AppContext.BaseDirectory;
// Walk up from bin/Debug/net8.0 to the project root
var contentRoot = Path.GetFullPath(Path.Combine(projectDir, "..", "..", ".."));
var skillsDir = Path.Combine(contentRoot, "skills");
var imagesDir = Path.Combine(contentRoot, "generated-images");
Directory.CreateDirectory(imagesDir);

// --- Copilot client (singleton, started once) ---
var copilotClient = new CopilotClient(new CopilotClientOptions
{
    CliPath = "/usr/local/bin/copilot",
    AutoStart = false
});
await copilotClient.StartAsync();

// Track active sessions so we can reuse them across requests
var sessions = new ConcurrentDictionary<string, CopilotSession>();

app.Lifetime.ApplicationStopping.Register(() =>
{
    foreach (var s in sessions.Values) s.DisposeAsync().AsTask().GetAwaiter().GetResult();
    copilotClient.StopAsync().GetAwaiter().GetResult();
});

// --- Health check ---
app.MapGet("/", () => Results.Ok(new { status = "ok", message = "Copilot Web Server" }));

// --- POST /sessions  —  create a new session ---
app.MapPost("/sessions", async (CreateSessionRequest? req) =>
{
    var config = new SessionConfig
    {
        OnPermissionRequest = PermissionHandler.ApproveAll
    };

    if (!string.IsNullOrEmpty(req?.Model))
        config.Model = req.Model;

    if (!string.IsNullOrEmpty(req?.SystemMessage))
        config.SystemMessage = new SystemMessageConfig
        {
            Mode = SystemMessageMode.Append,
            Content = req.SystemMessage
        };

    var session = await copilotClient.CreateSessionAsync(config);
    sessions[session.SessionId] = session;

    return Results.Created($"/sessions/{session.SessionId}",
        new { sessionId = session.SessionId });
});

// --- GET /sessions  —  list active sessions ---
app.MapGet("/sessions", () =>
{
    var ids = sessions.Keys.ToArray();
    return Results.Ok(new { sessions = ids });
});

// --- DELETE /sessions/{id}  —  delete a session ---
app.MapDelete("/sessions/{id}", async (string id) =>
{
    if (!sessions.TryRemove(id, out var session))
        return Results.NotFound(new { error = "Session not found" });

    await session.DisposeAsync();
    try { await copilotClient.DeleteSessionAsync(id); } catch { /* best-effort */ }
    return Results.Ok(new { deleted = id });
});

// --- POST /sessions/{id}/messages  —  send a message, wait for full reply ---
app.MapPost("/sessions/{id}/messages", async (string id, SendMessageRequest req) =>
{
    if (!sessions.TryGetValue(id, out var session))
        return Results.NotFound(new { error = "Session not found" });

    var reply = await session.SendAndWaitAsync(new MessageOptions
    {
        Prompt = req.Prompt
    });

    return Results.Ok(new
    {
        role = "assistant",
        content = reply?.Data.Content
    });
});

// --- POST /sessions/{id}/messages/stream  —  SSE streaming response ---
app.MapPost("/sessions/{id}/messages/stream", async (string id, SendMessageRequest req, HttpContext ctx) =>
{
    if (!sessions.TryGetValue(id, out var _session))
    {
        ctx.Response.StatusCode = 404;
        await ctx.Response.WriteAsJsonAsync(new { error = "Session not found" });
        return;
    }

    // Create a streaming session for this request
    var streamSession = await copilotClient.CreateSessionAsync(new SessionConfig
    {
        Streaming = true,
        OnPermissionRequest = PermissionHandler.ApproveAll
    });
    sessions[streamSession.SessionId] = streamSession;

    ctx.Response.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers.Connection = "keep-alive";

    var done = new TaskCompletionSource();
    var writer = ctx.Response.BodyWriter;

    using var sub = streamSession.On(async evt =>
    {
        try
        {
            string? data = null;
            switch (evt)
            {
                case AssistantMessageDeltaEvent delta:
                    data = JsonSerializer.Serialize(new { type = "delta", content = delta.Data.DeltaContent });
                    break;
                case AssistantMessageEvent msg:
                    data = JsonSerializer.Serialize(new { type = "message", content = msg.Data.Content });
                    break;
                case ToolExecutionStartEvent tool:
                    data = JsonSerializer.Serialize(new { type = "tool_start", tool = tool.Data.ToolName });
                    break;
                case ToolExecutionCompleteEvent toolDone:
                    data = JsonSerializer.Serialize(new { type = "tool_complete" });
                    break;
                case SessionIdleEvent:
                    data = JsonSerializer.Serialize(new { type = "done" });
                    done.TrySetResult();
                    break;
                case SessionErrorEvent err:
                    data = JsonSerializer.Serialize(new { type = "error", message = err.Data.Message });
                    done.TrySetResult();
                    break;
            }

            if (data != null)
            {
                await ctx.Response.WriteAsync($"data: {data}\n\n");
                await ctx.Response.Body.FlushAsync();
            }
        }
        catch { done.TrySetResult(); }
    });

    await streamSession.SendAsync(new MessageOptions { Prompt = req.Prompt });
    await done.Task;
});

// --- POST /sessions/{id}/images  —  generate an image using the openai-image-generation skill ---
app.MapPost("/sessions/{id}/images", async (string id, GenerateImageRequest req) =>
{
    if (!sessions.TryGetValue(id, out var _existingSession))
        return Results.NotFound(new { error = "Session not found" });

    if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("COPILOT_OPENAI_API_KEY")))
        return Results.BadRequest(new { error = "COPILOT_OPENAI_API_KEY environment variable is not set on the server" });

    // Snapshot existing files so we can detect what's new
    var existingFiles = new HashSet<string>(
        Directory.GetFiles(imagesDir, "*.png").Select(Path.GetFileName)!);

    // Create a dedicated session with the image generation skill loaded
    var imageSession = await copilotClient.CreateSessionAsync(new SessionConfig
    {
        OnPermissionRequest = PermissionHandler.ApproveAll,
        SkillDirectories = new List<string> { skillsDir }
    });
    sessions[imageSession.SessionId] = imageSession;

    var size = req.Size ?? "auto";
    var outPrefix = $"img-{Guid.NewGuid():N}";

    // Instruct the agent to generate the image using the skill's Python script
    var prompt = $@"Generate an image with this description: {req.Prompt}

Use the openai-image-generation skill. Run the Python helper script with these exact arguments:
python3 {Path.Combine(skillsDir, "openai-image-generation", "scripts", "generate_image.py")} --prompt ""{req.Prompt}"" --size {size} --out-dir ""{imagesDir}"" --out-prefix ""{outPrefix}""

Do NOT ask clarifying questions. Just run the command and report the result.";

    var reply = await imageSession.SendAndWaitAsync(new MessageOptions { Prompt = prompt });

    // Find the generated image file by our unique prefix
    var newFiles = Directory.GetFiles(imagesDir, $"{outPrefix}*.png");

    if (newFiles.Length == 0)
    {
        // Fallback: check for any new PNG files that weren't there before
        newFiles = Directory.GetFiles(imagesDir, "*.png")
            .Where(f => !existingFiles.Contains(Path.GetFileName(f)))
            .OrderByDescending(File.GetCreationTimeUtc)
            .ToArray();
    }

    // Clean up the image session
    sessions.TryRemove(imageSession.SessionId, out _);
    await imageSession.DisposeAsync();

    if (newFiles.Length > 0)
    {
        var imageBytes = await File.ReadAllBytesAsync(newFiles[0]);
        return Results.File(imageBytes, "image/png", Path.GetFileName(newFiles[0]));
    }

    // No image file found — return the agent's text response for debugging
    return Results.Json(new
    {
        error = "Image generation did not produce a file",
        agentResponse = reply?.Data.Content
    }, statusCode: 500);
});

Console.WriteLine("\n🚀 Copilot Web Server running on http://localhost:5000");
app.Run("http://0.0.0.0:5000");

// --- Request DTOs ---
record CreateSessionRequest(string? Model = null, string? SystemMessage = null);
record SendMessageRequest(string Prompt);
record GenerateImageRequest(string Prompt, string? Size = null);
