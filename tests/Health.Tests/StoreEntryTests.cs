using System.Text.Json;

namespace Health.Tests;

/// <summary>What the app's container may do as the store installs it: nothing beyond running the app.</summary>
public sealed class StoreEntryTests
{
    private static string Compose()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "store", "install.json"))) folder = folder.Parent;
        Assert.NotNull(folder);
        using var entry = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder.FullName, "store", "install.json")));
        return entry.RootElement.GetProperty("compose").GetString()!;
    }

    [Fact]
    public void The_container_holds_no_capability_and_gains_none()
    {
        var compose = Compose();
        Assert.Contains("    cap_drop:\n      - ALL\n", compose);
        Assert.Contains("    security_opt:\n      - no-new-privileges:true\n", compose);
        Assert.DoesNotContain("cap_add", compose);
    }
}
