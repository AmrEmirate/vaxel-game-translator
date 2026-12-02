using System.IO.Pipes;
using System.Text;
using GameTranslator.Core.Models;
using GameTranslator.Core.Services;
using Xunit;

namespace GameTranslator.Tests;

public class CoreTests
{
    [Fact]
    public void AntiCheatProfile_AlwaysLocksToOcrSafe_AndDisablesHook()
    {
        var profile = new GameProfile
        {
            GameId = "valorant_ocr",
            Title = "VALORANT",
            ProcessName = "VALORANT-Win64-Shipping.exe",
            HasAnticheat = true,
            RecommendedMode = "direct_hook" // Even if misconfigured, must be overridden
        };

        Assert.False(profile.IsHookAllowed);
        Assert.Equal(TranslationMode.OcrSafe, profile.ResolveEffectiveMode());
        Assert.Equal(TranslationMode.OcrSafe, profile.ResolveEffectiveMode(TranslationMode.DirectHook));
    }

    [Fact]
    public void OfflineProfile_AllowsDirectHook()
    {
        var profile = new GameProfile
        {
            GameId = "lis_remastered",
            Title = "Life is Strange Remastered",
            ProcessName = "LIS.exe",
            HasAnticheat = false,
            RecommendedMode = "direct_hook"
        };

        Assert.True(profile.IsHookAllowed);
        Assert.Equal(TranslationMode.DirectHook, profile.ResolveEffectiveMode());
    }

    [Fact]
    public void TranslationDatabase_NormalizesWhitespace_AndResolvesUnderOneMillisecond()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"vaxel_test_{Guid.NewGuid():N}.db");
        try
        {
            using (var db = new TranslationDatabaseService())
            {
                db.Open(tempDb, preloadIntoMemory: true);
                db.UpsertTranslation("Max, are you okay?", "Max, kamu baik-baik saja?", "Episode 1");

                // Warm-up JIT regex & SHA256 once, then verify < 1 ms lookup
                _ = db.Translate("<tag>Warmup</tag>");
                var res = db.Translate("  <color=#FFD700>Max</color>,   are you   okay? \n");

                Assert.True(res.Found);
                Assert.Equal("Max, kamu baik-baik saja?", res.TranslatedText);
                Assert.True(res.LatencyMs < 1.0, $"Expected < 1 ms lookup, got {res.LatencyMs} ms");

                // Missing entry falls back cleanly to original text
                var miss = db.Translate("Unknown dialogue line");
                Assert.False(miss.Found);
                Assert.Equal("Unknown dialogue line", miss.TranslatedText);
            }
        }
        finally
        {
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }

    [Fact]
    public async Task NamedPipeServer_ReceivesHookLine_AndTranslatesEndToEnd()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"vaxel_pipe_{Guid.NewGuid():N}.db");
        var pipeName = $"GameTranslatorTestPipe_{Guid.NewGuid():N}";
        try
        {
            using (var db = new TranslationDatabaseService())
            {
                db.Open(tempDb, preloadIntoMemory: true);
                db.UpsertTranslation("This action will have consequences.", "Tindakan ini akan memiliki konsekuensi.");

                using var server = new NamedPipeServerService(db, pipeName);
                var tcs = new TaskCompletionSource<TranslationLookupResult>();
                server.SubtitleTranslated += r => tcs.TrySetResult(r);
                server.Start();

                await using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                {
                    await client.ConnectAsync(2000);
                    var bytes = Encoding.UTF8.GetBytes("This action will have consequences.\n");
                    await client.WriteAsync(bytes);
                    await client.FlushAsync();
                }

                var result = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.True(result.Found);
                Assert.Equal("Tindakan ini akan memiliki konsekuensi.", result.TranslatedText);

                await server.StopAsync();
            }
        }
        finally
        {
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }
}
