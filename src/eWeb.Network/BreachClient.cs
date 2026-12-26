using System.Security.Cryptography;
using System.Text;
using eWeb.Core;

namespace eWeb.Network;

/// <summary>Uses the Pwned Passwords service of haveibeenpwned.com, which never learns the password or its full hash.</summary>
public sealed class BreachClient(HttpClient http) : IBreachClient
{
    public async Task<int> CountAsync(string password, CancellationToken cancellationToken)
    {
        // The service is indexed by SHA-1. The hash protects nothing here, it only names an entry in the list.
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.pwnedpasswords.com/range/{hash[..5]}");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        // Makes every answer look about the same size to anyone watching the connection.
        request.Headers.Add("Add-Padding", "true");
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var answer = await response.Content.ReadAsStringAsync(cancellationToken);
        foreach (var line in answer.AsSpan().EnumerateLines())
            if (line.Length > 36 && line[35] == ':' && line[..35].Equals(hash.AsSpan(5), StringComparison.OrdinalIgnoreCase) && int.TryParse(line[36..].Trim(), out var count)) return count;
        return 0;
    }
}
