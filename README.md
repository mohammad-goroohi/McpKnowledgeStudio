# McpKnowledgeStudio

A **.NET 10 Windows Desktop (WPF Fluent UI)** application that converts Markdown (`.md`) files into **384-dimensional multilingual vector embeddings** using a local in-process ONNX AI model, stores them natively in **SQL Server 2026 (`VECTOR(384)`)**, manages Knowledge Base metadata in **SQLite**, and exposes both **Master** and **Per-KB** **Model Context Protocol (MCP)** HTTP endpoints for AI coding agents.

---

## Key Features

- **100% Local .NET Vectorization (English + Persian):** Runs `Xenova/multilingual-e5-small` via `Microsoft.ML.OnnxRuntime` + `Tokenizers.DotNet` directly inside .NET—no Python runtime or external embedding API required. Supports automatic model download/caching as well as custom local model directories.
- **SQL Server 2026 Native Vector Storage:** Creates an isolated SQL Server database per Knowledge Base with a native `VECTOR(384)` column and executes similarity searches server-side using `VECTOR_DISTANCE('cosine', ...)`.
- **Privacy-First Descriptive Storage:** Stores only Markdown section hierarchy context, chunk text, and vector embeddings—source file names and local paths are never stored.
- **Dual MCP Server Architecture (Simultaneous):**
  - **Method 1 — Master Endpoint (`/mcp`):** Single `localhost`-only URL exposing all currently active Knowledge Bases (`list_knowledge_bases`, `search_knowledge_base`, `search_all_knowledge_bases`).
  - **Method 2 — Dedicated Per-KB Endpoints (`/mcp/kb/{slug}`):** Isolated URLs for specialized agents (`get_knowledge_base_info`, `search_knowledge`), with an optional **per-KB Network IP toggle** and selectable **Network Adapter IP** in Settings so specific KBs can be shared over LAN/VPN without exposing Master `/mcp` or private KBs.
- **Multiple Simultaneous Active Knowledge Bases:** Toggle any Knowledge Base active/disabled on the fly without restarting external agents.
- **Built-in Search Playground & Management:** Test English or Persian vector queries inside the app, append more `.md` files, edit metadata, clear chunks, sync counts, view live MCP tool-call logs, or delete KBs (with optional `DROP DATABASE`).
- **Modern Windows Desktop UX:** Built with `WPF-UI` Fluent Design (Mica backdrop, Dark/Light themes) and Windows System Tray support so the MCP server keeps running in the background.

---

## Documentation

Detailed technical and user documentation is available in [`docs/`](docs/):

| Document | Description |
| --- | --- |
| [**Usage Guide**](docs/usage-guide.md) | Prerequisites, SQL Server 2026 setup, creating/managing Knowledge Bases, Search Playground, and connecting AI agents via MCP |
| [**Database Architecture**](docs/database-architecture.md) | SQLite registry schema (`Settings`, `KnowledgeBases`), DPAPI secret protection, and SQL Server 2026 `VECTOR(384)` schema & queries |
| [**Code Architecture**](docs/code-architecture.md) | Solution structure, Markdown chunking pipeline, local ONNX embedding inference, embedded Kestrel MCP routing, and WPF MVVM layout |

---

## Quick Start

### Requirements
- Windows 10 / 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- SQL Server 2026 (or SQL Server 2025+ with native `VECTOR` support)

### Build & Run

```powershell
git clone https://github.com/mohammad-goroohi/McpKnowledgeStudio.git
cd McpKnowledgeStudio
dotnet restore
dotnet build
dotnet run --project src/MCPManager.App/MCPManager.App.csproj
```

### Run Tests

```powershell
dotnet test
```

---

## Tech Stack

- **Runtime & UI:** `.NET 10`, `WPF`, `WPF-UI` (`4.3.0`), `WPF-UI.Tray` (`4.3.0`), `CommunityToolkit.Mvvm`
- **Local AI / NLP:** `Microsoft.ML.OnnxRuntime`, `Tokenizers.DotNet`, `Xenova/multilingual-e5-small`
- **Databases:** `Microsoft.Data.SqlClient` (SQL Server 2026 `VECTOR(384)`), `Microsoft.Data.Sqlite` (local registry)
- **MCP Server:** Embedded `ASP.NET Core` Kestrel + `ModelContextProtocol.AspNetCore` (`2.4.1`, Stateless HTTP)
- **Testing:** `xUnit` + `ModelContextProtocol.Client`
