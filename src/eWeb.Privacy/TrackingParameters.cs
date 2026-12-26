namespace eWeb.Privacy;

/// <summary>Removes address parameters whose only purpose is to recognise the visitor or the campaign.</summary>
internal sealed class TrackingParameters
{
    private static readonly string[] BuiltIn =
    [
        "utm_*", "fbclid", "gclid", "gbraid", "wbraid", "dclid", "msclkid", "yclid", "ysclid", "twclid", "ttclid", "igshid", "mc_eid", "_hsenc", "_hsmi", "mkt_tok",
        "oly_anon_id", "oly_enc_id", "vero_id", "srsltid", "_openstat", "wickedid",
    ];

    // Sign-in, payment and signed addresses can be checked as a whole by the site, so nothing in them is touched.
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "redirect_uri", "client_id", "response_type", "code_challenge", "samlrequest", "samlresponse", "id_token", "openid.mode",
        "signature", "sig", "hmac", "x-amz-signature", "x-goog-signature", "payment_intent", "session_id", "token",
    };

    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _prefixes = [];

    /// <param name="extra">More names separated by spaces, where a final * covers every ending.</param>
    public TrackingParameters(string extra)
    {
        foreach (var name in BuiltIn.Concat(extra.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
        {
            if (name.EndsWith('*')) _prefixes.Add(name.TrimEnd('*'));
            else _names.Add(name);
        }
    }

    public Uri Remove(Uri address)
    {
        if (address.Query.Length < 2 || address.Scheme is not ("http" or "https")) return address;
        var fields = address.Query[1..].Split('&');
        var kept = new List<string>(fields.Length);
        foreach (var field in fields)
        {
            var name = Uri.UnescapeDataString(field.IndexOf('=') is >= 0 and var equals ? field[..equals] : field);
            if (Protected.Contains(name)) return address;
            if (!IsTracking(name)) kept.Add(field);
        }
        if (kept.Count == fields.Length) return address;

        // The rest is copied as it was, because sites may depend on its order and encoding.
        var text = address.AbsoluteUri;
        var start = text.IndexOf('?');
        return new Uri(text[..start] + (kept.Count > 0 ? "?" + string.Join('&', kept) : "") + address.Fragment);
    }

    private bool IsTracking(string name) => _names.Contains(name) || _prefixes.Exists(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
}
