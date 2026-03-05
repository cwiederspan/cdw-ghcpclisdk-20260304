# Copilot Instructions

## Non Negotiables

- **DO NOT store sensitive information** — API keys, secrets, passwords, certificates, and connection strings must NEVER be stored in clear text in source code, configuration files, or anywhere that would be exposed via Git. Use secure alternatives such as environment variables, `dotnet user-secrets`, Azure Key Vault, GitHub Secrets, or equivalent mechanisms for your stack.
- **DO update this file** — Continually improve these instructions as the project evolves. Add project-specific context, architecture decisions, and implementation details so that Copilot (and future contributors) can be maximally effective.
- **DO include best practices and lessons learned** — Document what works, what doesn't, and why. This file should be a living record that grows smarter with every iteration.
- **DO validate changes** — Always run existing linters, builds, and tests before and after making changes. Never introduce regressions.
- **DO make minimal changes** — Prefer surgical, targeted edits over sweeping rewrites. Change only what is necessary to achieve the goal.

## Security Requirements

- **Authentication** — Prefer managed identities and `DefaultAzureCredential` over API keys wherever possible. Enterprise tenants may enforce `disableLocalAuth=true` on Azure resources, making API keys unavailable.
- **Secrets management** — Use `dotnet user-secrets` for local development, Azure Key Vault for deployed environments, and GitHub Secrets for CI/CD pipelines.
- **`.gitignore`** — Ensure sensitive files (`appsettings.Development.json`, `*.pfx`, `.env`, `secrets.json`) are excluded from source control.

## Nice to Haves

- Update command line tools (Azure CLI, .NET SDK, Node.js, etc.) before starting work on a new project.
- Ensure you have the latest version of GitHub Copilot CLI installed.
- When reproducing samples or quickstarts, check NuGet/npm package versions — samples often use outdated or pre-release versions with breaking API changes in newer releases.
- Prefer using ecosystem tools (`dotnet new`, `npm init`, `az` CLI, etc.) over manual file creation to reduce errors.
- Comment code only where clarification is needed — avoid obvious or redundant comments.

## Azure-Specific Guidance

- **Resource naming** — Use a consistent naming convention (e.g., `{prefix}-{service}-{date}`) for easy identification and cleanup.
- **Resource groups** — Create a dedicated resource group per project/experiment for clean teardown.
- **RBAC over keys** — Assign roles to managed identities and user principals rather than using shared API keys.
- **Managed Identity** — Enable System Assigned Managed Identity on resources that need to call other Azure services.
- **Azure CLI extensions** — Some Azure services require CLI extensions that prompt for installation. Run `az config set extension.use_dynamic_install=yes_without_prompt` to avoid interactive prompts during automation.

## Project Setup Conventions

- **Configuration** — Use `appsettings.json` for non-sensitive defaults and structure. Provide real values via environment variables or `dotnet user-secrets`.
- **Build & run commands** — Document the exact commands to restore, build, and run the project in the sections below.
- **Architecture** — Include a brief architecture diagram or description so that Copilot understands the data flow.

---

## Project Overview

### What It Does

This is an ASP.NET Core Minimal API web server that wraps the [GitHub Copilot CLI SDK](https://github.com/github/copilot-sdk) (`GitHub.Copilot.SDK` NuGet package), exposing Copilot's agentic capabilities via HTTP endpoints. It allows clients to create conversation sessions, send messages, receive streaming responses (SSE), and generate images using a custom skill — all through standard HTTP calls.

### Architecture

```
HTTP Client (curl, browser, test.http, etc.)
       ↓  REST / SSE
ASP.NET Core Minimal API  (CopilotWebServer/)
       ↓  CopilotClient (.NET SDK)
       ↓  JSON-RPC
  Copilot CLI (server mode, managed by SDK)
       ↓
  LLM (GPT-5, Claude, etc.)
```

The SDK manages the Copilot CLI process lifecycle automatically. The web server holds a singleton `CopilotClient` and tracks active `CopilotSession` instances in a `ConcurrentDictionary`.

### Technology Stack

- **.NET 8.0** — ASP.NET Core Minimal API
- **GitHub.Copilot.SDK** (`0.1.30`) — NuGet package for programmatic Copilot CLI control
- **GitHub Copilot CLI** — Agent runtime (must be installed separately at `/usr/local/bin/copilot`)
- **Python 3** — Used by the image generation skill's helper script

### API Endpoints

| Method | Path | Description |
|--------|------|-------------|
| `GET` | `/` | Health check |
| `POST` | `/sessions` | Create a session (optional `model`, `systemMessage`) |
| `GET` | `/sessions` | List active session IDs |
| `DELETE` | `/sessions/{id}` | Delete a session |
| `POST` | `/sessions/{id}/messages` | Send a prompt, get full response |
| `POST` | `/sessions/{id}/messages/stream` | Send a prompt, get SSE streaming response |
| `POST` | `/sessions/{id}/images` | Generate an image via the openai-image-generation skill |

### Skills

Skills are reusable prompt modules loaded via `SkillDirectories` on `SessionConfig`. Each skill is a subdirectory containing a `SKILL.md` file with instructions injected into the session context.

The project includes one skill:

- **`skills/openai-image-generation/`** — Generates images by calling the OpenAI Images API via a Python helper script. Requires `COPILOT_OPENAI_API_KEY`.

### Configuration Values

| Environment Variable | Required | Description |
|----------------------|----------|-------------|
| `COPILOT_OPENAI_API_KEY` | For image generation | OpenAI API key passed to the image generation skill |
| `COPILOT_OPENAI_BASE_URL` | No | Custom OpenAI base URL (default: `https://api.openai.com`) |

### Build & Run

```bash
cd CopilotWebServer
dotnet restore && dotnet build && dotnet run

# With image generation support:
COPILOT_OPENAI_API_KEY=sk-... dotnet run
```

### Testing

Use the `CopilotWebServer/test.http` file (VS Code REST Client or JetBrains HTTP Client) to exercise all endpoints interactively.

---

## Copilot CLI SDK Key Concepts

### Environment Variable Naming — `COPILOT_` Prefix Requirement

**Important:** The GitHub Copilot CLI does **not** have access to all environment variables on the host machine or container. It only inherits environment variables that are prefixed with `COPILOT_`. This is a security boundary enforced by the CLI runtime.

For this reason, all environment variables consumed by skills or custom tools must use the `COPILOT_` prefix:

- ✅ `COPILOT_OPENAI_API_KEY` — accessible to the CLI and scripts it runs
- ❌ `OPENAI_API_KEY` — **not** accessible to the CLI, even if set on the host

When writing new skills or custom tools that need secrets or configuration, always name environment variables with the `COPILOT_` prefix.

### SDK ↔ CLI Communication

The SDK communicates with the Copilot CLI via JSON-RPC. The SDK spawns the CLI in server mode and manages its lifecycle. Key `CopilotClientOptions`:

- `CliPath` — Path to the CLI executable (default: `copilot` from PATH; this project uses `/usr/local/bin/copilot`)
- `AutoStart` — Whether to auto-start the CLI (this project uses `false` with explicit `StartAsync()`)
- `Environment` — Dictionary of env vars to pass to the CLI process (not needed when using `COPILOT_` prefix since those inherit automatically)

### Session Configuration

Sessions are created via `CreateSessionAsync(SessionConfig)`. Key options:

- `Model` — LLM model name (`gpt-5`, `claude-sonnet-4.5`, etc.)
- `SkillDirectories` — List of directories containing skill subdirectories with `SKILL.md` files
- `Tools` — Custom .NET functions callable by the agent (via `AIFunctionFactory.Create`)
- `McpServers` — External MCP tool servers (local stdio or remote HTTP)
- `Streaming` — Enable SSE-style delta events
- `OnPermissionRequest` — Handler for tool permission requests (`PermissionHandler.ApproveAll` for auto-approve)

---

## Lessons Learned & Best Practices

### Common Pitfalls

| Issue | Resolution |
|-------|------------|
| `OPENAI_API_KEY` not visible to Copilot CLI | Rename to `COPILOT_OPENAI_API_KEY`. The CLI only sees env vars with the `COPILOT_` prefix. |
| `dotnet run` leaves orphan child processes | `dotnet run` spawns a child process. Kill both the parent and child PIDs, or use `ps aux \| grep CopilotWebServer` to find them. |
| `.NET SDK not found` in codespace | Install via `curl -sSL https://dot.net/v1/dotnet-install.sh \| bash /dev/stdin --channel 8.0` and add `$HOME/.dotnet` to PATH. |
| Analyzer version warning (CS9057) | Harmless — the StreamJsonRpc analyzer targets a newer compiler. Does not affect builds. |

### Success Markers

- [x] Health endpoint responds at `/`
- [x] Sessions can be created, listed, and deleted
- [x] Messages can be sent and receive full responses
- [x] SSE streaming works for incremental responses
- [x] Image generation skill is loaded and callable via `/sessions/{id}/images`
- [x] `COPILOT_OPENAI_API_KEY` is correctly propagated to the skill's Python script
- [x] `test.http` covers all endpoints
