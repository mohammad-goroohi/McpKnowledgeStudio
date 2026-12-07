# Code Architecture

**McpKnowledgeStudio** is built on **.NET 10** with a clean separation between headless core logic (`MCPManager.Core`), the Windows Fluent UI desktop application (`MCPManager.App`), and automated tests (`MCPManager.Tests`).

---

## 1. Solution Structure

```text
McpKnowledgeStudio/
├── MCPManager.slnx
├── README.md
├── .gitignore
├── docs/
│   ├── code-architecture.md
│   ├── database-architecture.md
│   └── usage-guide.md
├── src/
│   ├── MCPManager.Core/
│   │   ├── Models/
│   │   │   ├── AppSettings.cs
│   │   │   ├── KnowledgeBaseInfo.cs
│   │   │   ├── KnowledgeChunk.cs
│   │   │   ├── McpActivityEntry.cs
│   │   │   └── SearchResult.cs
│   │   ├── Services/
│   │   │   ├── KnowledgeBaseCoordinator.cs
│   │   │   ├── MarkdownChunker.cs
│   │   │   ├── McpHostService.cs
│   │   │   ├── OnnxEmbeddingService.cs
│   │   │   ├── SqliteRegistryService.cs
│   │   │   └── SqlServerVectorService.cs
│   │   └── Utilities/
│   │       ├── NetworkInterfaceHelper.cs
│   │       └── SqlIdentifierHelper.cs
│   └── MCPManager.App/
│       ├── Converters/CommonConverters.cs
│       ├── Services/AppUiService.cs
│       ├── ViewModels/
│       │   ├── KnowledgeBaseItemViewModel.cs
│       │   ├── KnowledgeBasesViewModel.cs
│       │   ├── MainViewModel.cs
│       │   ├── McpActivityViewModel.cs
│       │   ├── SearchViewModel.cs
│       │   └── SettingsViewModel.cs
│       ├── Views/
│       │   ├── Dialogs/
│       │   │   ├── AddMarkdownWindow.xaml(.cs)
│       │   │   ├── DeleteKnowledgeBaseWindow.xaml(.cs)
│       │   │   ├── EditKnowledgeBaseWindow.xaml(.cs)
│       │   │   └── NewKnowledgeBaseWindow.xaml(.cs)
│       │   └── Pages/
│       │       ├── KnowledgeBasesPage.xaml(.cs)
│       │       ├── McpActivityPage.xaml(.cs)
│       │       ├── SearchPage.xaml(.cs)
│       │       └── SettingsPage.xaml(.cs)
│       ├── App.xaml(.cs)
│       └── MainWindow.xaml(.cs)
└── tests/
    └── MCPManager.Tests/
        ├── MarkdownChunkerTests.cs
        ├── McpHostServiceTests.cs
        ├── SqlIdentifierHelperTests.cs
        └── SqliteRegistryServiceTests.cs
```

---

## 2. High-Level Component Flow

```mermaid
flowchart LR
    UI["WPF Fluent UI (MCPManager.App)"] --> Coord["KnowledgeBaseCoordinator"]
    MCP["Embedded Kestrel MCP Server (McpHostService)"] --> Coord
    Coord --> Chunker["MarkdownChunker"]
    Coord --> ONNX["OnnxEmbeddingService (multilingual-e5-small)"]
    Coord --> SQLite["SqliteRegistryService (mcpmanager.db)"]
    Coord --> SQL["SqlServerVectorService (SQL Server 2026 VECTOR)"]
```

---

## 3. Core Services

### `MarkdownChunker`
- Normalizes line endings and tracks Markdown headings (`#` through `######`) as a hierarchical context path (e.g., `Architecture > Authentication > Token Lifetime`).
- Preserves fenced code blocks (` ``` ` / `~~~`) so code snippets are not split mid-block during paragraph grouping.
- Splits oversized sections with clean word/line boundaries and configurable overlap (`DefaultMaxChunkChars = 1100`, `DefaultOverlapChars = 150`).
- Combines `SectionContext` and `Content` via `KnowledgeChunk.ToEmbeddingInput()` for richer semantic retrieval.

### `OnnxEmbeddingService`
- Uses `Microsoft.ML.OnnxRuntime` (`InferenceSession`) and `Tokenizers.DotNet` (`tokenizer.json`).
- Default model: `Xenova/multilingual-e5-small` (384 dimensions, supports English, Persian, and ~100 languages).
- **Hybrid loading:**
  - Automatically downloads `model_quantized.onnx` and `tokenizer.json` to `%LocalAppData%\MCPManager\models\multilingual-e5-small` if not already cached.
  - Supports a user-defined `CustomModelDirectory` (looking for `model_quantized.onnx` or `model.onnx` alongside `tokenizer.json`).
- Prepends E5 standard prefixes: `"passage: "` when indexing chunks and `"query: "` when embedding search queries.
- Applies attention-mask-weighted **mean pooling** across sequence tokens followed by **L2 normalization** using `System.Numerics.Tensors.TensorPrimitives`.

### `KnowledgeBaseCoordinator`
- Orchestrates end-to-end workflows:
  - `CreateKnowledgeBaseAsync`: validates database name, generates unique URL slug, ensures model & SQL Server database/table exist, chunks Markdown inputs, generates embeddings, inserts batches into SQL Server 2026, and saves registry metadata in SQLite.
  - `AppendMarkdownContentAsync`: ingests additional `.md` files into an existing Knowledge Base and refreshes `ChunkCount`.
  - `SearchKnowledgeBaseAsync` / `SearchAllActiveAsync`: embeds queries and performs native SQL Server vector searches.
  - `SetActiveAsync`, `UpdateMetadataAsync`, `ClearChunksAsync`, `DeleteKnowledgeBaseAsync`, `RefreshChunkCountsAsync`.

### `McpHostService`
- Embeds an ASP.NET Core Kestrel server (`WebApplication`) inside the desktop process, always listening on `localhost:{port}` via `ListenLocalhost(port)` and optionally on a user-selected NIC IPv4 address (`NetworkBindIp`) via `Listen(bindIp, port)`.
- Enforces strict network isolation via ASP.NET Core middleware (`NetworkInterfaceHelper.IsLoopbackLocalAddress`) plus route/tool handler checks:
  - Non-loopback requests to Master `/mcp`, `/health`, or any non-`/mcp/kb/{slug}` path receive `403 Forbidden`.
  - Non-loopback requests to `/mcp/kb/{slug}` are permitted **only** when that Knowledge Base has both `IsActive == true` and `ExposeViaIp == true`.
- Uses the official `ModelContextProtocol.AspNetCore` SDK in **Stateless HTTP mode** (`HttpServerSessionMode.Stateless`).
- Dynamically builds tool definitions and dispatches tool calls based on route parameters (`IHttpContextAccessor`) using `WithListToolsHandler` and `WithCallToolHandler` with `CacheScope.Private`:
  - **Method 1 (`/mcp`):** Exposes `list_knowledge_bases`, `search_knowledge_base`, and `search_all_knowledge_bases` across all active KBs (localhost-only).
  - **Method 2 (`/mcp/kb/{slug}`):** Exposes `get_knowledge_base_info` and `search_knowledge` scoped strictly to the target active KB. If the KB does not exist or is disabled, no tools are exposed and calls return an MCP error.
- Also maps `GET /health` for quick local diagnostics on `localhost`.

---

## 4. Desktop UI (`MCPManager.App`)

- Built with **WPF-UI (`4.3.0`)**, **WPF-UI.Tray (`4.3.0`)**, and **CommunityToolkit.Mvvm (`8.4.2`)**.
- Dependency Injection (`Microsoft.Extensions.DependencyInjection`) wires all Core services, ViewModels, Pages, and `MainWindow` in `App.xaml.cs`.
- Supports Dark and Light Fluent themes, Mica backdrop, Snackbar notifications (`AppUiService`), and optional Minimize-to-Tray background operation so the MCP server stays online when the window is closed.
