using System.Reflection;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.Protocol;
using WEN.Audio.SDK;
using WEN.Audio.Security;

namespace Integration;

/// <summary>
/// 方法登记一致性：GetPlatformInfo().SupportedMethods 必须与 Methods 常量一一对应，
/// 且每个被声明的方法都真的在 Host 的分发 switch 里有分支。
/// 这类漂移很隐蔽——能力协商看起来正常，实际调用才发现"声明了但没实现"。
/// </summary>
[Collection("Integration")]
public class MethodRegistryTests
{
    private readonly IntegrationHostFixture _fixture;

    public MethodRegistryTests(IntegrationHostFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>Methods 类中全部方法常量（按字符串值去重前的原始值）。</summary>
    private static IReadOnlyList<string> AllMethodConstants() =>
        typeof(Methods)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

    [Fact]
    public void Method_Constants_Have_No_Duplicates()
    {
        var names = AllMethodConstants();
        Assert.NotEmpty(names);

        var duplicates = names
            .GroupBy(n => n, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.True(duplicates.Count == 0,
            $"Methods has duplicate name values: {string.Join(", ", duplicates)}");
    }

    [Fact]
    public async Task SupportedMethods_Matches_Method_Constants()
    {
        await using var client = new PlatformClient(new SdkOptions
        {
            ApplicationId = $"test.methods-{Guid.CreateVersion7():N}",
            DisplayName = "Method Registry Test",
            Version = "1.2.0",
            Kind = ApplicationKind.ThirdParty,
            Capabilities = [Capability.Search],
            AutoStartHost = false,
            ConnectTimeoutMs = 3000,
        });
        await client.ConnectAsync();

        var info = await client.GetPlatformInfoAsync();
        var declared = AllMethodConstants().Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal);
        var supported = info.SupportedMethods.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal);

        Assert.Equal(declared, supported);
    }

    [Fact]
    public async Task Every_Method_With_Requirements_Is_Declared()
    {
        await using var client = new PlatformClient(new SdkOptions
        {
            ApplicationId = $"test.reqs-{Guid.CreateVersion7():N}",
            DisplayName = "Requirement Registry Test",
            Version = "1.2.0",
            Kind = ApplicationKind.ThirdParty,
            Capabilities = [Capability.Search],
            AutoStartHost = false,
            ConnectTimeoutMs = 3000,
        });
        await client.ConnectAsync();

        var info = await client.GetPlatformInfoAsync();
        var supported = info.SupportedMethods.ToHashSet(StringComparer.Ordinal);

        // 授权表里写了要求、却没登记为支持的方法：说明要么删表项，要么补方法
        var orphans = AuthorizationService.MethodsWithRequirements
            .Where(m => !supported.Contains(m))
            .ToList();

        Assert.True(orphans.Count == 0,
            $"Authorization requirements reference undeclared methods: {string.Join(", ", orphans)}");
    }

    [Fact]
    public async Task Every_Declared_Method_Is_Handled_By_Host()
    {
        await using var raw = new PipeTransport(PipeNames.V1);
        await raw.ConnectAsync(null, false, 3000);

        var registration = new ApplicationRegistration
        {
            ApplicationId = $"test.wiring-{Guid.CreateVersion7():N}",
            DisplayName = "Wiring Test",
            Version = "1.2.0",
            Kind = ApplicationKind.ThirdParty,
            Capabilities = Enum.GetValues<Capability>(),
            CapabilityDeclarations =
            [
                new CapabilityDeclaration { Name = CapabilityNames.PublishEvent },
                new CapabilityDeclaration { Name = CapabilityNames.TaskInitiator },
                new CapabilityDeclaration { Name = CapabilityNames.TaskExecutor },
            ],
        };

        var registered = await raw.CallAsync(
            Methods.RegisterApplication, JsonDefaults.ToObject(registration), CancellationToken.None);
        var token = registered?["token"]?.GetValue<string>();
        Assert.False(string.IsNullOrEmpty(token));

        var unwired = new List<string>();
        foreach (var method in AllMethodConstants().Distinct(StringComparer.Ordinal))
        {
            var parameters = new JsonObject { ["token"] = token };
            try
            {
                await raw.CallAsync(method, parameters, CancellationToken.None);
            }
            catch (PlatformCallException ex) when (ex.Code == ErrorCodes.MethodNotFound)
            {
                unwired.Add(method);
            }
            catch (PlatformCallException)
            {
                // 参数不全/无权限/找不到对象都属正常：说明方法确实被处理了
            }
        }

        Assert.True(unwired.Count == 0,
            $"Declared in SupportedMethods but not dispatched by Host: {string.Join(", ", unwired)}");
    }

    /// <summary>
    /// 文档里写出来的方法必须真实存在。
    ///
    /// 为什么需要这条：Method_Constants_Have_No_Duplicates 与
    /// Declared_Methods_Are_All_Dispatched 都只校验"常量 ↔ 分发"，
    /// 抓不到"文档承诺了一个根本没有常量的方法"——SetAssetFileState 就是这么漏了一个版本。
    /// </summary>
    [Fact]
    public void ApiReference_Documented_Methods_Are_All_Declared()
    {
        var docPath = FindRepositoryFile(Path.Combine("docs", "Spec", "api-reference.md"));
        Assert.True(docPath is not null, "cannot locate docs/Spec/api-reference.md from test output directory");

        var declared = AllMethodConstants().ToHashSet(StringComparer.Ordinal);
        var rowPattern = new Regex(@"^\|\s*`([A-Z][A-Za-z0-9]+)`\s*\|", RegexOptions.Compiled);

        var documented = File.ReadLines(docPath!)
            .Select(line => rowPattern.Match(line.Trim()))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(documented);

        var missing = documented.Where(name => !declared.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            $"Documented in docs/Spec/api-reference.md but not declared in Methods: {string.Join(", ", missing)}");
    }

    /// <summary>从测试输出目录向上找仓库根（bin/Debug/net10.0-windows/... 逐级回溯）。</summary>
    private static string? FindRepositoryFile(string relativePath)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
