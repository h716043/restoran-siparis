using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RestoranPOS.Shared;

public sealed record EnvConfigState
{
    public bool IsNewFirmaPackage { get; init; } = true;
    public string TursoDatabaseUrl { get; init; } = string.Empty;
    public string TursoAuthToken { get; init; } = string.Empty;
    public string WhatsAppGatewayUrl { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> ExtraVariables { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// <c>.env.local</c> dosyasını güvenli şekilde okur/yazar ve uygulama kök dizinini (<c>package.json</c> + <c>whatsapp-bridge.mjs</c>) çözer.
/// </summary>
public static class EnvConfigManager
{
    public const string KeyIsNewFirma = "IS_NEW_FIRMA_PACKAGE";
    public const string KeyTursoUrl = "TURSO_DATABASE_URL";
    public const string KeyTursoToken = "TURSO_AUTH_TOKEN";
    public const string KeyWaGatewayUrl = "WHATSAPP_GATEWAY_URL";

    private static readonly HashSet<string> ManagedKeys = new(StringComparer.Ordinal)
    {
        KeyIsNewFirma,
        KeyTursoUrl,
        KeyTursoToken,
        KeyWaGatewayUrl
    };

    public static string? ResolveAppRoot(string? startDirectory = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(startDirectory))
            candidates.Add(startDirectory);
        candidates.Add(AppContext.BaseDirectory);
        candidates.Add(Environment.CurrentDirectory);
        candidates.Add(InstallConstants.DefaultInstallDir);
        candidates.Add(Path.Combine(InstallConstants.DefaultInstallDir, "restoran-siparis-yeni-firma"));

        foreach (var start in candidates.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var dir = new DirectoryInfo(Path.GetFullPath(start));
            for (int depth = 0; depth < 8 && dir != null; depth++)
            {
                if (IsValidAppRoot(dir.FullName))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }

        return null;
    }

    public static bool IsValidAppRoot(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && Directory.Exists(path)
        && File.Exists(Path.Combine(path, "package.json"))
        && File.Exists(Path.Combine(path, "whatsapp-bridge.mjs"));

    public static EnvConfigState Load(string envLocalPath)
    {
        var extras = new Dictionary<string, string>(StringComparer.Ordinal);
        bool isNewFirma = true;
        string tursoUrl = string.Empty;
        string tursoToken = string.Empty;
        string waGatewayUrl = string.Empty;

        if (!File.Exists(envLocalPath))
        {
            return new EnvConfigState
            {
                IsNewFirmaPackage = true,
                ExtraVariables = extras
            };
        }

        foreach (var rawLine in File.ReadAllLines(envLocalPath, Encoding.UTF8))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                continue;

            int eqIdx = line.IndexOf('=');
            if (eqIdx <= 0)
                continue;

            string key = line[..eqIdx].Trim();
            string val = Unquote(line[(eqIdx + 1)..].Trim());

            switch (key)
            {
                case KeyIsNewFirma:
                    isNewFirma = !string.Equals(val, "false", StringComparison.OrdinalIgnoreCase);
                    break;
                case KeyTursoUrl:
                    tursoUrl = val;
                    break;
                case KeyTursoToken:
                    tursoToken = val;
                    break;
                case KeyWaGatewayUrl:
                    waGatewayUrl = val;
                    break;
                default:
                    extras[key] = val;
                    break;
            }
        }

        return new EnvConfigState
        {
            IsNewFirmaPackage = isNewFirma,
            TursoDatabaseUrl = tursoUrl,
            TursoAuthToken = tursoToken,
            WhatsAppGatewayUrl = waGatewayUrl,
            ExtraVariables = extras
        };
    }

    public static void Save(string envLocalPath, EnvConfigState state)
    {
        var parent = Path.GetDirectoryName(envLocalPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var mergedExtras = new Dictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(envLocalPath))
        {
            var existing = Load(envLocalPath);
            foreach (var kvp in existing.ExtraVariables)
            {
                if (!ManagedKeys.Contains(kvp.Key))
                    mergedExtras[kvp.Key] = kvp.Value;
            }
        }

        foreach (var kvp in state.ExtraVariables)
        {
            if (!ManagedKeys.Contains(kvp.Key))
                mergedExtras[kvp.Key] = kvp.Value;
        }

        var sb = new StringBuilder();
        sb.AppendLine("# ============================================================================");
        sb.AppendLine("# RESTORAN POS & YENI FIRMA ORTAM AYARLARI (.env.local)");
        sb.AppendLine("# ============================================================================");
        sb.AppendLine("# IS_NEW_FIRMA_PACKAGE=true ayari yeni kurulan firmanin eski restoranin");
        sb.AppendLine("# bulut veritabaniyla (Turso) karismasini %100 engeller.");
        sb.Append(KeyIsNewFirma).Append('=').AppendLine(state.IsNewFirmaPackage ? "true" : "false");
        sb.Append(KeyTursoUrl).Append('=').AppendLine(state.TursoDatabaseUrl.Trim());
        sb.Append(KeyTursoToken).Append('=').AppendLine(state.TursoAuthToken.Trim());
        if (!string.IsNullOrWhiteSpace(state.WhatsAppGatewayUrl))
            sb.Append(KeyWaGatewayUrl).Append('=').AppendLine(state.WhatsAppGatewayUrl.Trim());

        foreach (var kvp in mergedExtras.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append(kvp.Key).Append('=').AppendLine(kvp.Value);

        WriteAtomicUtf8NoBom(envLocalPath, sb.ToString());
    }

    public static IReadOnlyDictionary<string, string> ToEnvironmentMap(string envLocalPath)
    {
        var state = Load(envLocalPath);
        var dict = new Dictionary<string, string>(state.ExtraVariables, StringComparer.Ordinal)
        {
            [KeyIsNewFirma] = state.IsNewFirmaPackage ? "true" : "false"
        };

        if (!string.IsNullOrWhiteSpace(state.TursoDatabaseUrl))
            dict[KeyTursoUrl] = state.TursoDatabaseUrl.Trim();
        if (!string.IsNullOrWhiteSpace(state.TursoAuthToken))
            dict[KeyTursoToken] = state.TursoAuthToken.Trim();
        if (!string.IsNullOrWhiteSpace(state.WhatsAppGatewayUrl))
            dict[KeyWaGatewayUrl] = state.WhatsAppGatewayUrl.Trim();

        return dict;
    }

    private static string Unquote(string val)
    {
        if (val.Length >= 2 &&
            ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
        {
            return val[1..^1];
        }
        return val;
    }

    public static void WriteAtomicUtf8NoBom(string path, string content)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }
}
