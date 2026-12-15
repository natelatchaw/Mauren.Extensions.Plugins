using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using System.Reflection;

namespace Mauren.Extensions.Plugins.Tests.Infrastructure;

/// <summary>
/// Compiles C# plugin source code into physical DLLs inside an isolated temporary directory
/// for testing <see cref="IPluginLoader"/>, hosting, and endpoint integrations.
/// </summary>
internal sealed class TestPluginWorkspace : IDisposable
{
    private static readonly Lazy<IReadOnlyList<MetadataReference>> SharedReferences = new(LoadMetadataReferences);

    public String RootPath { get; }

    public TestPluginWorkspace()
    {
        RootPath = Path.Combine(Path.GetTempPath(), "MaurenPluginsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(RootPath);
    }

    /// <summary>
    /// Creates a <see cref="PhysicalFileProvider"/> rooted at <see cref="RootPath"/>.
    /// </summary>
    public PhysicalFileProvider CreateFileProvider() => new(RootPath);

    /// <summary>
    /// Compiles <paramref name="sourceCode"/> into a physical DLL inside a subdirectory of <see cref="RootPath"/>.
    /// </summary>
    public CompiledPlugin CompilePlugin(
        String sourceCode,
        String? subdirectory = null,
        String? assemblyName = null,
        Boolean writeDepsJson = false,
        IEnumerable<String>? extraReferencePaths = null,
        Boolean emitPdb = false)
    {
        String dirName = subdirectory ?? $"Plugin_{Guid.NewGuid():N}";
        String asmName = assemblyName ?? $"TestPlugin_{Guid.NewGuid():N}";
        String outputDir = Path.Combine(RootPath, dirName);
        Directory.CreateDirectory(outputDir);

        String dllPath = Path.Combine(outputDir, $"{asmName}.dll");
        CompileToPath(sourceCode, asmName, dllPath, extraReferencePaths, emitPdb);

        if (writeDepsJson)
        {
            String depsPath = Path.Combine(outputDir, $"{asmName}.deps.json");
            String depsJson = $$"""
                {
                  "runtimeTarget": {
                    "name": ".NETCoreApp,Version=v11.0",
                    "signature": ""
                  },
                  "compilationOptions": {},
                  "targets": {
                    ".NETCoreApp,Version=v11.0": {
                      "{{asmName}}/1.0.0": {
                        "runtime": {
                          "{{asmName}}.dll": {}
                        }
                      }
                    }
                  },
                  "libraries": {
                    "{{asmName}}/1.0.0": {
                      "type": "project",
                      "serviceable": false,
                      "sha512": ""
                    }
                  }
                }
                """;
            File.WriteAllText(depsPath, depsJson);
        }

        return new CompiledPlugin(dirName, asmName, dllPath);
    }

    /// <summary>
    /// Compiles <paramref name="sourceCode"/> directly to the specified <paramref name="outputDllPath"/>.
    /// </summary>
    public static void CompileToPath(
        String sourceCode,
        String assemblyName,
        String outputDllPath,
        IEnumerable<String>? extraReferencePaths = null,
        Boolean emitPdb = false)
    {
        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(
            sourceCode,
            new CSharpParseOptions(LanguageVersion.Preview));

        List<MetadataReference> references = [.. SharedReferences.Value];
        if (extraReferencePaths is not null)
        {
            foreach (String referencePath in extraReferencePaths)
            {
                references.Add(MetadataReference.CreateFromFile(referencePath));
            }
        }

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: assemblyName,
            syntaxTrees: [syntaxTree],
            references: references,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        EmitResult emitResult;
        if (emitPdb)
        {
            using FileStream peStream = File.Create(outputDllPath);
            using FileStream pdbStream = File.Create(Path.ChangeExtension(outputDllPath, ".pdb"));
            emitResult = compilation.Emit(
                peStream,
                pdbStream,
                options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        }
        else
        {
            emitResult = compilation.Emit(outputDllPath);
        }

        if (emitResult.Success is false)
        {
            String diagnostics = String.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.ToString()));

            throw new InvalidOperationException($"Failed to compile test plugin '{assemblyName}':{Environment.NewLine}{diagnostics}");
        }
    }

    /// <summary>
    /// Writes an arbitrary non-assembly file with a <c>.dll</c> extension to test invalid assembly handling.
    /// </summary>
    public String WriteInvalidDll(String subdirectory, String fileName)
    {
        String outputDir = Path.Combine(RootPath, subdirectory);
        Directory.CreateDirectory(outputDir);
        String fullPath = Path.Combine(outputDir, fileName);
        File.WriteAllText(fullPath, "this is not a valid PE assembly");
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
        catch
        {
            // Collectible ALCs on Windows may still hold file handles until GC runs.
        }
    }

    private static IReadOnlyList<MetadataReference> LoadMetadataReferences()
    {
        HashSet<String> paths = new(StringComparer.OrdinalIgnoreCase);

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is String tpa)
        {
            foreach (String path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(path))
                {
                    paths.Add(path);
                }
            }
        }

        Assembly[] extraAssemblies =
        [
            typeof(TestPluginWorkspace).Assembly,
            typeof(IPluginLoader).Assembly,
            typeof(PluginLoaderOptions).Assembly,
            typeof(PluginHostingServiceCollectionExtensions).Assembly,
            typeof(AspNetCore.PluginEndpointOptions).Assembly,
        ];

        foreach (Assembly assembly in extraAssemblies)
        {
            if (String.IsNullOrEmpty(assembly.Location) is false && File.Exists(assembly.Location))
            {
                paths.Add(assembly.Location);
            }
        }

        return paths
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
    }
}

/// <summary>
/// Metadata for a compiled test plugin on disk.
/// </summary>
internal sealed record CompiledPlugin(String Subdirectory, String AssemblyName, String DllPath)
{
    public String RelativePath => Path.Combine(Subdirectory, $"{AssemblyName}.dll");
}
