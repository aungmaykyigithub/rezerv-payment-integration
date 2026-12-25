namespace RezervPayment.Infrastructure.TwoC2P;

public sealed class TwoC2POptions
{
    public string MerchantId { get; init; } = "";
    public string SecretKey { get; init; } = "";
    public string FrontendReturnUrl { get; init; } = "";
    public string BackendReturnUrl { get; init; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(MerchantId)
        && !string.IsNullOrWhiteSpace(SecretKey) && SecretKey.Length >= 32
        && IsCallback(FrontendReturnUrl) && IsCallback(BackendReturnUrl);

    private static bool IsCallback(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == "https" || (uri.IsLoopback && uri.Scheme == "http"))
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;
}
