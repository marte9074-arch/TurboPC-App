using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TurboPCMobile;

public sealed class PcClient
{
    private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

    private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    };

    public string Normalize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return "http://192.168.101.83:8138";
        }

        string value = url.Trim();
        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            value = "http://" + value;
        }

        return value.TrimEnd('/');
    }

    public async Task<PcStats> GetStatsAsync(string? baseUrl, CancellationToken cancellationToken = default)
    {
        string url = Normalize(baseUrl) + "/stats";

        using var response = await Http
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        var stats = await JsonSerializer
            .DeserializeAsync<PcStats>(stream, Options, cancellationToken)
            .ConfigureAwait(false);

        return stats ?? throw new InvalidOperationException("Respuesta vacía del PC");
    }

    public async Task<byte[]> GetFrameAsync(string? baseUrl, CancellationToken cancellationToken = default)
    {
        string url = Normalize(baseUrl) + "/frame";
        return await Http.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
    }
}
