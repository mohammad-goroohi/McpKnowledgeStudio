using MCPManager.Core.Utilities;

namespace MCPManager.Tests;

public class SqlIdentifierHelperTests
{
    [Theory]
    [InlineData("kb_backend_docs", true)]
    [InlineData("MyKnowledgeBase2026", true)]
    [InlineData("_internal_kb", true)]
    [InlineData("", false)]
    [InlineData("master", false)]
    [InlineData("tempdb", false)]
    [InlineData("123invalid", false)]
    [InlineData("bad;drop table", false)]
    public void ValidateDatabaseName_BehavesCorrectly(string dbName, bool expectedValid)
    {
        var (isValid, _) = SqlIdentifierHelper.ValidateDatabaseName(dbName);
        Assert.Equal(expectedValid, isValid);
    }

    [Fact]
    public void CreateSlug_HandlesAsciiAndNonAsciiInputs()
    {
        Assert.Equal("backend-docs-v2", SqlIdentifierHelper.CreateSlug("Backend_Docs V2"));
        var persianSlug = SqlIdentifierHelper.CreateSlug("مستندات فارسی");
        Assert.StartsWith("kb-", persianSlug);
        Assert.True(persianSlug.Length > 5);
    }
}
