using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using RestoranPOS.Setup;
using RestoranPOS.Shared;

namespace RestoranPOS.Tests;

public sealed class SetupAndEnvTests : IDisposable
{
    private readonly string _tempDir;

    public SetupAndEnvTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RestoranPOS_Tests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void EnvConfig_RoundTrip_PreservesExtraVarsAndUnquotes()
    {
        string envPath = Path.Combine(_tempDir, ".env.local");
        File.WriteAllText(envPath, string.Join(Environment.NewLine, new[]
        {
            "# comment",
            "IS_NEW_FIRMA_PACKAGE=\"true\"",
            "TURSO_DATABASE_URL='libsql://test-firma.turso.io'",
            "TURSO_AUTH_TOKEN=tok-123",
            "CUSTOM_FLAG=hello"
        }));

        var loaded = EnvConfigManager.Load(envPath);
        Assert.True(loaded.IsNewFirmaPackage);
        Assert.Equal("libsql://test-firma.turso.io", loaded.TursoDatabaseUrl);
        Assert.Equal("tok-123", loaded.TursoAuthToken);
        Assert.Equal("hello", loaded.ExtraVariables["CUSTOM_FLAG"]);

        EnvConfigManager.Save(envPath, loaded with { TursoAuthToken = "tok-456" });
        var reloaded = EnvConfigManager.Load(envPath);
        Assert.Equal("tok-456", reloaded.TursoAuthToken);
        Assert.Equal("hello", reloaded.ExtraVariables["CUSTOM_FLAG"]);
    }

    [Fact]
    public void ResolveAppRoot_FindsParentDirectoryWithMarkers()
    {
        string nested = Path.Combine(_tempDir, "sub", "bin", "Release");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(_tempDir, "package.json"), "{}");
        File.WriteAllText(Path.Combine(_tempDir, "whatsapp-bridge.mjs"), "// wa");

        string? resolved = EnvConfigManager.ResolveAppRoot(nested);
        Assert.Equal(_tempDir, resolved);
    }

    [Fact]
    public void SetupEngine_UpdateModePreservesEnvAndData()
    {
        Assert.True(SetupInstallerEngine.ShouldSkipPayloadEntry(".env.local", cleanInstall: false));
        Assert.True(SetupInstallerEngine.ShouldSkipPayloadEntry(@"data\restaurant.sqlite", cleanInstall: false));
        Assert.False(SetupInstallerEngine.ShouldSkipPayloadEntry(@"src\app\orders\[id]\route.ts", cleanInstall: false));
        Assert.False(SetupInstallerEngine.ShouldSkipPayloadEntry(".env.local", cleanInstall: true));

        string envPath = Path.Combine(_tempDir, ".env.local");
        EnvConfigManager.Save(envPath, new EnvConfigState
        {
            IsNewFirmaPackage = true,
            TursoDatabaseUrl = "libsql://existing.turso.io",
            TursoAuthToken = "existing-token"
        });

        var updateOpts = new SetupOptions(
            InstallDir: _tempDir,
            CreateDesktopShortcut: false,
            CreateStartMenuShortcut: false,
            AutoStartWindows: false,
            OptimizePcAndFirewall: false,
            CleanInstall: false,
            IsNewFirmaPackage: true,
            TursoUrl: "",
            TursoToken: "",
            WhatsAppGatewayUrl: "");

        SetupInstallerEngine.ApplyEnvConfiguration(updateOpts);
        var after = EnvConfigManager.Load(envPath);
        Assert.Equal("libsql://existing.turso.io", after.TursoDatabaseUrl);
        Assert.Equal("existing-token", after.TursoAuthToken);
    }

    [Fact]
    public void SetupEngine_CleanInstallBacksUpAndClearsDatabaseAndAuth()
    {
        string dataDir = Path.Combine(_tempDir, "data");
        string authDir = Path.Combine(dataDir, "whatsapp_auth");
        Directory.CreateDirectory(authDir);
        File.WriteAllText(Path.Combine(dataDir, "restaurant.sqlite"), "dummy-db");
        File.WriteAllText(Path.Combine(authDir, "creds.json"), "{}");
        File.WriteAllText(Path.Combine(_tempDir, ".env.local"), "IS_NEW_FIRMA_PACKAGE=true");

        string? backupZip = SetupInstallerEngine.BackupExistingInstallData(_tempDir, new DateTime(2026, 12, 20, 11, 45, 0));
        Assert.NotNull(backupZip);
        Assert.True(File.Exists(backupZip));

        SetupInstallerEngine.CleanDatabaseAndWhatsAppAuth(_tempDir);
        Assert.False(File.Exists(Path.Combine(dataDir, "restaurant.sqlite")));
        Assert.False(Directory.Exists(authDir));
    }

    [Fact]
    public void ArchiveExtractor_HandlesBracketPathsAndBlocksZipSlip()
    {
        string zipPath = Path.Combine(_tempDir, "test.zip");
        string extractDir = Path.Combine(_tempDir, "out");

        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e1 = zip.CreateEntry("src/app/orders/[id]/route.ts");
            using (var w = new StreamWriter(e1.Open())) w.Write("// dynamic route");

            var evil = zip.CreateEntry("../../evil.txt");
            using (var w = new StreamWriter(evil.Open())) w.Write("bad");
        }

        using (var archive = ZipFile.OpenRead(zipPath))
        {
            int count = ArchiveExtractor.ExtractWithRetry(archive, extractDir);
            Assert.Equal(1, count);
        }

        Assert.True(File.Exists(Path.Combine(extractDir, "src", "app", "orders", "[id]", "route.ts")));
        Assert.False(File.Exists(Path.Combine(_tempDir, "evil.txt")));
    }
}
