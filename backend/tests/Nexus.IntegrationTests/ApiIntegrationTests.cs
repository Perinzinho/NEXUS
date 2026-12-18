using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Nexus.Application.Services;

namespace Nexus.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public sealed class ApiIntegrationTests
{
    private readonly NeonTestFixture _fx;
    public ApiIntegrationTests(NeonTestFixture fx) => _fx = fx;

    [TestDbFact]
    public async Task Health_live_is_anonymous_and_healthy()
    {
        using var client = _fx.NewClient();
        using var response = await client.GetAsync("/api/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await NeonTestFixture.ReadJsonAsync(response);
        Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("nexus-api", doc.RootElement.GetProperty("service").GetString());
    }

    [TestDbFact]
    public async Task Health_reports_neon_database_and_storage_healthy()
    {
        using var client = _fx.NewClient();
        using var response = await client.GetAsync("/api/health");
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Health não saudável: {(int)response.StatusCode} {raw}");
        using var doc = JsonDocument.Parse(raw);
        Assert.Equal("healthy", doc.RootElement.GetProperty("status").GetString());
        var components = doc.RootElement.GetProperty("components");
        Assert.True(components.GetProperty("database").GetProperty("ok").GetBoolean());
        Assert.True(components.GetProperty("storage").GetProperty("ok").GetBoolean());
        Assert.True(components.GetProperty("database").GetProperty("latencyMs").GetDouble() >= 0);
    }

    [TestDbFact]
    public async Task Config_status_never_exposes_secret_values()
    {
        using var client = _fx.NewClient();
        using var response = await client.GetAsync("/api/config/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain(NeonTestFixture.TestJwtSecret, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(NeonTestFixture.TestTokenKey, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(NeonTestFixture.AdminPassword, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(_fx.PooledUrl, raw, StringComparison.Ordinal);
        var dbPassword = Uri.UnescapeDataString(new Uri(_fx.PooledUrl).UserInfo.Split(':', 2).ElementAtOrDefault(1) ?? string.Empty);
        if (dbPassword.Length >= 6) Assert.DoesNotContain(dbPassword, raw, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(raw);
        Assert.Equal("Development", doc.RootElement.GetProperty("environment").GetString());
    }

    [TestDbFact]
    public async Task Protected_endpoints_reject_missing_or_invalid_jwt()
    {
        using var anonymous = _fx.NewClient();
        foreach (var url in new[] { "/api/productions", "/api/settings", "/api/auth/me", "/api/finance/summary", "/api/videos" })
        {
            using var response = await anonymous.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{url} deveria exigir autenticação, mas retornou {(int)response.StatusCode}.");
        }

        anonymous.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "token-invalido");
        using var me = await anonymous.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);

        // Token assinado com outra chave precisa ser rejeitado.
        var forged = Nexus.Api.Support.JwtTokenService.CreateToken(
            new Nexus.Domain.Entities.AdminUser { Id = Guid.NewGuid(), Email = NeonTestFixture.AdminEmail, Name = "Forjado", Role = "Admin" },
            new string('Z', 80)).Token;
        anonymous.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", forged);
        using var forgedResponse = await anonymous.GetAsync("/api/productions");
        Assert.Equal(HttpStatusCode.Unauthorized, forgedResponse.StatusCode);
    }

    [TestDbFact]
    public async Task Login_rejects_wrong_password_and_unknown_email_with_401()
    {
        using var client = _fx.NewClient();
        using var wrong = await client.PostAsJsonAsync("/api/auth/login", new { email = NeonTestFixture.AdminEmail, password = "senha-errada-123" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        using var unknown = await client.PostAsJsonAsync("/api/auth/login", new { email = "ninguem@nexus.test", password = "qualquer-senha-123" });
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);

        using var empty = await client.PostAsJsonAsync("/api/auth/login", new { email = "", password = "" });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [TestDbFact]
    public async Task Login_returns_jwt_and_authenticated_read_endpoints_respond()
    {
        using var client = await _fx.CreateAuthenticatedClientAsync();

        using (var me = await client.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            using var doc = await NeonTestFixture.ReadJsonAsync(me);
            var user = doc.RootElement.GetProperty("user");
            Assert.Equal(NeonTestFixture.AdminEmail, user.GetProperty("email").GetString());
            Assert.True(user.GetProperty("id").GetGuid() != Guid.Empty);
        }

        var endpoints = new[]
        {
            "/api/dashboard/summary", "/api/productions", "/api/videos", "/api/publications", "/api/accounts", "/api/accounts/status",
            "/api/schedules", "/api/schedules/options", "/api/schedules/calendar", "/api/settings", "/api/settings/integrations",
            "/api/logs", "/api/finance/summary", "/api/finance/costs", "/api/finance/revenues", "/api/analytics/overview",
            "/api/analytics/recommendations", "/api/agents", "/api/agents/executions", "/api/channels", "/api/researches",
            "/api/scripts", "/api/storyboards", "/api/topics"
        };
        foreach (var url in endpoints)
        {
            using var response = await client.GetAsync(url);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var error = await response.Content.ReadAsStringAsync();
                Assert.Fail($"GET {url} retornou {(int)response.StatusCode}: {(error.Length > 500 ? error[..500] : error)}");
            }
            using var doc = await NeonTestFixture.ReadJsonAsync(response);
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        }
    }

    [TestDbFact]
    public async Task Settings_catalog_lists_public_keys_and_hides_internal_ones()
    {
        using var client = await _fx.CreateAuthenticatedClientAsync();
        using var response = await client.GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await NeonTestFixture.ReadJsonAsync(response);
        var root = doc.RootElement;

        var keys = root.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToList();
        Assert.Contains(SettingKeys.DailyBudgetLimitUsd, keys);
        Assert.Contains(SettingKeys.MonthlyBudgetLimitUsd, keys);
        Assert.Contains(SettingKeys.DemoModeEnabled, keys);
        Assert.Contains(SettingKeys.AnalyticsLookbackDays, keys);
        Assert.DoesNotContain(SettingKeys.Paused, keys);
        Assert.DoesNotContain(SettingKeys.PauseIsAuto, keys);
        Assert.DoesNotContain(SettingKeys.PauseReason, keys);
        Assert.DoesNotContain(SettingKeys.ConsecutiveFailures, keys);

        var pause = root.GetProperty("pause");
        Assert.False(pause.GetProperty("paused").GetBoolean());
        Assert.True(root.TryGetProperty("groups", out var groups) && groups.GetArrayLength() > 0);
    }

    [TestDbFact]
    public async Task Settings_update_rejects_unknown_internal_and_invalid_values()
    {
        using var client = await _fx.CreateAuthenticatedClientAsync();

        async Task<HttpStatusCode> PutAsync(object body)
        {
            using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await client.PutAsync("/api/settings", content);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(new { settings = new[] { new { key = "chave.inexistente", value = "1" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(new { settings = new[] { new { key = SettingKeys.Paused, value = "true" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(new { settings = new[] { new { key = SettingKeys.AnalyticsLookbackDays, value = "0" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(new { settings = new[] { new { key = SettingKeys.AnalyticsLookbackDays, value = "abc" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(new { settings = new[] { new { key = SettingKeys.DemoModeEnabled, value = "talvez" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(new { settings = new[] { new { key = SettingKeys.DefaultMaxRetries, value = "99" } } }));
        // Validação cruzada: qualidade máxima <= mínima é rejeitada antes de salvar.
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(new
        {
            settings = new[]
            {
                new { key = SettingKeys.QualityMinDurationSeconds, value = "20" },
                new { key = SettingKeys.QualityMaxDurationSeconds, value = "10" }
            }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(new { settings = Array.Empty<object>() }));
    }

    [TestDbFact]
    public async Task Settings_update_roundtrip_persists_and_restores_original_value()
    {
        using var client = await _fx.CreateAuthenticatedClientAsync();

        async Task<string> CurrentAsync(string key)
        {
            using var response = await client.GetAsync("/api/settings");
            response.EnsureSuccessStatusCode();
            using var doc = await NeonTestFixture.ReadJsonAsync(response);
            return doc.RootElement.GetProperty("items").EnumerateArray()
                .First(i => i.GetProperty("key").GetString() == key)
                .GetProperty("value").GetString() ?? string.Empty;
        }

        async Task<HttpStatusCode> PutAsync(string key, string value)
        {
            using var content = new StringContent(JsonSerializer.Serialize(new { settings = new[] { new { key, value } } }), Encoding.UTF8, "application/json");
            using var response = await client.PutAsync("/api/settings", content);
            return response.StatusCode;
        }

        var original = await CurrentAsync(SettingKeys.AnalyticsLookbackDays);
        var target = original == "30" ? "45" : "30";
        try
        {
            Assert.Equal(HttpStatusCode.OK, await PutAsync(SettingKeys.AnalyticsLookbackDays, target));
            Assert.Equal(target, await CurrentAsync(SettingKeys.AnalyticsLookbackDays));
        }
        finally
        {
            await PutAsync(SettingKeys.AnalyticsLookbackDays, original);
        }
        Assert.Equal(original, await CurrentAsync(SettingKeys.AnalyticsLookbackDays));
    }

    [TestDbFact]
    public async Task Pause_and_resume_toggles_automation_flag_via_api()
    {
        using var client = await _fx.CreateAuthenticatedClientAsync();
        try
        {
            using (var pauseResp = await client.PostAsJsonAsync("/api/settings/pause", new { reason = "Pausa de teste de integração" }))
            {
                Assert.Equal(HttpStatusCode.OK, pauseResp.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(pauseResp);
                Assert.True(doc.RootElement.GetProperty("paused").GetBoolean());
            }

            using (var settingsResp = await client.GetAsync("/api/settings"))
            {
                using var doc = await NeonTestFixture.ReadJsonAsync(settingsResp);
                var pause = doc.RootElement.GetProperty("pause");
                Assert.True(pause.GetProperty("paused").GetBoolean());
                Assert.False(pause.GetProperty("pauseIsAuto").GetBoolean());
                Assert.Contains("Pausa de teste de integração", pause.GetProperty("pauseReason").GetString() ?? string.Empty);
            }

            using (var financeResp = await client.GetAsync("/api/finance/summary"))
            {
                using var doc = await NeonTestFixture.ReadJsonAsync(financeResp);
                var budget = doc.RootElement.GetProperty("budget");
                Assert.True(budget.GetProperty("paused").GetBoolean());
                Assert.False(budget.GetProperty("canStartRealProduction").GetBoolean());
            }
        }
        finally
        {
            using var resumeResp = await client.PostAsync("/api/settings/resume", null);
            Assert.Equal(HttpStatusCode.OK, resumeResp.StatusCode);
            using var doc = await NeonTestFixture.ReadJsonAsync(resumeResp);
            Assert.False(doc.RootElement.GetProperty("paused").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("canStartRealProduction").GetBoolean());
        }

        using var after = await client.GetAsync("/api/settings");
        using var afterDoc = await NeonTestFixture.ReadJsonAsync(after);
        Assert.False(afterDoc.RootElement.GetProperty("pause").GetProperty("paused").GetBoolean());
    }

    [TestDbFact]
    public async Task Pause_blocks_real_production_but_demo_is_enqueued_idempotently_and_can_be_cancelled()
    {
        using var client = await _fx.CreateAuthenticatedClientAsync();
        var key = "it-" + Guid.NewGuid().ToString("N");
        Guid? productionId = null;
        try
        {
            using (var pause = await client.PostAsJsonAsync("/api/settings/pause", new { reason = "Teste de integração: bloquear produção real" }))
                pause.EnsureSuccessStatusCode();

            using (var real = await client.PostAsJsonAsync("/api/productions", new { isDemo = false, topicHint = "Teste integração produção real bloqueada" }))
            {
                Assert.Equal(HttpStatusCode.Conflict, real.StatusCode);
            }

            var demoBody = new { isDemo = true, topicHint = "Teste de integração (demo)", idempotencyKey = key };
            using (var first = await client.PostAsJsonAsync("/api/productions", demoBody))
            {
                var raw = await first.Content.ReadAsStringAsync();
                Assert.True(first.StatusCode == HttpStatusCode.Created, $"Esperava 201 ao enfileirar demo, veio {(int)first.StatusCode}: {raw}");
                using var doc = JsonDocument.Parse(raw);
                var prod = doc.RootElement.GetProperty("production");
                productionId = prod.GetProperty("id").GetGuid();
                Assert.Equal("Pending", prod.GetProperty("status").GetString());
                Assert.True(prod.GetProperty("isDemo").GetBoolean());
                Assert.StartsWith("PRD-", prod.GetProperty("referenceCode").GetString());
            }

            using (var duplicate = await client.PostAsJsonAsync("/api/productions", demoBody))
            {
                Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(duplicate);
                Assert.True(doc.RootElement.GetProperty("deduplicated").GetBoolean());
                Assert.Equal(productionId, doc.RootElement.GetProperty("production").GetProperty("id").GetGuid());
            }

            using (var get = await client.GetAsync($"/api/productions/{productionId}"))
            {
                Assert.Equal(HttpStatusCode.OK, get.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(get);
                var prod = doc.RootElement.GetProperty("production");
                Assert.Equal("Pending", prod.GetProperty("status").GetString());
                Assert.False(prod.GetProperty("cancelRequested").GetBoolean());
                Assert.Equal(0, prod.GetProperty("progress").GetInt32());
            }

            using (var cancel = await client.PostAsync($"/api/productions/{productionId}/cancel", null))
            {
                Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(cancel);
                Assert.Equal("Cancelled", doc.RootElement.GetProperty("status").GetString());
            }

            using (var after = await client.GetAsync($"/api/productions/{productionId}"))
            {
                using var doc = await NeonTestFixture.ReadJsonAsync(after);
                var prod = doc.RootElement.GetProperty("production");
                Assert.Equal("Cancelled", prod.GetProperty("status").GetString());
                Assert.Equal(0, prod.GetProperty("progress").GetInt32());
            }

            using (var cancelAgain = await client.PostAsync($"/api/productions/{productionId}/cancel", null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelAgain.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(cancelAgain);
                Assert.Contains("já está cancelada", doc.RootElement.GetProperty("message").GetString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            using var resume = await client.PostAsync("/api/settings/resume", null);
            resume.Dispose();
            if (productionId is Guid id)
            {
                using var cancel = await client.PostAsync($"/api/productions/{id}/cancel", null);
                cancel.Dispose();
            }
        }
    }

    [TestDbFact]
    public async Task Starting_production_without_channel_hint_uses_existing_channel_and_logs_are_recorded()
    {
        using var client = await _fx.CreateAuthenticatedClientAsync();
        var key = "it-" + Guid.NewGuid().ToString("N");
        Guid? productionId = null;
        try
        {
            using var created = await client.PostAsJsonAsync("/api/productions", new { isDemo = true, topicHint = "Teste de integração: canal padrão", idempotencyKey = key });
            var raw = await created.Content.ReadAsStringAsync();
            Assert.True(created.StatusCode == HttpStatusCode.Created, $"Esperava 201, veio {(int)created.StatusCode}: {raw}");
            using var doc = JsonDocument.Parse(raw);
            productionId = doc.RootElement.GetProperty("production").GetProperty("id").GetGuid();
            var channelId = doc.RootElement.GetProperty("production").GetProperty("channelId").GetGuid();
            Assert.NotEqual(Guid.Empty, channelId);

            using var logs = await client.GetAsync($"/api/logs?productionId={productionId}&pageSize=200");
            Assert.Equal(HttpStatusCode.OK, logs.StatusCode);
            var logsRaw = await logs.Content.ReadAsStringAsync();
            Assert.Contains("enfileirada", logsRaw, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (productionId is Guid id)
            {
                using var cancel = await client.PostAsync($"/api/productions/{id}/cancel", null);
                cancel.Dispose();
            }
        }
    }
}
