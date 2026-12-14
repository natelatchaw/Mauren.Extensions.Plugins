using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Tests.Infrastructure;

internal static class TestPluginSources
{
    public const String SimplePlugin = """
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class SimplePlugin : ITestPlugin
        {
            public string Name => "Simple";
        }
        """;

    public const String SecondaryPlugin = """
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class SecondaryPlugin : ISecondaryTestPlugin
        {
            public string Tag => "Secondary";
        }
        """;
}

internal sealed class InMemoryFileInfo(String name, Byte[] bytes) : IFileInfo
{
    public Boolean Exists => true;
    public Int64 Length => bytes.Length;
    public String? PhysicalPath => null;
    public String Name => name;
    public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
    public Boolean IsDirectory => false;
    public Stream CreateReadStream() => new MemoryStream(bytes, writable: false);
}
