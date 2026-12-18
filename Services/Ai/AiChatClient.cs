// ======================================================================
// קובץ: Services/Ai/AiChatClient.cs
// לקוח HTTP בצד השרת לשירות AI תואם OpenAI (Groq). המפתח נשאר בשרת ולא מגיע לדפדפן.
// ======================================================================

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace AIShop.Services.Ai;

public class AiOptions
{
    /// <summary>OpenAI-compatible base URL, e.g. https://generativelanguage.googleapis.com/v1beta/openai</summary>
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>Keep this in user-secrets or an environment variable, never in source control or the browser.</summary>
    public string ApiKey { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 20;
    /// <summary>Ask the provider for a JSON object response (supported by Gemini, Groq, OpenAI, Ollama).</summary>
    public bool UseJsonMode { get; set; } = true;
}

/// <summary>Runtime switch an admin can flip to demonstrate an AI outage during the defense.</summary>
public class AiDemoState
{
    public volatile bool SimulateFailure;
}

public class AiUnavailableException : Exception
{
    /// <summary>חריגה שמסמנת שה-AI לא זמין (חיבור, timeout, שגיאת HTTP או תשובה לא תקינה).</summary>
    public AiUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>הודעה אחת בשיחה עם ה-AI: תפקיד (system/user/assistant) ותוכן.</summary>
public record ChatMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

/// <summary>Server-side HTTP client for any OpenAI-compatible Chat Completions endpoint.</summary>
public class AiChatClient
{
    private readonly HttpClient _http;
    private readonly AiOptions _opt;
    private readonly AiDemoState _demo;
    private readonly ILogger<AiChatClient> _log;

    /// <summary>מקבל HttpClient, את ההגדרות (כתובת, מודל, מפתח) ואת מתג התקלה; קובע timeout.</summary>
    public AiChatClient(HttpClient http, IOptions<AiOptions> opt, AiDemoState demo, ILogger<AiChatClient> log)
    {
        _http = http;
        _opt = opt.Value;
        _demo = demo;
        _log = log;
        _http.Timeout = TimeSpan.FromSeconds(Math.Clamp(_opt.TimeoutSeconds, 3, 120));
    }

    /// <summary>שולח POST ל-/chat/completions ומחזיר את טקסט התשובה; כל תקלה הופכת ל-AiUnavailableException.</summary>
    public async Task<string> CompleteAsync(IEnumerable<ChatMessage> messages, CancellationToken ct = default)
    {
        if (_demo.SimulateFailure)
            throw new AiUnavailableException("Simulated AI outage (enabled by the administrator).");
        if (string.IsNullOrWhiteSpace(_opt.BaseUrl) || string.IsNullOrWhiteSpace(_opt.Model))
            throw new AiUnavailableException("The AI service is not configured (Ai:BaseUrl / Ai:Model).");

        var body = new Dictionary<string, object>
        {
            ["model"] = _opt.Model,
            ["messages"] = messages,
            ["temperature"] = 0.2,
        };
        if (_opt.UseJsonMode) body["response_format"] = new { type = "json_object" };

        var url = _opt.BaseUrl.TrimEnd('/') + "/chat/completions";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(_opt.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiUnavailableException($"The AI service did not answer within {_opt.TimeoutSeconds} seconds.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiUnavailableException("Could not connect to the AI service.", ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _log.LogWarning("AI API returned {Status}: {Body}", (int)response.StatusCode,
                    text.Length > 500 ? text[..500] : text);
                throw new AiUnavailableException($"The AI service returned HTTP {(int)response.StatusCode}.");
            }
            try
            {
                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                throw new AiUnavailableException("The AI service returned an unexpected response.", ex);
            }
        }
    }
}
