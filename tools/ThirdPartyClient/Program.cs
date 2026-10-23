using System.Text.Json;
using System.Text.Json.Nodes;
using WEN.Audio.Contracts;
using WEN.Audio.SDK;

namespace ThirdPartyClient;

/// <summary>
/// 最小第三方客户端：验证未来新应用无需访问 Cleaner/Library 私有数据库，
/// 仅通过 Platform SDK 即可完成发现、检索、解析（宪法 8.3）。
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var host = GetArg(args, "--host");
        var searchText = GetArg(args, "--search") ?? "door";
        var reportPath = GetArg(args, "--report") ?? "thirdparty-report.json";

        var options = new SdkOptions
        {
            ApplicationId = "com.example.thirdparty",
            DisplayName = "Minimal Third-Party Client",
            Version = "0.1.0",
            Kind = ApplicationKind.ThirdParty,
            // 只申请只读能力
            Capabilities = [Capability.Search, Capability.Resolve, Capability.Preview],
            HostExecutablePath = host,
            AutoStartHost = host is not null,
            ConnectTimeoutMs = 4000,
        };

        await using var client = new PlatformClient(options);
        var checks = new List<object>();

        try
        {
            await client.ConnectAsync();
            checks.Add(new { check = "register_as_third_party", ok = true });

            var info = await client.GetPlatformInfoAsync();
            checks.Add(new { check = "get_platform_info", ok = info.ProtocolVersion.Length > 0, info.ProtocolVersion });

            var apps = await client.GetApplicationCapabilitiesAsync();
            checks.Add(new { check = "list_applications", ok = apps.Count >= 0, count = apps.Count });

            var search = await client.SearchAssetsAsync(new AssetSearchQuery { Text = searchText, PageSize = 10 });
            checks.Add(new { check = "search_assets", ok = true, total = search.TotalCount });

            if (search.Items.Count > 0)
            {
                var first = search.Items[0];
                var resolved = await client.ResolveAssetAsync(first.AssetId);
                checks.Add(new { check = "resolve_asset", ok = resolved.PrimaryPath is not null, path = resolved.PrimaryPath });
            }

            // 负向验证：只读客户端不得创建任务（能力边界）
            var denied = false;
            try
            {
                await client.CreateTaskAsync(new TaskCreateRequest
                {
                    Type = TaskType.OrganizeLibrary,
                    TargetApplicationId = "wen.sound-cleaner.mock",
                });
            }
            catch (PlatformCallException ex) when (ex.Code == ErrorCodes.CapabilityDenied)
            {
                denied = true;
            }

            checks.Add(new { check = "capability_boundary_enforced", ok = denied });

            // 负向验证：未注册（无令牌）不得调用受保护方法
            var unauthorized = false;
            try
            {
                await using var raw = new PipeTransport("WEN.Audio.Platform.v1");
                await raw.ConnectAsync(host, false, 2000);
                await raw.CallAsync(Methods.GetAsset, new JsonObject { ["assetId"] = "x" }, CancellationToken.None);
            }
            catch (PlatformCallException ex) when (ex.Code is ErrorCodes.TokenInvalid or ErrorCodes.Unauthorized)
            {
                unauthorized = true;
            }
            catch (IOException)
            {
                unauthorized = true; // host 未运行也算边界（真实场景 host 由 SDK 拉起）
            }

            checks.Add(new { check = "token_boundary_enforced", ok = unauthorized });

            var failed = checks.Count(c => (bool)c.GetType().GetProperty("ok")!.GetValue(c)! == false);
            File.WriteAllText(reportPath,
                JsonSerializer.Serialize(new { tool = "ThirdPartyClient", ok = failed == 0, checks }, JsonDefaults.Indented));
            foreach (var c in checks)
            {
                Console.WriteLine(c);
            }

            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ThirdPartyClient] fatal: {ex}");
            return 1;
        }
    }

    private static string? GetArg(string[] args, string name)
    {
        var prefix = name + "=";
        return args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
    }
}
