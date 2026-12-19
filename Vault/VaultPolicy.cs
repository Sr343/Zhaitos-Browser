// Zhaid Browser - Verificación de usuario y política de guardado
namespace ZhaidBrowser.Security.Vault;

public interface IUserPresenceVerifier
{
    Task<bool> VerifyAsync(string reason, CancellationToken cancellationToken = default);
}

public sealed class NoUserPresenceVerifier : IUserPresenceVerifier
{
    public Task<bool> VerifyAsync(string reason, CancellationToken cancellationToken = default) =>
        Task.FromResult(true);
}

public sealed record CredentialSaveContext(
    string PageUrl,
    string? FormActionUrl,
    bool IsPrivateWindow,
    bool IsTopLevelFrame,
    bool CertificateValid,
    bool NavigationFlaggedUnsafe);

public sealed record CredentialPolicyDecision(
    bool Allowed,
    string Reason,
    bool RequiresExtraConfirmation = false);

public static class CredentialSavePolicy
{
    /// <summary>Fase 2: la politica se evalua tambien en Rust (shadow/on). "Nunca guardar" sigue en C#.</summary>
    public static CredentialPolicyDecision Evaluate(CredentialSaveContext ctx, PasswordVault? vault = null)
    {
        var managed = EvaluateManaged(ctx, vault);
        if (!RustCore.TryPolicy(ctx.PageUrl, ctx.FormActionUrl, ctx.IsPrivateWindow, ctx.IsTopLevelFrame,
                ctx.CertificateValid, ctx.NavigationFlaggedUnsafe, out bool allowed, out int reason,
                out bool confirm, out int originError))
            return managed;

        CredentialPolicyDecision rust;
        if (!allowed)
            rust = Deny(RustCore.PolicyMessage(reason, originError));
        else if (vault is { IsUnlocked: true } && vault.IsNeverSave(ctx.PageUrl))
            rust = Deny("Sitio marcado como \"Nunca guardar\".");
        else if (confirm)
            rust = new CredentialPolicyDecision(true,
                "Dominio internacionalizado: verifique que el sitio es el correcto.", RequiresExtraConfirmation: true);
        else
            rust = new CredentialPolicyDecision(true, "Permitido.");

        if (rust != managed)
            RustCore.ReportMismatch("policy", $"csharp={managed.Allowed} rust={rust.Allowed} motivo={reason}");
        return RustCore.Active ? rust : managed;
    }

    private static CredentialPolicyDecision EvaluateManaged(CredentialSaveContext ctx, PasswordVault? vault)
    {
        if (ctx.IsPrivateWindow)
            return Deny("En ventanas privadas no se guardan credenciales.");
        if (!ctx.IsTopLevelFrame)
            return Deny("El formulario está dentro de un iframe.");
        if (!ctx.CertificateValid)
            return Deny("El certificado del sitio no es válido.");
        if (ctx.NavigationFlaggedUnsafe)
            return Deny("El sitio fue marcado como peligroso.");

        if (!OriginNormalizer.TryNormalize(ctx.PageUrl, out var origin, out var error))
            return Deny(error ?? "Origen no válido.");

        if (!string.IsNullOrWhiteSpace(ctx.FormActionUrl))
        {
            if (!OriginNormalizer.TryNormalize(ctx.FormActionUrl, out var action, out _))
                return Deny("El formulario envía los datos a un destino que no es HTTPS.");
            if (!string.Equals(action, origin, StringComparison.Ordinal))
                return Deny("El formulario envía la contraseña a otro sitio.");
        }

        if (vault is { IsUnlocked: true } && vault.IsNeverSave(ctx.PageUrl))
            return Deny("Sitio marcado como \"Nunca guardar\".");

        if (OriginNormalizer.IsSuspicious(origin))
            return new CredentialPolicyDecision(true,
                "Dominio internacionalizado: verifique que el sitio es el correcto.", RequiresExtraConfirmation: true);

        return new CredentialPolicyDecision(true, "Permitido.");
    }

    private static CredentialPolicyDecision Deny(string reason) => new(false, reason);
}
