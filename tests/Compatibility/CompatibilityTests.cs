using Microsoft.Data.Sqlite;
using WEN.Audio.Contracts;
using WEN.Audio.Protocol;

namespace Compatibility;

/// <summary>版本兼容矩阵测试（ADR-010）。</summary>
public class CompatibilityTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"wen-cmp-{Guid.CreateVersion7():N}");

    public void Dispose()
    {
        // 不清连接池，目录里的 .db 仍被占用，删除必然失败。
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData("1.0", true)]
    [InlineData("1.5", true)]
    [InlineData("0.9", false)]
    [InlineData("2.0", false)]
    public async Task CheckCompatibility_MajorVersionRules(string clientVersion, bool expected)
    {
        await using var db = new WEN.Audio.Storage.PlatformDatabase(
            WEN.Audio.Storage.StorageOptions.ForDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"))));
        var services = new PlatformServices(
            db,
            new WEN.Audio.Security.ApplicationRegistry(db),
            new WEN.Audio.Events.EventDispatcher(db));

        var result = services.CheckCompatibility(clientVersion);
        Assert.Equal(expected, result.Compatible);
    }

    [Fact]
    public async Task PlatformInfo_Reports_MinClientProtocol()
    {
        await using var db = new WEN.Audio.Storage.PlatformDatabase(
            WEN.Audio.Storage.StorageOptions.ForDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"))));
        var services = new PlatformServices(
            db,
            new WEN.Audio.Security.ApplicationRegistry(db),
            new WEN.Audio.Events.EventDispatcher(db));

        var info = services.GetPlatformInfo();
        Assert.Equal(ProtocolVersions.Current, info.ProtocolVersion);
        Assert.Equal("1.0", info.MinClientProtocolVersion);
        Assert.Contains(Methods.SubscribeEvents, info.SupportedMethods);
        Assert.Contains(Methods.CompleteTask, info.SupportedMethods);
        Assert.Contains(Methods.PublishDomainEvent, info.SupportedMethods);
        Assert.Contains(ProtocolFeatures.DomainEvents, info.ProtocolFeatures);
    }
}
