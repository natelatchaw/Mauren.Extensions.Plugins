using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mauren.Extensions.Plugins.Debugging;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginDebugSiteTests
{
    private const String DebugPluginSource = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Routing;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class DebugSamplePlugin : ITestPlugin
        {
            public string Name => "DebugSamplePlugin";
        }

        public sealed class DebugSampleStartup
        {
            public void MapEndpoints(IEndpointRouteBuilder endpoints)
            {
                endpoints.MapGet("/plugin/debug-hello", () => "HelloFromDebugSite");
            }
        }
        """;

    private const String EmptyPluginSource = """
        public sealed class NotAPlugin
        {
            public string Value => "Nothing";
        }
        """;

    [TestMethod]
    public async Task DebugSite_LoadsPlugin_MapsEndpoints_AndExposesDebugApi()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(DebugPluginSource, assemblyName: "DebugSiteSample");

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.AddPluginDebugSite<ITestPlugin>(options =>
        {
            options.PluginAssemblyPath = compiled.DllPath;
        });

        await using WebApplication app = builder.Build();
        app.UseAntiforgery();
        app.MapPluginDebugSite<ITestPlugin>();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();

        // Plugin Minimal API endpoint is reachable.
        HttpResponseMessage pluginResponse = await client.GetAsync("/plugin/debug-hello");
        Assert.AreEqual(HttpStatusCode.OK, pluginResponse.StatusCode);
        Assert.AreEqual("HelloFromDebugSite", await pluginResponse.Content.ReadAsStringAsync());

        // /_debug/info reports contract, discovered type, and mapped route.
        using JsonDocument info = await client.GetFromJsonAsync<JsonDocument>("/_debug/info")
            ?? throw new AssertFailedException("Expected JSON payload from /_debug/info.");
        JsonElement root = info.RootElement;
        Assert.AreEqual(nameof(ITestPlugin), root.GetProperty("contractName").GetString());
        Assert.IsNull(root.GetProperty("lastError").GetString());
        Assert.AreEqual(1, root.GetProperty("loadedPluginCount").GetInt32());

        String[] discoveredTypes = root.GetProperty("discoveredTypes")
            .EnumerateArray()
            .Select(element => element.GetString() ?? String.Empty)
            .ToArray();
        CollectionAssert.Contains(discoveredTypes, "DebugSamplePlugin");

        String[] routes = root.GetProperty("routes")
            .EnumerateArray()
            .Select(element => element.GetString() ?? String.Empty)
            .ToArray();
        CollectionAssert.Contains(routes, "/plugin/debug-hello");

        // Reload tracks the previous ALC for GC checking.
        HttpResponseMessage reloadResponse = await client.PostAsync("/_debug/reload", content: null);
        Assert.AreEqual(HttpStatusCode.OK, reloadResponse.StatusCode);
        PluginDebugSiteInfo? reloaded = await reloadResponse.Content.ReadFromJsonAsync<PluginDebugSiteInfo>();
        Assert.IsNotNull(reloaded);
        Assert.AreEqual(1, reloaded.TrackedUnloadedContexts);
        Assert.IsNull(reloaded.LastError);

        // GC check endpoint runs cleanly and returns tracked counts.
        HttpResponseMessage gcResponse = await client.PostAsync("/_debug/gc-check", content: null);
        Assert.AreEqual(HttpStatusCode.OK, gcResponse.StatusCode);
        PluginDebugGcCheckResult? gcResult = await gcResponse.Content.ReadFromJsonAsync<PluginDebugGcCheckResult>();
        Assert.IsNotNull(gcResult);
        Assert.AreEqual(1, gcResult.TotalTracked);
        Assert.AreEqual(gcResult.TotalTracked, gcResult.Collected + gcResult.StillAlive);
    }

    [TestMethod]
    public async Task DebugSite_PluginWithNoContractImplementation_ReportsLastError()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(EmptyPluginSource, assemblyName: "DebugSiteEmpty");

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.AddPluginDebugSite<ITestPlugin>(options =>
        {
            options.PluginAssemblyPath = compiled.DllPath;
        });

        await using WebApplication app = builder.Build();
        app.UseAntiforgery();
        app.MapPluginDebugSite<ITestPlugin>();

        InvalidOperationException exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => app.StartAsync());
        StringAssert.Contains(exception.Message, nameof(ITestPlugin));

        PluginDebugSiteState state = app.Services.GetRequiredService<PluginDebugSiteState>();
        Assert.IsNotNull(state.LastError);
        StringAssert.Contains(state.LastError, nameof(ITestPlugin));
    }

    [TestMethod]
    public async Task DebugSiteTargets_GenerateEntryPoint_PreservesSemicolons()
    {
        String targetsPath = FindDebuggingTargetsPath();
        String tempDirectory = Path.Combine(Path.GetTempPath(), $"plugin-debug-targets-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);

        try
        {
            const String contractName = "Discord.Interactions.IModuleBase";
            String projectPath = Path.Combine(tempDirectory, "test.proj");
            String intermediatePath = Path.Combine(tempDirectory, "obj") + Path.DirectorySeparatorChar;
            String projectXml = $"""
                <Project DefaultTargets="_PluginDebugSiteGenerateEntryPoint">
                  <PropertyGroup>
                    <PluginDebugSiteEnabled>true</PluginDebugSiteEnabled>
                    <PluginDebugContract>{contractName}</PluginDebugContract>
                    <IntermediateOutputPath>{intermediatePath}</IntermediateOutputPath>
                  </PropertyGroup>
                  <Import Project="{targetsPath}" />
                </Project>
                """;
            await File.WriteAllTextAsync(projectPath, projectXml);

            ProcessStartInfo startInfo = new("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("msbuild");
            startInfo.ArgumentList.Add(projectPath);
            startInfo.ArgumentList.Add("-nologo");
            startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

            using Process process = Process.Start(startInfo)
                ?? throw new AssertFailedException("Failed to start dotnet msbuild.");
            String stdout = await process.StandardOutput.ReadToEndAsync();
            String stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.AreEqual(0, process.ExitCode, $"dotnet msbuild failed.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");

            String generatedPath = Path.Combine(intermediatePath, "PluginDebugSite.g.cs");
            Assert.IsTrue(File.Exists(generatedPath), $"Expected generated file at '{generatedPath}'.");

            String generated = await File.ReadAllTextAsync(generatedPath);
            StringAssert.Contains(generated, "using Microsoft.AspNetCore.Builder;");
            StringAssert.Contains(
                generated,
                $"await WebApplication.CreateBuilder(args).BuildPluginDebugSite<{contractName}>().RunAsync();");
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    private static String FindDebuggingTargetsPath()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            String candidate = Path.Combine(
                current.FullName,
                "src",
                "Mauren.Extensions.Plugins.Debugging",
                "build",
                "Mauren.Extensions.Plugins.Debugging.targets");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException("Could not locate Mauren.Extensions.Plugins.Debugging.targets.");
    }
}
