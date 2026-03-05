# Copilot CLI SDK — .NET Web Server Wrapper

A prototype ASP.NET Core web server that wraps the [GitHub Copilot CLI SDK](https://github.com/github/copilot-sdk) and exposes its agent capabilities via HTTP.

## Architecture

```
HTTP Client (curl, browser, etc.)
       ↓  REST / SSE
ASP.NET Core Minimal API  (this project)
       ↓  CopilotClient (.NET SDK)
       ↓  JSON-RPC
  Copilot CLI (server mode)
       ↓
  LLM (GPT-5, Claude, etc.)
```

## Prerequisites

- .NET 8.0 SDK
- GitHub Copilot CLI installed and available in PATH (`copilot`)
- Active GitHub Copilot subscription (or BYOK configuration)

## Getting Started

```bash
cd CopilotWebServer
dotnet run
```

The server starts on **http://localhost:5000**.

## API Endpoints

### Health Check

```bash
curl http://localhost:5000/
```

### Create a Session

```bash
curl -X POST http://localhost:5000/sessions \
  -H "Content-Type: application/json" \
  -d '{"model": "gpt-5"}'
```

Returns: `{ "sessionId": "..." }`

### List Sessions

```bash
curl http://localhost:5000/sessions
```

### Send a Message (wait for full reply)

```bash
curl -X POST http://localhost:5000/sessions/{sessionId}/messages \
  -H "Content-Type: application/json" \
  -d '{"prompt": "What is 2+2?"}'
```

Returns: `{ "role": "assistant", "content": "..." }`

### Send a Message (streaming via SSE)

```bash
curl -N -X POST http://localhost:5000/sessions/{sessionId}/messages/stream \
  -H "Content-Type: application/json" \
  -d '{"prompt": "Tell me a short story"}'
```

Returns Server-Sent Events with types: `delta`, `message`, `tool_start`, `tool_complete`, `done`, `error`.

### Delete a Session

```bash
curl -X DELETE http://localhost:5000/sessions/{sessionId}
```

### Generate an Image (requires `OPENAI_API_KEY`)

```bash
curl -X POST http://localhost:5000/sessions/{sessionId}/images \
  -H "Content-Type: application/json" \
  -d '{"prompt": "A minimalist cloud icon, flat vector, blue and white", "size": "1024x1024"}' \
  --output image.png
```

Returns the generated PNG image directly. Optional `size` field (default: `auto`).

## Configuration

### Environment Variables

| Variable         | Required | Description                                      |
|------------------|----------|--------------------------------------------------|
| `COPILOT_OPENAI_API_KEY` | For images | OpenAI API key for image generation             |
| `COPILOT_OPENAI_BASE_URL`| No       | Custom OpenAI base URL (default: `https://api.openai.com`) |

Start the server with the key:

```bash
COPILOT_OPENAI_API_KEY=sk-... dotnet run
```

You can customize the session by passing optional fields when creating a session:

| Field           | Description                                    |
|-----------------|------------------------------------------------|
| `model`         | LLM model name (e.g. `gpt-5`, `claude-sonnet-4.5`) |
| `systemMessage` | Additional system message to append             |

## License

MIT

---

## Bootstrap Prompt (Original)

### Step 1: Setup the Instructions

Add information about the initial prompt you use to seed the copilot-instructions.md file here.

### Step 2: Launch GitHub Copilot

```bash

# It is good to do this right away
az login

# Launch GitHub Copilot CLI
copilot --yolo

# Log into GitHub
> /login

# Initialize the session with prompt from above
> /init

# Add plugins if desired

# Microsoft Work IQ
> /plugin marketplace add github/copilot-plugins
> /plugin install workiq@copilot-plugins 

# Microsoft Learn Docs
> /plugin marketplace add microsoftdocs/mcp
> /plugin install microsoft-docs@microsoft-docs-marketplace

```

### Step 3: Possible MCP Servers

- **Azure MCP** - `npx -y @azure/mcp@latest server start`
- **Microsoft Fabric** - `npx -y @microsoft/fabric-mcp@latest server start --mode all   `
- **Playwright** - `npx -y @playwright/mcp@latest`
- **Azure DevOps** - `npx -y @azure-devops/mcp your-org-name`
