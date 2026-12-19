// Zhaitos Browser - Sincronización en la nube con Supabase (Auth + PostgREST incremental)
// Sin dependencias externas adicionales: usa HttpClient, System.Text.Json y Store (DPAPI).
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ZhaidBrowser;

internal sealed class SyncState
{
    public string ProjectUrl { get; set; } = SupabaseSync.DefaultUrl;
    public string PublishableKey { get; set; } = SupabaseSync.DefaultPublishableKey;
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public long ExpiresAtUtc { get; set; }
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = Environment.MachineName;
    public string LastSyncUtc { get; set; } = "";
    public string LastLibrarySha256 { get; set; } = "";
    public string LastLibraryUpdatedUtc { get; set; } = "";
    public string LastSettingsUpdatedUtc { get; set; } = "";
    public bool AutoSyncEnabled { get; set; } = true;
}

internal sealed class SyncReport
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public int FavoritesSynced { get; set; }
    public int HistorySynced { get; set; }
    public int TabsSynced { get; set; }
    public int ZoomSynced { get; set; }
    public int RulesSynced { get; set; }
    public bool SettingsSynced { get; set; }
    public bool LibrarySynced { get; set; }
    public DateTime CompletedUtc { get; set; } = DateTime.UtcNow;
}

internal static class SupabaseSync
{
    public const string DefaultUrl = "https://aycjwfuptnvsatkxhndk.supabase.co";
    public const string DefaultPublishableKey = "sb_publishable_g9kcczoOgbED_bJ59BT2RA_TH5Omuhx";

    private const string StateFile = "supabase-sync.json";
    private const string AppVersion = "147.0.0";
    private const int HistoryPushLimit = 300;
    private const int HistoryPullLimit = 500;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly SemaphoreSlim SyncLock = new(1, 1);
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static SyncState? _state;
    private static SyncState State => _state ??= LoadState();

    public static event Action<string>? StatusChanged;

    public static bool IsSignedIn =>
        !string.IsNullOrEmpty(State.UserId) &&
        (!string.IsNullOrEmpty(State.AccessToken) || !string.IsNullOrEmpty(State.RefreshToken));

    public static string UserId => State.UserId;
    public static string Email => State.Email;
    public static string LastSyncUtc => State.LastSyncUtc;

    private static SyncState LoadState()
    {
        var s = Store.Load<SyncState>(StateFile);
        if (string.IsNullOrWhiteSpace(s.ProjectUrl)) s.ProjectUrl = DefaultUrl;
        if (string.IsNullOrWhiteSpace(s.PublishableKey)) s.PublishableKey = DefaultPublishableKey;
        if (string.IsNullOrWhiteSpace(s.DeviceName)) s.DeviceName = Environment.MachineName;
        return s;
    }

    private static void SaveState() => Store.Save(StateFile, State);

    private static string BaseUrl => State.ProjectUrl.TrimEnd('/');

    private static void Emit(string status)
    {
        try { StatusChanged?.Invoke(status); } catch { }
    }

    // ───────────── Configuración opcional de servidor ─────────────

    public static void Configure(string projectUrl, string publishableKey)
    {
        // Fase 10: en modo "on" Rust valida y normaliza (rechaza tambien credenciales en la URL y claves con espacios).
        if (RustSync.ValidateProject(projectUrl, publishableKey) is { } ok)
        {
            State.ProjectUrl = ok.Url;
            State.PublishableKey = ok.Key;
            SaveState();
            return;
        }
        if (!Uri.TryCreate(projectUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("La URL de Supabase debe usar HTTPS.", nameof(projectUrl));
        if (string.IsNullOrWhiteSpace(publishableKey))
            throw new ArgumentException("La publishable key no puede estar vacía.", nameof(publishableKey));

        State.ProjectUrl = projectUrl.Trim().TrimEnd('/');
        State.PublishableKey = publishableKey.Trim();
        SaveState();
    }

    // ───────────── Autenticación (Supabase Auth) ─────────────

    public static async Task<(bool Ok, string Message)> SignUpAsync(
        string email, string password, string? displayName = null, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["email"] = email.Trim(),
            ["password"] = password
        };
        if (!string.IsNullOrWhiteSpace(displayName))
            payload["data"] = new JsonObject { ["display_name"] = displayName.Trim() };

        var (status, body) = await SendAuthAsync("/auth/v1/signup", payload, null, ct);
        if (status is < 200 or >= 300)
            return (false, ExtractError(body, "No se pudo crear la cuenta."));

        if (ApplySession(body))
        {
            Emit("Sesión iniciada");
            return (true, "Cuenta creada y sesión iniciada.");
        }
        return (true, "Cuenta creada. Revisa tu correo para confirmar la cuenta si aplica.");
    }

    public static async Task<(bool Ok, string Message)> SignInAsync(
        string email, string password, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["email"] = email.Trim(),
            ["password"] = password
        };

        var (status, body) = await SendAuthAsync("/auth/v1/token?grant_type=password", payload, null, ct);
        if (status is < 200 or >= 300 || !ApplySession(body))
            return (false, ExtractError(body, "Correo o contraseña incorrectos."));

        await EnsureDeviceAsync(ct);
        Emit("Sesión iniciada");
        return (true, "Sesión iniciada correctamente.");
    }

    // ───────────── V146.1 · Recuperar contraseña con código por correo ─────────────
    private static DateTime _lastResetRequestUtc = DateTime.MinValue;
    public const int ResetCooldownSeconds = 60;

    /// <summary>Segundos que faltan para poder pedir otro código (0 = ya se puede).</summary>
    public static int ResetCooldownLeft =>
        Math.Max(0, ResetCooldownSeconds - (int)(DateTime.UtcNow - _lastResetRequestUtc).TotalSeconds);

    private static bool LooksLikeEmail(string e) =>
        e.Length is > 3 and < 255 && e.IndexOf('@') > 0 && e.IndexOf('@') == e.LastIndexOf('@') &&
        e.IndexOf('.', e.IndexOf('@')) > e.IndexOf('@') + 1 && !e.Any(char.IsWhiteSpace);

    /// <summary>Pide a Supabase que envíe el código de recuperación. No revela si el correo existe.</summary>
    public static async Task<(bool Ok, string Message)> RequestPasswordResetAsync(string email, CancellationToken ct = default)
    {
        email = (email ?? "").Trim();
        if (!LooksLikeEmail(email)) return (false, "Escribe un correo válido.");
        if (ResetCooldownLeft > 0) return (false, $"Espera {ResetCooldownLeft} s antes de pedir otro código.");
        _lastResetRequestUtc = DateTime.UtcNow;

        var (status, body) = await SendAuthAsync("/auth/v1/recover", new JsonObject { ["email"] = email }, null, ct);
        if (status == 429)
            return (false, "Se pidieron demasiados códigos. Espera unos minutos e inténtalo de nuevo.");
        if (status >= 500)
            return (false, "El servidor no pudo enviar el correo ahora. Inténtalo más tarde.");
        // 2xx y 4xx de "usuario no encontrado" dan el mismo mensaje: no se revela qué correos existen.
        if (status is >= 200 and < 300 || status is 400 or 404 or 422)
            return (true, "Si el correo tiene una cuenta, te llegará un código. Revisa también la carpeta de spam.");
        return (false, ExtractError(body, "No se pudo pedir el código."));
    }

    /// <summary>Verifica el código y cambia la contraseña. Si todo va bien, la sesión queda iniciada.</summary>
    public static async Task<(bool Ok, string Message)> ResetPasswordWithCodeAsync(
        string email, string code, string newPassword, CancellationToken ct = default)
    {
        email = (email ?? "").Trim();
        code = new string((code ?? "").Where(char.IsDigit).ToArray());
        if (!LooksLikeEmail(email)) return (false, "Escribe un correo válido.");
        if (code.Length is < 6 or > 10) return (false, "El código debe tener los dígitos que llegaron al correo.");
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 8)
            return (false, "La contraseña nueva debe tener al menos 8 caracteres.");

        var verify = new JsonObject { ["type"] = "recovery", ["email"] = email, ["token"] = code };
        var (status, body) = await SendAuthAsync("/auth/v1/verify", verify, null, ct);
        if (status == 429) return (false, "Demasiados intentos. Espera unos minutos.");
        if (status is < 200 or >= 300 || !ApplySession(body))
            return (false, "El código no es válido o ya caducó. Pide uno nuevo.");

        var (st2, body2) = await SendAuthAsync("/auth/v1/user", new JsonObject { ["password"] = newPassword },
            State.AccessToken, ct, HttpMethod.Put);
        if (st2 is < 200 or >= 300)
        {
            string err = ExtractError(body2, "No se pudo cambiar la contraseña.");
            if (err.Contains("different", StringComparison.OrdinalIgnoreCase))
                err = "La contraseña nueva debe ser distinta de la anterior.";
            else if (err.Contains("weak", StringComparison.OrdinalIgnoreCase) || err.Contains("characters", StringComparison.OrdinalIgnoreCase))
                err = "La contraseña es demasiado débil. Usa más caracteres, números y símbolos.";
            return (false, err + " (la sesión quedó iniciada; puedes intentarlo otra vez)");
        }

        try { await EnsureDeviceAsync(ct); } catch (Exception ex) { Program.Log(ex); }
        Emit("Contraseña cambiada");
        return (true, "Contraseña cambiada. Sesión iniciada.");
    }

    public static async Task SignOutAsync(CancellationToken ct = default)
    {
        try
        {
            if (!string.IsNullOrEmpty(State.AccessToken))
                await SendAuthAsync("/auth/v1/logout", new JsonObject(), State.AccessToken, ct);
        }
        catch (Exception ex) { Program.Log(ex); }

        State.AccessToken = "";
        State.RefreshToken = "";
        State.ExpiresAtUtc = 0;
        State.UserId = "";
        State.Email = "";
        State.DeviceId = "";
        State.LastSyncUtc = "";
        State.LastLibrarySha256 = "";
        State.LastLibraryUpdatedUtc = "";
        State.LastSettingsUpdatedUtc = "";
        SaveState();
        Emit("Sesión cerrada");
    }

    private static async Task<bool> EnsureValidTokenAsync(CancellationToken ct)
    {
        if (!IsSignedIn) return false;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!string.IsNullOrEmpty(State.AccessToken) && State.ExpiresAtUtc > now + 60)
            return true;

        await RefreshLock.WaitAsync(ct);
        try
        {
            if (!IsSignedIn) return false;
            now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!string.IsNullOrEmpty(State.AccessToken) && State.ExpiresAtUtc > now + 60)
                return true;

            if (string.IsNullOrEmpty(State.RefreshToken)) return false;

            var payload = new JsonObject { ["refresh_token"] = State.RefreshToken };
            var (status, body) = await SendAuthAsync("/auth/v1/token?grant_type=refresh_token", payload, null, ct);
            if (status is < 200 or >= 300 || !ApplySession(body))
            {
                State.AccessToken = "";
                State.ExpiresAtUtc = 0;
                SaveState();
                return false;
            }
            return true;
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    private static bool ApplySession(string json)
    {
        if (RustSync.ParseSession(json, State.RefreshToken, State.UserId, State.Email) is { } r)
        {
            if (!r.Valid || r.Session == null) return false;
            State.AccessToken = r.Session.access;
            State.RefreshToken = r.Session.refresh;
            State.ExpiresAtUtc = r.Session.expires_at;
            State.UserId = r.Session.user_id;
            State.Email = r.Session.email;
            SaveState();
            return true;
        }
        try
        {
            var node = JsonNode.Parse(json) as JsonObject;
            string? access = node?["access_token"]?.GetValue<string>();
            if (string.IsNullOrEmpty(access)) return false;

            string refresh = node?["refresh_token"]?.GetValue<string>() ?? State.RefreshToken;
            long expiresAt = node?["expires_at"]?.GetValue<long>() ?? 0;
            if (expiresAt == 0)
            {
                int expiresIn = node?["expires_in"]?.GetValue<int>() ?? 3600;
                expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn;
            }

            var user = node?["user"] as JsonObject;
            string userId = user?["id"]?.GetValue<string>() ?? State.UserId;
            string email = user?["email"]?.GetValue<string>() ?? State.Email;
            if (string.IsNullOrEmpty(userId)) return false;

            State.AccessToken = access;
            State.RefreshToken = refresh;
            State.ExpiresAtUtc = expiresAt;
            State.UserId = userId;
            State.Email = email;
            SaveState();
            return true;
        }
        catch { return false; }
    }

    // ───────────── Registro del dispositivo ─────────────

    public static async Task<string?> EnsureDeviceAsync(CancellationToken ct = default)
    {
        if (!await EnsureValidTokenAsync(ct)) return null;

        string nowIso = DateTime.UtcNow.ToString("O");
        if (!string.IsNullOrEmpty(State.DeviceId))
        {
            var patch = new JsonObject
            {
                ["device_name"] = State.DeviceName,
                ["app_version"] = AppVersion,
                ["last_sync_at"] = nowIso
            };
            var (ps, _) = await RestAsync(
                HttpMethod.Patch,
                $"/rest/v1/devices?id=eq.{Uri.EscapeDataString(State.DeviceId)}&user_id=eq.{Uri.EscapeDataString(State.UserId)}",
                patch.ToJsonString(),
                null,
                ct);
            if (ps is >= 200 and < 300) return State.DeviceId;
        }

        var create = new JsonObject
        {
            ["user_id"] = State.UserId,
            ["device_name"] = State.DeviceName,
            ["platform"] = "windows",
            ["app_version"] = AppVersion,
            ["last_sync_at"] = nowIso
        };
        var (status, body) = await RestAsync(
            HttpMethod.Post,
            "/rest/v1/devices",
            create.ToJsonString(),
            "return=representation",
            ct);

        if (status is >= 200 and < 300)
        {
            var arr = JsonNode.Parse(body) as JsonArray;
            string? id = arr?[0]?["id"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(id))
            {
                State.DeviceId = id;
                SaveState();
                return id;
            }
        }
        return null;
    }

    // ───────────── Sincronización completa e incremental ─────────────

    public static async Task<SyncReport> SyncAllAsync(List<Item>? currentOpenTabs = null, CancellationToken ct = default)
    {
        var report = new SyncReport();
        if (!IsSignedIn)
        {
            report.Message = "Inicia sesión para sincronizar.";
            return report;
        }

        if (!await SyncLock.WaitAsync(0, ct))
        {
            report.Message = "Ya hay una sincronización en curso.";
            return report;
        }

        try
        {
            Emit("Sincronizando...");
            if (!await EnsureValidTokenAsync(ct))
            {
                report.Message = "Tu sesión expiró. Vuelve a iniciar sesión.";
                Emit(report.Message);
                return report;
            }

            await EnsureDeviceAsync(ct);

            string sinceIso = string.IsNullOrEmpty(State.LastSyncUtc)
                ? "1970-01-01T00:00:00Z"
                : State.LastSyncUtc;
            string syncStartedIso = DateTime.UtcNow.ToString("O");

            report.SettingsSynced = await SyncSettingsAsync(ct);
            report.FavoritesSynced = await SyncFavoritesAsync(sinceIso, ct);
            report.HistorySynced = await SyncHistoryAsync(sinceIso, ct);
            report.TabsSynced = await SyncOpenTabsAsync(currentOpenTabs, ct);
            report.ZoomSynced = await SyncZoomAsync(sinceIso, ct);
            report.RulesSynced = await SyncProviderRulesAsync(sinceIso, ct);
            report.LibrarySynced = await SyncLibraryAsync(ct);

            State.LastSyncUtc = syncStartedIso;
            SaveState();

            report.Ok = true;
            report.CompletedUtc = DateTime.UtcNow;
            report.Message = "Sincronización completada.";
            Emit(report.Message);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            report.Ok = false;
            report.Message = "Error de sincronización: " + ex.Message;
            Emit(report.Message);
        }
        finally
        {
            SyncLock.Release();
        }
        return report;
    }

    // ─── Ajustes (settings.json <-> public.user_settings) ───

    private static async Task<bool> SyncSettingsAsync(CancellationToken ct)
    {
        var (gs, gBody) = await RestAsync(
            HttpMethod.Get,
            $"/rest/v1/user_settings?user_id=eq.{Uri.EscapeDataString(State.UserId)}&select=data,version,updated_at",
            null, null, ct);

        if (gs is >= 200 and < 300)
        {
            var rows = JsonNode.Parse(gBody) as JsonArray;
            var remote = rows?.Count > 0 ? rows[0] as JsonObject : null;
            string remoteUpdated = remote?["updated_at"]?.GetValue<string>() ?? "";
            long remoteVersion = remote?["version"]?.GetValue<long>() ?? 0;

            if (remote != null &&
                !string.IsNullOrEmpty(remoteUpdated) &&
                (string.IsNullOrEmpty(State.LastSettingsUpdatedUtc) ||
                 string.Compare(remoteUpdated, State.LastSettingsUpdatedUtc, StringComparison.Ordinal) > 0))
            {
                var dataNode = remote["data"];
                if (dataNode != null)
                {
                    var pulled = dataNode.Deserialize<AppSettings>();
                    if (pulled != null)
                    {
                        CopySettings(pulled, Shared.Settings);
                        Store.Save("settings.json", Shared.Settings);
                        State.LastSettingsUpdatedUtc = remoteUpdated;
                        SaveState();
                        return true;
                    }
                }
            }

            // Subir estado local
            var payload = new JsonObject
            {
                ["user_id"] = State.UserId,
                ["data"] = JsonSerializer.SerializeToNode(Shared.Settings),
                ["version"] = remoteVersion + 1,
                ["device_id"] = NullIfEmpty(State.DeviceId)
            };
            var (ps, pBody) = await RestAsync(
                HttpMethod.Post,
                "/rest/v1/user_settings?on_conflict=user_id",
                payload.ToJsonString(),
                "resolution=merge-duplicates,return=representation",
                ct);
            if (ps is >= 200 and < 300)
            {
                var pRows = JsonNode.Parse(pBody) as JsonArray;
                string? updated = pRows?[0]?["updated_at"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(updated))
                {
                    State.LastSettingsUpdatedUtc = updated;
                    SaveState();
                }
                return true;
            }
        }
        return false;
    }

    private static void CopySettings(AppSettings from, AppSettings to)
    {
        // Conserva ajustes específicos de cada equipo (ManualProfile, TunnelHost/Port/Ssh/User/LocalPort)
        to.Home = from.Home;
        to.SearchEngine = from.SearchEngine;
        to.SaveHistory = from.SaveHistory;
        to.HttpsOnly = from.HttpsOnly;
        to.DownloadShield = from.DownloadShield;
        to.SleepAfterMinutes = from.SleepAfterMinutes;
        to.ScanDownloads = from.ScanDownloads;
        to.AutoUpdateCheck = from.AutoUpdateCheck;
        to.SkippedVersion = from.SkippedVersion;
        to.DiscardAfterMinutes = from.DiscardAfterMinutes;
        to.NoSleepSites = from.NoSleepSites ?? new();
        to.DownloadAllowedSites = from.DownloadAllowedSites ?? new();
        to.PopupAllowedSites = from.PopupAllowedSites ?? new();
        to.FingerprintProtection = from.FingerprintProtection;
        to.YouTubeAds = from.YouTubeAds;
        to.ListEngine = from.ListEngine;
        to.ShieldOff = from.ShieldOff ?? new();
        to.FingerprintOff = from.FingerprintOff ?? new();
        to.ProviderRules = from.ProviderRules ?? new();
        to.DnsMode = from.DnsMode;
        to.TunnelSites = from.TunnelSites ?? new(Net.DefaultTunnelSites);
        to.UiMode = from.UiMode;
        to.ShowLeft = from.ShowLeft;
        to.ShowRight = from.ShowRight;
        to.ShowFooter = from.ShowFooter;
        to.ClearOnExit = from.ClearOnExit;
        to.RestoreSession = from.RestoreSession;
        to.TrimReferer = from.TrimReferer;
        to.PermissionBlocked = from.PermissionBlocked ?? new();
        to.CompatSites = from.CompatSites ?? new();
    }

    // ─── Favoritos (favorites.json <-> public.favorites) ───

    private static async Task<int> SyncFavoritesAsync(string sinceIso, CancellationToken ct)
    {
        int count = 0;
        var deletedRemote = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Pull PRIMERO (aplica tombstones deleted_at y cambios remotos antes de subir)
        var (gs, gBody) = await RestAsync(
            HttpMethod.Get,
            $"/rest/v1/favorites?user_id=eq.{Uri.EscapeDataString(State.UserId)}&updated_at=gt.{Uri.EscapeDataString(sinceIso)}&select=url,title,saved_at,deleted_at",
            null, null, ct);

        if (gs is >= 200 and < 300 && RustSync.MergeFavorites(Shared.Favorites, gBody) is { } merged)
        {
            // Fase 10: fusion en Rust (modo "on"). Se conservan los objetos existentes y sus fechas.
            var byTicks = Shared.Favorites.ToList();
            var result = new List<Item>();
            var used = new HashSet<Item>(ReferenceEqualityComparer.Instance);
            foreach (var f in merged.list)
            {
                var existing = f.k is long k
                    ? byTicks.FirstOrDefault(x => !used.Contains(x) && x.Time.Ticks == k && string.Equals(x.Url, f.u, StringComparison.Ordinal))
                    : null;
                if (existing != null) { used.Add(existing); existing.Title = f.t; result.Add(existing); }
                else result.Add(new Item { Url = f.u, Title = f.t, Time = ParseUtcOrLocal(f.saved_at) });
            }
            foreach (var d in merged.deleted) deletedRemote.Add(d);
            count += merged.count;
            if (merged.changed)
            {
                Shared.Favorites.Clear();
                Shared.Favorites.AddRange(result);
                Store.Save("favorites.json", Shared.Favorites);
            }
        }
        else if (gs is >= 200 and < 300)
        {
            var rows = JsonNode.Parse(gBody) as JsonArray;
            if (rows != null && rows.Count > 0)
            {
                bool changed = false;
                var map = Shared.Favorites
                    .Where(x => !string.IsNullOrEmpty(x.Url))
                    .GroupBy(x => x.Url, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                foreach (var r in rows)
                {
                    string url = r?["url"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(url)) continue;
                    string? deletedAt = r?["deleted_at"]?.GetValue<string>();

                    if (!string.IsNullOrEmpty(deletedAt))
                    {
                        deletedRemote.Add(url);
                        if (map.TryGetValue(url, out var existing))
                        {
                            Shared.Favorites.Remove(existing);
                            map.Remove(url);
                            changed = true;
                        }
                    }
                    else
                    {
                        string title = r?["title"]?.GetValue<string>() ?? "";
                        DateTime savedAt = ParseUtcOrLocal(r?["saved_at"]?.GetValue<string>());
                        if (map.TryGetValue(url, out var existing))
                        {
                            if (existing.Title != title) { existing.Title = title; changed = true; }
                        }
                        else
                        {
                            var added = new Item { Title = title, Url = url, Time = savedAt };
                            Shared.Favorites.Add(added);
                            map[url] = added;
                            changed = true;
                        }
                    }
                    count++;
                }
                if (changed) Store.Save("favorites.json", Shared.Favorites);
            }
        }

        // 2. Push de favoritos locales que no hayan sido borrados remotamente
        var pushArr = new JsonArray();
        foreach (var it in Shared.Favorites.ToList())
        {
            if (string.IsNullOrWhiteSpace(it.Url) || deletedRemote.Contains(it.Url)) continue;
            pushArr.Add(new JsonObject
            {
                ["user_id"] = State.UserId,
                ["url"] = it.Url,
                ["title"] = it.Title ?? "",
                ["saved_at"] = ToUtcIso(it.Time),
                ["device_id"] = NullIfEmpty(State.DeviceId),
                ["deleted_at"] = null
            });
        }
        if (pushArr.Count > 0)
        {
            var (ps, _) = await RestAsync(
                HttpMethod.Post,
                "/rest/v1/favorites?on_conflict=user_id,url",
                pushArr.ToJsonString(),
                "resolution=merge-duplicates",
                ct);
            if (ps is >= 200 and < 300) count += pushArr.Count;
        }
        return count;
    }

    /// <summary>Marca un favorito como borrado en el servidor (tombstone).</summary>
    public static async Task DeleteFavoriteRemoteAsync(string url, CancellationToken ct = default)
    {
        try
        {
            if (!await EnsureValidTokenAsync(ct) || string.IsNullOrWhiteSpace(url)) return;
            var patch = new JsonObject { ["deleted_at"] = DateTime.UtcNow.ToString("O") };
            await RestAsync(
                HttpMethod.Patch,
                $"/rest/v1/favorites?user_id=eq.{Uri.EscapeDataString(State.UserId)}&url=eq.{Uri.EscapeDataString(url)}",
                patch.ToJsonString(), null, ct);
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    /// <summary>Marca todo el historial del usuario como borrado en el servidor.</summary>
    public static async Task ClearHistoryRemoteAsync(CancellationToken ct = default)
    {
        try
        {
            if (!await EnsureValidTokenAsync(ct)) return;
            var patch = new JsonObject { ["deleted_at"] = DateTime.UtcNow.ToString("O") };
            await RestAsync(
                HttpMethod.Patch,
                $"/rest/v1/history?user_id=eq.{Uri.EscapeDataString(State.UserId)}&deleted_at=is.null",
                patch.ToJsonString(), null, ct);
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    // ─── Historial (history.json <-> public.history) ───

    private static async Task<int> SyncHistoryAsync(string sinceIso, CancellationToken ct)
    {
        int count = 0;
        var sinceDt = DateTime.TryParse(sinceIso, out var parsed)
            ? parsed.ToUniversalTime()
            : DateTime.UnixEpoch;

        // 1. Pull PRIMERO para evitar re-subir visitas ya presentes
        var remoteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (gs, gBody) = await RestAsync(
            HttpMethod.Get,
            $"/rest/v1/history?user_id=eq.{Uri.EscapeDataString(State.UserId)}&updated_at=gt.{Uri.EscapeDataString(sinceIso)}&deleted_at=is.null&order=visited_at.desc&limit={HistoryPullLimit}&select=url,title,visited_at",
            null, null, ct);

        if (gs is >= 200 and < 300)
        {
            var rows = JsonNode.Parse(gBody) as JsonArray;
            if (rows != null && rows.Count > 0)
            {
                var known = new HashSet<string>(
                    Shared.History.Select(h => $"{h.Url}|{ToUtcIso(h.Time)}"),
                    StringComparer.OrdinalIgnoreCase);

                bool changed = false;
                foreach (var r in rows)
                {
                    string url = r?["url"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(url)) continue;
                    string title = r?["title"]?.GetValue<string>() ?? "";
                    DateTime visitedAt = ParseUtcOrLocal(r?["visited_at"]?.GetValue<string>());
                    string key = $"{url}|{ToUtcIso(visitedAt)}";
                    remoteKeys.Add(key);
                    if (known.Add(key))
                    {
                        Shared.History.Add(new Item { Title = title, Url = url, Time = visitedAt });
                        changed = true;
                        count++;
                    }
                }
                if (changed)
                {
                    Shared.History.Sort((a, b) => b.Time.CompareTo(a.Time));
                    Store.Save("history.json", Shared.History);
                }
            }
        }

        // 2. Push solo entradas nuevas y no duplicadas
        var pushArr = new JsonArray();
        var pushedKeys = new HashSet<string>(remoteKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var it in Shared.History
                     .Where(h => !string.IsNullOrWhiteSpace(h.Url) && h.Time.ToUniversalTime() > sinceDt)
                     .OrderByDescending(h => h.Time)
                     .Take(HistoryPushLimit))
        {
            string iso = ToUtcIso(it.Time);
            string key = $"{it.Url}|{iso}";
            if (!pushedKeys.Add(key)) continue;
            pushArr.Add(new JsonObject
            {
                ["user_id"] = State.UserId,
                ["url"] = it.Url,
                ["title"] = it.Title ?? "",
                ["visited_at"] = iso,
                ["device_id"] = NullIfEmpty(State.DeviceId)
            });
        }
        if (pushArr.Count > 0)
        {
            var (ps, _) = await RestAsync(HttpMethod.Post, "/rest/v1/history", pushArr.ToJsonString(), null, ct);
            if (ps is >= 200 and < 300) count += pushArr.Count;
        }
        return count;
    }

    // ─── Pestañas abiertas del dispositivo (session.json <-> public.open_tabs) ───

    private static async Task<int> SyncOpenTabsAsync(List<Item>? currentOpenTabs, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(State.DeviceId)) return 0;
        var tabs = (currentOpenTabs ?? Extras.LoadSession())
            .Where(t => Extras.IsRestorable(t.Url))
            .ToList();

        // Reemplaza la instantánea de este dispositivo en el servidor
        await RestAsync(
            HttpMethod.Delete,
            $"/rest/v1/open_tabs?user_id=eq.{Uri.EscapeDataString(State.UserId)}&device_id=eq.{Uri.EscapeDataString(State.DeviceId)}",
            null, null, ct);

        if (tabs.Count == 0) return 0;

        var arr = new JsonArray();
        for (int i = 0; i < tabs.Count; i++)
        {
            arr.Add(new JsonObject
            {
                ["user_id"] = State.UserId,
                ["device_id"] = State.DeviceId,
                ["url"] = tabs[i].Url,
                ["title"] = tabs[i].Title ?? "",
                ["position"] = i,
                ["saved_at"] = ToUtcIso(tabs[i].Time)
            });
        }
        var (ps, _) = await RestAsync(HttpMethod.Post, "/rest/v1/open_tabs", arr.ToJsonString(), null, ct);
        return ps is >= 200 and < 300 ? arr.Count : 0;
    }

    /// <summary>Obtiene las pestañas abiertas guardadas por otros dispositivos de tu cuenta.</summary>
    public static async Task<List<Item>> FetchOtherDeviceTabsAsync(CancellationToken ct = default)
    {
        var result = new List<Item>();
        if (!await EnsureValidTokenAsync(ct)) return result;

        string filter = string.IsNullOrEmpty(State.DeviceId)
            ? $"user_id=eq.{Uri.EscapeDataString(State.UserId)}"
            : $"user_id=eq.{Uri.EscapeDataString(State.UserId)}&device_id=neq.{Uri.EscapeDataString(State.DeviceId)}";

        var (gs, gBody) = await RestAsync(
            HttpMethod.Get,
            $"/rest/v1/open_tabs?{filter}&deleted_at=is.null&order=updated_at.desc,position.asc&select=url,title,saved_at",
            null, null, ct);

        if (gs is >= 200 and < 300)
        {
            var rows = JsonNode.Parse(gBody) as JsonArray;
            if (rows != null)
            {
                foreach (var r in rows)
                {
                    string url = r?["url"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(url)) continue;
                    result.Add(new Item
                    {
                        Url = url,
                        Title = r?["title"]?.GetValue<string>() ?? "",
                        Time = ParseUtcOrLocal(r?["saved_at"]?.GetValue<string>())
                    });
                }
            }
        }
        return result;
    }

    // ─── Zoom por sitio (zoom.json <-> public.site_zoom) ───

    private static async Task<int> SyncZoomAsync(string sinceIso, CancellationToken ct)
    {
        int count = 0;
        var local = Store.Load<Dictionary<string, double>>("zoom.json");
        if (local.Count > 0)
        {
            var pushArr = new JsonArray();
            foreach (var kv in local)
            {
                pushArr.Add(new JsonObject
                {
                    ["user_id"] = State.UserId,
                    ["host"] = kv.Key.ToLowerInvariant(),
                    ["zoom_level"] = Math.Clamp(kv.Value, 0.25, 5.0),
                    ["deleted_at"] = null
                });
            }
            var (ps, _) = await RestAsync(
                HttpMethod.Post,
                "/rest/v1/site_zoom?on_conflict=user_id,host",
                pushArr.ToJsonString(),
                "resolution=merge-duplicates",
                ct);
            if (ps is >= 200 and < 300) count += pushArr.Count;
        }

        var (gs, gBody) = await RestAsync(
            HttpMethod.Get,
            $"/rest/v1/site_zoom?user_id=eq.{Uri.EscapeDataString(State.UserId)}&updated_at=gt.{Uri.EscapeDataString(sinceIso)}&select=host,zoom_level,deleted_at",
            null, null, ct);

        if (gs is >= 200 and < 300)
        {
            var rows = JsonNode.Parse(gBody) as JsonArray;
            if (rows != null)
            {
                foreach (var r in rows)
                {
                    string host = r?["host"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(host)) continue;
                    string? deletedAt = r?["deleted_at"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(deletedAt))
                        Extras.SetZoom(host, 1.0);
                    else
                        Extras.SetZoom(host, r?["zoom_level"]?.GetValue<double>() ?? 1.0);
                    count++;
                }
            }
        }
        return count;
    }

    // ─── Reglas de detección (ProviderRules <-> public.provider_rules) ───

    private static async Task<int> SyncProviderRulesAsync(string sinceIso, CancellationToken ct)
    {
        int count = 0;
        var deletedRemote = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Pull PRIMERO (evita revivir reglas borradas en otro equipo)
        var (gs, gBody) = await RestAsync(
            HttpMethod.Get,
            $"/rest/v1/provider_rules?user_id=eq.{Uri.EscapeDataString(State.UserId)}&updated_at=gt.{Uri.EscapeDataString(sinceIso)}&select=rule_id,name,domain,kind,title_sel,number_sel,number_regex,auto,enabled,deleted_at",
            null, null, ct);

        if (gs is >= 200 and < 300)
        {
            var rows = JsonNode.Parse(gBody) as JsonArray;
            if (rows != null && rows.Count > 0)
            {
                bool changed = false;
                var map = Shared.Settings.ProviderRules
                    .Where(x => !string.IsNullOrEmpty(x.Id))
                    .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                foreach (var r in rows)
                {
                    string ruleId = r?["rule_id"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(ruleId)) continue;
                    string? deletedAt = r?["deleted_at"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(deletedAt))
                    {
                        deletedRemote.Add(ruleId);
                        if (map.TryGetValue(ruleId, out var existing))
                        {
                            Shared.Settings.ProviderRules.Remove(existing);
                            map.Remove(ruleId);
                            changed = true;
                        }
                    }
                    else
                    {
                        var pulled = new SiteRule
                        {
                            Id = ruleId,
                            Name = r?["name"]?.GetValue<string>() ?? "",
                            Domain = r?["domain"]?.GetValue<string>() ?? "",
                            Kind = r?["kind"]?.GetValue<string>() ?? "anime",
                            TitleSel = r?["title_sel"]?.GetValue<string>() ?? "",
                            NumberSel = r?["number_sel"]?.GetValue<string>() ?? "",
                            NumberRegex = r?["number_regex"]?.GetValue<string>() ?? "",
                            Auto = r?["auto"]?.GetValue<bool>() ?? false,
                            Enabled = r?["enabled"]?.GetValue<bool>() ?? true
                        };
                        if (map.TryGetValue(ruleId, out var existing))
                        {
                            int idx = Shared.Settings.ProviderRules.IndexOf(existing);
                            if (idx >= 0) Shared.Settings.ProviderRules[idx] = pulled;
                        }
                        else
                        {
                            Shared.Settings.ProviderRules.Add(pulled);
                        }
                        map[ruleId] = pulled;
                        changed = true;
                    }
                    count++;
                }
                if (changed) Store.Save("settings.json", Shared.Settings);
            }
        }

        // 2. Push de reglas locales que no hayan sido borradas remotamente
        var pushArr = new JsonArray();
        foreach (var r in Shared.Settings.ProviderRules.ToList())
        {
            if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Domain) || deletedRemote.Contains(r.Id)) continue;
            pushArr.Add(new JsonObject
            {
                ["user_id"] = State.UserId,
                ["rule_id"] = r.Id,
                ["name"] = r.Name ?? "",
                ["domain"] = r.Domain,
                ["kind"] = r.Kind is "anime" or "donghua" or "manga" ? r.Kind : "anime",
                ["title_sel"] = r.TitleSel ?? "",
                ["number_sel"] = r.NumberSel ?? "",
                ["number_regex"] = r.NumberRegex ?? "",
                ["auto"] = r.Auto,
                ["enabled"] = r.Enabled,
                ["deleted_at"] = null
            });
        }
        if (pushArr.Count > 0)
        {
            var (ps, _) = await RestAsync(
                HttpMethod.Post,
                "/rest/v1/provider_rules?on_conflict=user_id,rule_id",
                pushArr.ToJsonString(),
                "resolution=merge-duplicates",
                ct);
            if (ps is >= 200 and < 300) count += pushArr.Count;
        }
        return count;
    }

    // ─── Biblioteca manga/manhwa/anime/donghua (biblioteca.dat <-> public.library_state) ───

    private static async Task<bool> SyncLibraryAsync(CancellationToken ct)
    {
        string? localText = LibStore.Load("biblioteca.dat");
        string localHash = string.IsNullOrEmpty(localText) ? "" : Sha256Hex(localText);

        var (gs, gBody) = await RestAsync(
            HttpMethod.Get,
            $"/rest/v1/library_state?user_id=eq.{Uri.EscapeDataString(State.UserId)}&select=data,sha256,version,updated_at",
            null, null, ct);

        if (gs is < 200 or >= 300) return false;

        var rows = JsonNode.Parse(gBody) as JsonArray;
        var remote = rows?.Count > 0 ? rows[0] as JsonObject : null;
        string remoteHash = remote?["sha256"]?.GetValue<string>() ?? "";
        string remoteUpdated = remote?["updated_at"]?.GetValue<string>() ?? "";
        long remoteVersion = remote?["version"]?.GetValue<long>() ?? 0;

        // Si el remoto tiene contenido y difiere de local en el primer arranque o tras cambio remoto, descargamos
        if (remote != null &&
            !string.IsNullOrEmpty(remoteHash) &&
            remoteHash != localHash &&
            (string.IsNullOrEmpty(State.LastLibraryUpdatedUtc) ||
             string.Compare(remoteUpdated, State.LastLibraryUpdatedUtc, StringComparison.Ordinal) > 0))
        {
            var dataNode = remote["data"];
            if (dataNode != null)
            {
                string remoteJson = dataNode.ToJsonString();
                LibStore.Save("biblioteca.dat", remoteJson);
                State.LastLibrarySha256 = Sha256Hex(remoteJson);
                State.LastLibraryUpdatedUtc = remoteUpdated;
                SaveState();
                return true;
            }
        }

        // Si hay datos locales y no cambiaron respecto al servidor, no re-subimos
        if (string.IsNullOrEmpty(localText) || localHash == remoteHash)
            return true;

        JsonNode? parsedLocal;
        try { parsedLocal = JsonNode.Parse(localText); }
        catch { return false; }

        var payload = new JsonObject
        {
            ["user_id"] = State.UserId,
            ["data"] = parsedLocal,
            ["sha256"] = localHash,
            ["version"] = remoteVersion + 1,
            ["device_id"] = NullIfEmpty(State.DeviceId)
        };
        var (ps, pBody) = await RestAsync(
            HttpMethod.Post,
            "/rest/v1/library_state?on_conflict=user_id",
            payload.ToJsonString(),
            "resolution=merge-duplicates,return=representation",
            ct);

        if (ps is >= 200 and < 300)
        {
            var pRows = JsonNode.Parse(pBody) as JsonArray;
            State.LastLibrarySha256 = localHash;
            State.LastLibraryUpdatedUtc = pRows?[0]?["updated_at"]?.GetValue<string>() ?? DateTime.UtcNow.ToString("O");
            SaveState();
            return true;
        }
        return false;
    }

    // ─── Respaldo opcional de bóveda cifrada E2E (zero-knowledge) ───

    /// <summary>Sube un respaldo de la bóveda YA cifrado en el cliente (ExportFile).</summary>
    public static async Task<bool> UploadVaultBlobAsync(ExportFile encryptedVault, CancellationToken ct = default)
    {
        if (!await EnsureValidTokenAsync(ct)) return false;
        if (encryptedVault.iter < 100_000 || string.IsNullOrEmpty(encryptedVault.data))
            throw new ArgumentException("El respaldo de la bóveda debe estar cifrado con al menos 100 000 iteraciones.");

        var payload = new JsonObject
        {
            ["user_id"] = State.UserId,
            ["format_version"] = encryptedVault.v,
            ["kdf"] = encryptedVault.kdf,
            ["iterations"] = encryptedVault.iter,
            ["salt"] = encryptedVault.salt,
            ["nonce"] = encryptedVault.nonce,
            ["tag"] = encryptedVault.tag,
            ["ciphertext"] = encryptedVault.data,
            ["device_id"] = NullIfEmpty(State.DeviceId)
        };
        var (status, _) = await RestAsync(
            HttpMethod.Post,
            "/rest/v1/vault_blobs?on_conflict=user_id",
            payload.ToJsonString(),
            "resolution=merge-duplicates",
            ct);
        return status is >= 200 and < 300;
    }

    public static async Task<ExportFile?> DownloadVaultBlobAsync(CancellationToken ct = default)
    {
        if (!await EnsureValidTokenAsync(ct)) return null;
        var (status, body) = await RestAsync(
            HttpMethod.Get,
            $"/rest/v1/vault_blobs?user_id=eq.{Uri.EscapeDataString(State.UserId)}&select=format_version,kdf,iterations,salt,nonce,tag,ciphertext",
            null, null, ct);

        if (status is < 200 or >= 300) return null;
        var rows = JsonNode.Parse(body) as JsonArray;
        var r = rows?.Count > 0 ? rows[0] as JsonObject : null;
        if (r == null) return null;

        return new ExportFile
        {
            v = r["format_version"]?.GetValue<int>() ?? 1,
            kdf = r["kdf"]?.GetValue<string>() ?? "",
            iter = r["iterations"]?.GetValue<int>() ?? 0,
            salt = r["salt"]?.GetValue<string>() ?? "",
            nonce = r["nonce"]?.GetValue<string>() ?? "",
            tag = r["tag"]?.GetValue<string>() ?? "",
            data = r["ciphertext"]?.GetValue<string>() ?? ""
        };
    }

    // ───────────── Helpers HTTP ─────────────

    private static async Task<(int Status, string Body)> SendAuthAsync(
        string path, JsonObject payload, string? bearer, CancellationToken ct, HttpMethod? method = null)
    {
        using var req = new HttpRequestMessage(method ?? HttpMethod.Post, BaseUrl + path);
        req.Headers.Add("apikey", State.PublishableKey);
        if (!string.IsNullOrEmpty(bearer))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

        using var resp = await Http.SendAsync(req, ct);
        return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
    }

    private static async Task<(int Status, string Body)> RestAsync(
        HttpMethod method, string pathAndQuery, string? jsonBody, string? prefer, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, BaseUrl + pathAndQuery);
        req.Headers.Add("apikey", State.PublishableKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", State.AccessToken);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrEmpty(prefer))
            req.Headers.Add("Prefer", prefer);
        if (jsonBody != null)
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        using var resp = await Http.SendAsync(req, ct);
        string text = await resp.Content.ReadAsStringAsync(ct);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            Emit("Sesión no autorizada");
        return ((int)resp.StatusCode, text);
    }

    private static string ExtractError(string body, string fallback)
    {
        string managed = ExtractErrorManaged(body, fallback);
        if (RustSync.ExtractError(body, fallback) is not { } r) return managed;
        if (r != managed) RustCore.ReportMismatch("sync-error-text", "mensaje distinto");
        return RustCore.Active ? r : managed;
    }

    private static string ExtractErrorManaged(string body, string fallback)
    {
        try
        {
            var node = JsonNode.Parse(body) as JsonObject;
            return node?["msg"]?.GetValue<string>()
                   ?? node?["error_description"]?.GetValue<string>()
                   ?? node?["message"]?.GetValue<string>()
                   ?? fallback;
        }
        catch { return fallback; }
    }

    private static string ToUtcIso(DateTime dt)
    {
        var utc = dt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dt, DateTimeKind.Local).ToUniversalTime()
            : dt.ToUniversalTime();
        return utc.ToString("O");
    }

    private static DateTime ParseUtcOrLocal(string? iso)
    {
        if (DateTimeOffset.TryParse(iso, out var dto))
            return dto.LocalDateTime;
        return DateTime.Now;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string Sha256Hex(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
