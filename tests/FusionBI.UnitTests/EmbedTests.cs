using FusionBI.Application.Settings;
using FusionBI.Domain.Settings;

namespace FusionBI.UnitTests;

public class EmbedTests
{
    [Fact]
    public void Keys_are_random_and_only_the_hash_is_kept()
    {
        var (key1, hash1, prefix1) = EmbedKeys.Generate();
        var (key2, _, _) = EmbedKeys.Generate();
        Assert.False(key1 == key2);
        Assert.StartsWith("fbk_", key1);
        Assert.Equal(key1[..10], prefix1);
        Assert.DoesNotContain(key1, hash1);

        var app = new EmbedApp { KeyHash = hash1 };
        Assert.True(EmbedKeys.Matches(app, key1));
        Assert.False(EmbedKeys.Matches(app, key2));
        Assert.False(EmbedKeys.Matches(new EmbedApp(), key1)); // 沒有金鑰的系統永遠不符
    }

    [Fact]
    public void Settings_and_apps_are_validated()
    {
        Assert.Empty(EmbedKeys.Validate(new EmbedSettings()));
        var bad = string.Join("\n", EmbedKeys.Validate(new EmbedSettings { IdleMinutes = 1, MaxHours = -1, PublicBaseUrl = "bi.company.com" }));
        Assert.Contains("閒置失效", bad);
        Assert.Contains("最長時間", bad);
        Assert.Contains("對外網址", bad);

        Assert.Empty(EmbedKeys.Validate(new EmbedApp { Name = "ERP", AllowedCallers = ["10.0.0.5", "10.1.0.0/16", "erp.company.com", "::1"], AllowedOrigins = ["https://erp.company.com"] }));
        var app = string.Join("\n", EmbedKeys.Validate(new EmbedApp { Name = "", TokenSeconds = 5, AllowedCallers = ["http://erp.company.com/api"], AllowedOrigins = ["https://erp.company.com/path"] }));
        Assert.Contains("系統名稱", app);
        Assert.Contains("token 有效時間", app);
        Assert.Contains("不是位址", app);
        Assert.Contains("後面不要加路徑", app);
    }

    [Fact]
    public void Caller_addresses_match_ip_range_and_resolved_hosts()
    {
        static System.Net.IPAddress ip(string s) => System.Net.IPAddress.Parse(s);
        Assert.True(CallerAddress.Matches("10.0.0.5", ip("10.0.0.5")));
        Assert.True(CallerAddress.Matches("10.0.0.5", ip("::ffff:10.0.0.5"))); // IPv4 對應的 IPv6
        Assert.False(CallerAddress.Matches("10.0.0.5", ip("10.0.0.6")));
        Assert.True(CallerAddress.Matches("10.1.0.0/16", ip("10.1.200.3")));
        Assert.False(CallerAddress.Matches("10.1.0.0/16", ip("10.2.0.1")));
        Assert.True(CallerAddress.Matches("192.168.1.0/25", ip("192.168.1.127")));
        Assert.False(CallerAddress.Matches("192.168.1.0/25", ip("192.168.1.128")));
        // 主機名稱：比對解析出來的 IP
        Assert.True(CallerAddress.IsHostName("erp.company.com"));
        Assert.True(CallerAddress.Matches("erp.company.com", ip("10.0.0.9"), [ip("10.0.0.9")]));
        Assert.False(CallerAddress.Matches("erp.company.com", ip("10.0.0.8"), [ip("10.0.0.9")]));
        Assert.False(CallerAddress.IsValid("http://erp.company.com"));
        Assert.False(CallerAddress.IsValid("10.0.0.0/40"));
    }

    [Fact]
    public async Task Apps_can_be_created_found_by_key_regenerated_and_deleted()
    {
        var store = new SettingsServiceTests.MemoryStore();
        var service = new SettingsService(store);
        var (app, key) = await service.CreateEmbedAppAsync(new EmbedApp { Name = " ERP ", TokenSeconds = 120, AllowedCallers = [" 10.0.0.5 "], AllowedOrigins = ["https://erp.company.com/"] }, CancellationToken.None);
        Assert.Equal((120, "10.0.0.5"), (app.TokenSeconds, Assert.Single(app.AllowedCallers)));
        Assert.Equal("ERP", app.Name);
        Assert.Equal("https://erp.company.com", Assert.Single(app.AllowedOrigins)); // 去掉結尾的 /
        Assert.Equal("", app.KeyHash); // 回傳給前端的不含雜湊
        Assert.False(store.Value.Embed.Apps[0].KeyHash.Length == 0);
        Assert.Equal("", (await service.GetMaskedAsync(CancellationToken.None)).Embed.Apps[0].KeyHash);

        Assert.Equal(app.Id, (await service.FindEmbedAppByKeyAsync(key, CancellationToken.None))?.Id);
        Assert.Null(await service.FindEmbedAppByKeyAsync("fbk_wrong", CancellationToken.None));

        // 停用 → 金鑰找不到
        app.Enabled = false;
        await service.UpdateEmbedAppAsync(app.Id, app, CancellationToken.None);
        Assert.Null(await service.FindEmbedAppByKeyAsync(key, CancellationToken.None));
        app.Enabled = true;
        await service.UpdateEmbedAppAsync(app.Id, app, CancellationToken.None);
        Assert.Equal(app.KeyPrefix, store.Value.Embed.Apps[0].KeyPrefix); // 修改設定不會換金鑰

        // 重新產生 → 舊金鑰立即失效
        var (_, newKey) = (await service.RegenerateEmbedKeyAsync(app.Id, CancellationToken.None))!.Value;
        Assert.Null(await service.FindEmbedAppByKeyAsync(key, CancellationToken.None));
        Assert.NotNull(await service.FindEmbedAppByKeyAsync(newKey, CancellationToken.None));

        // 共用設定不會動到系統清單
        await service.UpdateEmbedAsync(new EmbedSettings { IdleMinutes = 60, PublicBaseUrl = "https://bi.company.com/" }, CancellationToken.None);
        Assert.Equal((60, "https://bi.company.com", 1), (store.Value.Embed.IdleMinutes, store.Value.Embed.PublicBaseUrl, store.Value.Embed.Apps.Count));

        Assert.True(await service.DeleteEmbedAppAsync(app.Id, CancellationToken.None));
        Assert.Null(await service.FindEmbedAppByKeyAsync(newKey, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateEmbedAppAsync(new EmbedApp { Name = "x", AllowedCallers = ["not a host!"] }, CancellationToken.None));
    }
}
