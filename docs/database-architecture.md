# Database Architecture

**McpKnowledgeStudio** uses a two-tier persistence model:

1. **Local SQLite Registry (`mcpmanager.db`)** for application settings and Knowledge Base catalog metadata.
2. **SQL Server 2026 Vector Databases** (one isolated database per Knowledge Base) for storing descriptive Markdown chunks and native `VECTOR(384)` embeddings.

---

## 1. Local SQLite Registry (`SqliteRegistryService`)

Location on Windows:
```text
%LocalAppData%\MCPManager\mcpmanager.db
```

Managed by `MCPManager.Core.Services.SqliteRegistryService`.

### `Settings` Table

Key-value store holding persistent configuration (`AppSettings`):

| Column | Type | Notes |
| --- | --- | --- |
| `Key` | `TEXT PRIMARY KEY` | Setting property name |
| `Value` | `TEXT NOT NULL` | Serialized string value |

Stored keys include:
- `SqlServerHost`, `SqlServerPort`, `SqlAuthMode` (`Windows` or `SqlLogin`), `SqlUsername`, `SqlPassword`, `TrustServerCertificate`
- `McpPort` (default `5150`), `NetworkBindIp` (optional NIC IPv4 for per-KB IP sharing), `AutoStartMcpServer`, `MinimizeToTrayOnClose`
- `CustomModelDirectory`, `DefaultTopK` (default `5`), `UseDarkTheme`

> **Secret Protection:** On Windows, `SqlPassword` is encrypted using `System.Security.Cryptography.ProtectedData` (`DataProtectionScope.CurrentUser`) and stored with a `dpapi:` prefix before writing to SQLite.

### `KnowledgeBases` Table

Catalog of all managed Knowledge Bases:

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | `INTEGER PRIMARY KEY AUTOINCREMENT` | Internal registry ID |
| `Name` | `TEXT NOT NULL` | Human-friendly display name |
| `Slug` | `TEXT NOT NULL UNIQUE` | URL-safe slug used in `/mcp/kb/{slug}` |
| `DatabaseName` | `TEXT NOT NULL UNIQUE` | Target SQL Server 2026 database name |
| `Description` | `TEXT NOT NULL` | Scope description exposed to MCP agents |
| `IsActive` | `INTEGER NOT NULL DEFAULT 1` | `1` = active for MCP queries, `0` = disabled |
| `ExposeViaIp` | `INTEGER NOT NULL DEFAULT 0` | `1` = allow access over the bound NIC IP (`/mcp/kb/{slug}` only), `0` = localhost only |
| `ChunkCount` | `INTEGER NOT NULL DEFAULT 0` | Cached count of stored chunks |
| `CreatedAt` | `TEXT NOT NULL` | ISO-8601 UTC timestamp |
| `UpdatedAt` | `TEXT NOT NULL` | ISO-8601 UTC timestamp |

---

## 2. SQL Server 2026 Vector Databases (`SqlServerVectorService`)

Each Knowledge Base gets its own dedicated SQL Server 2026 database whose name is chosen by the user and validated by `SqlIdentifierHelper.ValidateDatabaseName`.

### Design Principle: Source-Agnostic Descriptive Storage

Source file names, local directory paths, and file metadata are **intentionally not stored**. Only the extracted Markdown section hierarchy (`SectionContext`), chunk text (`Content`), and the `384`-dimensional semantic embedding (`Embedding`) are persisted.

### `dbo.KnowledgeChunks` Table

Created automatically inside each Knowledge Base database:

```sql
CREATE TABLE dbo.KnowledgeChunks (
    Id BIGINT IDENTITY(1,1) PRIMARY KEY,
    SectionContext NVARCHAR(500) NULL,
    Content NVARCHAR(MAX) NOT NULL,
    Embedding VECTOR(384) NOT NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
```

### Vector Insertion

Embeddings (`float[384]`) are serialized as compact JSON arrays (`[0.0123,-0.0456,...]`) and explicitly cast to `VECTOR(384)` inside a SQL transaction:

```sql
INSERT INTO dbo.KnowledgeChunks (SectionContext, Content, Embedding)
VALUES (@section, @content, CAST(@embedding AS VECTOR(384)));
```

### Native Cosine Similarity Search

Queries use SQL Server 2026's native `VECTOR_DISTANCE` function:

```sql
SELECT TOP (@topK)
    Id,
    SectionContext,
    Content,
    VECTOR_DISTANCE('cosine', Embedding, CAST(@queryVec AS VECTOR(384))) AS Distance
FROM dbo.KnowledgeChunks
ORDER BY Distance ASC;
```

In `MCPManager.Core.Models.SearchResult`, cosine distance is mapped to a display-friendly similarity score via:

```csharp
double SimilarityScore => Math.Clamp(1.0 - Distance, 0.0, 1.0);
```

### Multi-KB Search Aggregation

When querying the Master MCP endpoint (`search_all_knowledge_bases`) or searching **All Active Knowledge Bases** in the Search Playground, `KnowledgeBaseCoordinator.SearchAllActiveAsync` executes vector queries in parallel across every active database, merges the result sets, sorts by ascending cosine `Distance`, and returns the global `TOP K`.

### Lifecycle & Cleanup

- **Clear Chunks:** Executes `TRUNCATE TABLE dbo.KnowledgeChunks;` while keeping the database and registry entry intact.
- **Delete Knowledge Base:**
  - Registry-only removal deletes the row from SQLite `KnowledgeBases` and preserves the SQL Server database.
  - Full deletion executes:
    ```sql
    ALTER DATABASE [<DbName>] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE [<DbName>];
    ```
