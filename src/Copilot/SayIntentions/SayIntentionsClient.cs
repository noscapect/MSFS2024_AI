using System.Net.Http;
using Msfs2024Ai.Copilot.Diagnostics;

namespace Msfs2024Ai.Copilot.SayIntentions;

internal sealed class SayIntentionsClient : IDisposable
{
    private static readonly Uri LocalFlightEndpoint =
        new("http://127.0.0.1:63287/flightJSON");

    private readonly HttpClient _localClient;
    private readonly HttpClient _apiClient;
    private int _lastMasterVolume = -1;

    public SayIntentionsClient()
        : this(new HttpClientHandler(), new HttpClientHandler())
    {
    }

    internal SayIntentionsClient(
        HttpMessageHandler localHandler,
        HttpMessageHandler apiHandler)
    {
        _localClient = new HttpClient(localHandler) { Timeout = TimeSpan.FromSeconds(2) };
        _apiClient = new HttpClient(apiHandler) { Timeout = TimeSpan.FromSeconds(6) };
        _apiClient.DefaultRequestHeaders.UserAgent.ParseAdd("MSFS2024-Virtual-First-Officer/0.9.8");
    }

    public async Task<SayIntentionsDiscoveryResult> DiscoverAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _localClient
                .GetAsync(LocalFlightEndpoint, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return SayIntentionsDiscoveryResult.ClientUnavailable();
            }

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return SayIntentionsFlightContext.TryParse(json, out var context)
                ? SayIntentionsDiscoveryResult.Connected(context!)
                : SayIntentionsDiscoveryResult.NoActiveFlight();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return SayIntentionsDiscoveryResult.ClientUnavailable();
        }
        catch (HttpRequestException)
        {
            return SayIntentionsDiscoveryResult.ClientUnavailable();
        }
    }

    internal void LogMasterVolume()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SayIntentionsAI", "config.ini");
        try
        {
            const string prefix = "MASTER_VOL=";
            foreach (var line in File.ReadLines(path))
            {
                var setting = line.Trim();
                if (!setting.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (int.TryParse(setting.Substring(prefix.Length), out var volume) && volume is >= 0 and <= 100
                    && volume != _lastMasterVolume)
                {
                    AppLog.Write(_lastMasterVolume < 0
                        ? $"SayIntentions saved master volume observed at {volume}%."
                        : $"SayIntentions saved master volume changed from {_lastMasterVolume}% to {volume}%.");
                    _lastMasterVolume = volume;
                }
                break;
            }
        }
        catch (IOException)
        {
            // The client may be rewriting its settings. Check again on the next poll.
        }
        catch (UnauthorizedAccessException)
        {
            // Settings diagnostics are optional.
        }
    }

    public async Task<bool> SayCopilotCalloutAsync(
        SayIntentionsFlightContext context,
        string phrase,
        CancellationToken cancellationToken = default)
    {
        return await SendIntercomMessageAsync(
                context,
                "INTERCOM1_IN",
                phrase,
                exactPhrase: true,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> AskCopilotAsync(
        SayIntentionsFlightContext context,
        string instruction,
        CancellationToken cancellationToken = default)
    {
        // This is a private pilot-to-copilot instruction. SayIntentions owns
        // the resulting radio phrase, copilot audio, tuning, readbacks, and
        // ATC exchange; the VFO never injects a COM transmission itself.
        return await SendIntercomMessageAsync(
                context,
                "INTERCOM1",
                instruction,
                exactPhrase: false,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> TriggerCopilotActionAsync(
        SayIntentionsFlightContext context,
        string actionName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actionName) || actionName.Length > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(actionName));
        }

        var json = await GetSapiJsonAsync(
                context,
                "sendCallback",
                new Dictionary<string, string>
                {
                    ["event"] = "copilot_request",
                    ["action_name"] = actionName
                },
                cancellationToken)
            .ConfigureAwait(false);
        return !ContainsError(json);
    }

    private async Task<bool> SendIntercomMessageAsync(
        SayIntentionsFlightContext context,
        string channel,
        string phrase,
        bool exactPhrase,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(phrase) || phrase.Length > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(phrase));
        }

        var endpoint = new Uri(context.ApiHost, "sapi/sayAs");
        var query = "api_key=" + Uri.EscapeDataString(context.ApiKey)
                    + "&channel=" + channel
                    + "&message=" + Uri.EscapeDataString(phrase);
        if (exactPhrase)
        {
            // SayIntentions supports rephrase only on inbound (_IN) channels.
            query += "&rephrase=0";
        }

        var uri = new UriBuilder(endpoint) { Query = query }.Uri;

        using var response = await _apiClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return !ContainsError(json);
    }

    public async Task<SayIntentionsWeatherResult> GetWeatherAsync(
        SayIntentionsFlightContext context,
        CancellationToken cancellationToken = default)
    {
        var airports = new[] { context.OriginIcao, context.DestinationIcao }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (airports.Length == 0)
        {
            return new SayIntentionsWeatherResult();
        }

        var json = await GetSapiJsonAsync(
                context,
                "getWX",
                new Dictionary<string, string>
                {
                    ["icao"] = string.Join(",", airports),
                    ["with_comms"] = "1"
                },
                cancellationToken)
            .ConfigureAwait(false);
        return SayIntentionsResponseParser.ParseWeather(json);
    }

    public async Task<IReadOnlyList<SayIntentionsCommunication>> GetCommunicationsAsync(
        SayIntentionsFlightContext context,
        CancellationToken cancellationToken = default)
    {
        var json = await GetSapiJsonAsync(
                context,
                "getCommsHistory",
                null,
                cancellationToken)
            .ConfigureAwait(false);
        return SayIntentionsResponseParser.ParseCommunications(json);
    }

    public async Task<bool> SetCopilotCommunicationsAsync(
        SayIntentionsFlightContext context,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        AppLog.Write($"SayIntentions communications request SIAI_COPILOT={(enabled ? 1 : 0)}.");
        var json = await GetSapiJsonAsync(
                context,
                "setVar",
                new Dictionary<string, string>
                {
                    ["var"] = "SIAI_COPILOT",
                    ["value"] = enabled ? "1" : "0",
                    ["category"] = "L"
                },
                cancellationToken)
            .ConfigureAwait(false);
        return !ContainsError(json);
    }

    public async Task<SayIntentionsParking?> GetParkingAsync(
        SayIntentionsFlightContext context,
        CancellationToken cancellationToken = default)
    {
        var json = await GetSapiJsonAsync(
                context,
                "getParking",
                null,
                cancellationToken)
            .ConfigureAwait(false);
        return SayIntentionsResponseParser.ParseParking(json);
    }

    private async Task<string> GetSapiJsonAsync(
        SayIntentionsFlightContext context,
        string endpointName,
        IReadOnlyDictionary<string, string>? parameters,
        CancellationToken cancellationToken)
    {
        var query = new List<string>
        {
            "api_key=" + Uri.EscapeDataString(context.ApiKey)
        };
        if (parameters != null)
        {
            query.AddRange(parameters.Select(
                pair => Uri.EscapeDataString(pair.Key)
                        + "=" + Uri.EscapeDataString(pair.Value)));
        }

        var uri = new UriBuilder(new Uri(context.ApiHost, "sapi/" + endpointName))
        {
            Query = string.Join("&", query)
        }.Uri;
        using var response = await _apiClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"SayIntentions returned HTTP {(int)response.StatusCode}.");
        }

        return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
    }

    private static bool ContainsError(string json) =>
        !string.IsNullOrWhiteSpace(json)
        && json.IndexOf("\"error\"", StringComparison.OrdinalIgnoreCase) >= 0;

    public void Dispose()
    {
        _localClient.Dispose();
        _apiClient.Dispose();
    }
}

internal enum SayIntentionsConnectionState
{
    ClientUnavailable,
    NoActiveFlight,
    Connected
}

internal sealed class SayIntentionsDiscoveryResult
{
    private SayIntentionsDiscoveryResult(
        SayIntentionsConnectionState state,
        SayIntentionsFlightContext? context)
    {
        State = state;
        Context = context;
    }

    public SayIntentionsConnectionState State { get; }
    public SayIntentionsFlightContext? Context { get; }

    public static SayIntentionsDiscoveryResult ClientUnavailable() =>
        new(SayIntentionsConnectionState.ClientUnavailable, null);

    public static SayIntentionsDiscoveryResult NoActiveFlight() =>
        new(SayIntentionsConnectionState.NoActiveFlight, null);

    public static SayIntentionsDiscoveryResult Connected(SayIntentionsFlightContext context) =>
        new(SayIntentionsConnectionState.Connected, context);
}
