using ModelContextProtocol.Client;
using Xunit;

namespace GroupDocs.Total.Mcp.IntegrationTests.Fixtures;

/// Boots the published GroupDocs.Total.Mcp NuGet via `dnx` as a child process - or a locally
/// built server DLL when `MCP_SERVER_DLL` is set - wires an MCP stdio client, and seeds a
/// temporary storage folder with sample documents. Shared across all tests in the same xUnit
/// collection.
public sealed class McpServerFixture : IAsyncLifetime
{
    public string StoragePath { get; } = Path.Combine(
        Path.GetTempPath(),
        $"gdtotal-mcp-it-{Guid.NewGuid():N}");

    public string PackageVersionUnderTest => PackageVersion.Value;

    /// Points the suite at a locally built server DLL instead of the published NuGet.
    /// Set it to run these tests before a release is published - same tests, same protocol,
    /// against the build on disk. Total is Docker-first (its package is over NuGet's 250 MB
    /// limit), so without this channel the suite could not run before the image exists.
    public const string LocalServerVariable = "MCP_SERVER_DLL";

    /// Which channel the server came from - "local" or "dnx". Named in failures so a red
    /// test never leaves you guessing which artifact was exercised.
    public string Channel { get; private set; } = "dnx";

    public McpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(StoragePath);
        SampleDocuments.WriteAll(StoragePath);
        SampleDocuments.CopyRealSamples(StoragePath, SampleDocuments.ResolveSourceSampleDocs());

        var launch = ResolveLaunch();

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "groupdocs-total-mcp",
            Command = launch.Command,
            Arguments = launch.Arguments,
            WorkingDirectory = StoragePath,
            EnvironmentVariables = BuildServerEnv(),
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        Client = await McpClient.CreateAsync(transport, cancellationToken: cts.Token);
    }

    private (string Command, string[] Arguments) ResolveLaunch()
    {
        var localDll = Environment.GetEnvironmentVariable(LocalServerVariable);
        if (!string.IsNullOrWhiteSpace(localDll))
        {
            if (!File.Exists(localDll))
                throw new InvalidOperationException(
                    $"{LocalServerVariable} is set to '{localDll}', but no such file exists. Build the " +
                    "server project first, or unset the variable to test the published package.");

            Channel = "local";
            return (CommandResolver.Resolve("dotnet"), [localDll]);
        }

        // dnx has no `@latest` literal — to get the latest stable, omit the `@<version>` entirely.
        Channel = "dnx";
        var packageSpec = PackageVersion.IsLatest
            ? "GroupDocs.Total.Mcp"
            : $"GroupDocs.Total.Mcp@{PackageVersion.Value}";
        return (CommandResolver.Resolve("dnx"), [packageSpec, "--yes"]);
    }

    private Dictionary<string, string?> BuildServerEnv()
    {
        var env = new Dictionary<string, string?>
        {
            ["GROUPDOCS_MCP_STORAGE_PATH"] = StoragePath,
            ["DOTNET_NOLOGO"] = "true",
        };

        // Forward license path if present — enables licensed-mode tests in CI.
        var licensePath = Environment.GetEnvironmentVariable("GROUPDOCS_LICENSE_PATH");
        if (!string.IsNullOrEmpty(licensePath))
            env["GROUPDOCS_LICENSE_PATH"] = licensePath;

        // Metered keys (26.9.0+): forwarded only when BOTH are present. One alone exercises the
        // server's half-configured fallback, not metered licensing.
        var meteredPublic = Environment.GetEnvironmentVariable("GROUPDOCS_METERED_PUBLIC_KEY");
        var meteredPrivate = Environment.GetEnvironmentVariable("GROUPDOCS_METERED_PRIVATE_KEY");
        if (!string.IsNullOrWhiteSpace(meteredPublic) && !string.IsNullOrWhiteSpace(meteredPrivate))
        {
            env["GROUPDOCS_METERED_PUBLIC_KEY"] = meteredPublic;
            env["GROUPDOCS_METERED_PRIVATE_KEY"] = meteredPrivate;
        }

        return env;
    }

    public async Task DisposeAsync()
    {
        try
        {
            if (Client is not null)
                await Client.DisposeAsync();
        }
        catch
        {
            // Swallow disposal errors — we don't want them to mask test failures.
        }

        try
        {
            if (Directory.Exists(StoragePath))
                Directory.Delete(StoragePath, recursive: true);
        }
        catch
        {
            // Best-effort cleanup on Windows where handles may linger briefly.
        }
    }
}

[CollectionDefinition(Name)]
public sealed class McpServerCollection : ICollectionFixture<McpServerFixture>
{
    public const string Name = "mcp-server";
}
