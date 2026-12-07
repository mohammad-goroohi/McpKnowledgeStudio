# Usage Guide

This guide walks through configuring **McpKnowledgeStudio**, creating vector Knowledge Bases in SQL Server 2026, testing searches locally, and connecting external AI agents over MCP.

---

## Prerequisites

- **Windows 10 / 11**
- **.NET 10 SDK** (to build from source) or **.NET 10 Desktop Runtime**
- **SQL Server 2026** (or SQL Server 2025+ with native `VECTOR` and `VECTOR_DISTANCE` support)
  - The configured SQL login / Windows account must have permission to create databases (`CREATE DATABASE`) if creating new Knowledge Bases from the app.

---

## Step 1: Build & Run

From the repository root:

```powershell
dotnet restore
dotnet build
dotnet run --project src/MCPManager.App/MCPManager.App.csproj
```

To run the automated test suite:

```powershell
dotnet test
```

---

## Step 2: Configure SQL Server 2026 & Local Model

1. Open the **Settings** page from the left navigation bar.
2. Under **SQL Server 2026 Connection**:
   - Enter **Server Host / Instance** (e.g., `localhost`, `.\SQLEXPRESS`, or `localhost\SQL2026`).
   - Optionally specify **Port** (leave empty for default/named instance resolution).
   - Choose **Windows Authentication** or **SQL Server Login** (passwords are encrypted locally using Windows DPAPI).
   - Click **Test SQL Connection** to verify connectivity and confirm native `VECTOR(384)` support.
3. Under **MCP Server & Behavior**:
   - Set the **Local MCP Port** (default: `5150`).
   - Optionally choose a **Network Adapter IP** from your machine's active network interfaces (Ethernet, Wi-Fi, VPN, etc.) if you want to share specific Knowledge Bases over your LAN/VPN. Master `/mcp` always stays `localhost`-only.
   - Enable **Auto-start MCP server when application launches** and **Minimize to System Tray when closing window** as desired.
4. Under **Local Multilingual ONNX Embedding Model**:
   - Click **Download / Verify Local Model Now** to pre-download `Xenova/multilingual-e5-small` (~118 MB quantized ONNX + tokenizer), **or** browse to a custom local folder containing `model.onnx` / `model_quantized.onnx` and `tokenizer.json`.
   - *(If skipped, the model downloads automatically the first time you create a Knowledge Base or run a search.)*
5. Click **Save All Settings**.

---

## Step 3: Create a Knowledge Base (`NewKnowledgeBase`)

1. Navigate to **Knowledge Bases** and click **NewKnowledgeBase**.
2. Fill in:
   - **Display Name:** Friendly title shown in the UI and returned to MCP agents (e.g., `Backend Architecture`).
   - **SQL Server Database Name:** Exact SQL Server database name to create or reuse (e.g., `kb_backend_arch`). Validated against SQL identifier rules.
   - **Description:** Concise summary of the knowledge scope—AI agents inspect this description via `list_knowledge_bases` to decide which KB to query.
3. Click **Add .md Files** or **Add Folder**, or drag and drop `.md` / `.markdown` files/folders directly onto the dialog.
4. Click **Create & Vectorize**. The app will:
   - Ensure the ONNX embedding model is loaded.
   - Create the SQL Server 2026 database and `dbo.KnowledgeChunks` table.
   - Split Markdown into heading-aware chunks (without saving file names or paths).
   - Generate `384`-dimensional bilingual (English + Persian) embeddings and store them in SQL Server 2026.

---

## Step 4: Manage Knowledge Bases

On each Knowledge Base card in **Knowledge Bases**, you can:

- **Toggle Active / Disabled:** Instantly enables or disables that KB for all MCP endpoints without deleting data.
- **Toggle IP Shared / Local Only:** Controls whether that specific KB can be queried over the Network Adapter IP selected in Settings (`http://{SelectedIp}:{Port}/mcp/kb/{slug}`).
- **Copy URL / Copy IP URL:** Copies the dedicated localhost or network per-KB MCP endpoint.
- **Add .md:** Append additional Markdown documents to the same Knowledge Base.
- **Search:** Jump straight to the Search Playground pre-filtered to that KB.
- **Edit Info:** Update the Display Name and Description.
- **Clear Chunks:** Truncate `dbo.KnowledgeChunks` while keeping the SQL Server database intact.
- **Delete:** Remove the KB from the SQLite registry, with an optional checkbox to **Also DROP the SQL Server 2026 database permanently**.
- **Sync Counts:** Re-queries SQL Server 2026 to synchronize displayed chunk counts.

---

## Step 5: Test Queries in Search Playground

1. Open **Search Playground**.
2. Choose either **All Active Knowledge Bases** or a specific Knowledge Base from the dropdown.
3. Adjust **Top K Results** (1–20).
4. Enter a question in **English or Persian** and press `Enter` or click **Search**.
5. Review the returned chunks, section paths, and cosine similarity percentages.

---

## Step 6: Connect AI Agents via MCP

Ensure the status bar at the bottom shows **MCP Running on port 5150** (or click **Start MCP**). You can verify the server at any time in a browser or terminal via:

```text
http://localhost:5150/health
```

### Method 1: Master MCP URL (All Active Knowledge Bases)

Give your AI agent/client one URL so it can dynamically discover and query every Knowledge Base currently toggled **Active**:

- **URL:** `http://localhost:5150/mcp`
- **Exposed Tools:**
  - `list_knowledge_bases` — Lists all active KBs, their slugs, descriptions, and chunk counts.
  - `search_knowledge_base` — Searches a specific active KB (`kb_identifier`, `query`, `top_k`).
  - `search_all_knowledge_bases` — Searches across all active KBs simultaneously (`query`, `top_k`).

Example MCP client JSON configuration:

```json
{
  "mcpServers": {
    "knowledge-master": {
      "type": "http",
      "url": "http://localhost:5150/mcp"
    }
  }
}
```

### Method 2: Dedicated Per-KB MCP URL (Specialized Agents & Optional Network IP Sharing)

Use a Knowledge Base's dedicated URL when you want a specialized agent to access **only** that specific Knowledge Base—either locally or (when **IP Shared** is enabled on that KB and a **Network Adapter IP** is selected in **Settings**) from another machine on your LAN/VPN:

- **Localhost URL:** `http://localhost:5150/mcp/kb/{slug}`
- **Network IP URL (when enabled):** `http://{SelectedAdapterIp}:5150/mcp/kb/{slug}`
- **Exposed Tools:**
  - `get_knowledge_base_info` — Returns the KB's description and chunk count.
  - `search_knowledge` — Performs vector search strictly within that KB (`query`, `top_k`).

> **Security Note:** Requests arriving on the Network Adapter IP to `/mcp` (Master) or `/health`, or to any KB without **IP Shared** enabled, are automatically rejected with `403 Forbidden`. You may also need to allow inbound TCP traffic on your configured MCP port in Windows Defender Firewall for external devices to connect.

Example MCP client JSON configuration:

```json
{
  "mcpServers": {
    "kb-backend-arch": {
      "type": "http",
      "url": "http://localhost:5150/mcp/kb/backend-architecture"
    }
  }
}
```

> **Tip:** Ready-to-copy URLs and JSON snippets for both methods—along with a live log of incoming agent tool calls—are always available on the **MCP & Logs** page.
