// ======================================================================
// קובץ: Controllers/ChatController.cs
// Controller של עוזר ה-AI. הדפדפן שולח JSON לכאן, והשרת בלבד מדבר עם שירות ה-AI.
// ======================================================================

using AIShop.Services.Ai;
using Microsoft.AspNetCore.Mvc;

namespace AIShop.Controllers;

/// <summary>
/// AI shopping assistant endpoint. Open to guests and customers.
/// Browser  --POST JSON-->  /Chat/Ask (this MVC server)  --HTTPS JSON-->  external AI API
/// The browser never talks to the AI API and never sees the API key.
/// </summary>
public class ChatController : Controller
{
    private const int MaxMessageLength = 500;
    private readonly ShoppingAssistant _assistant;
    private readonly ILogger<ChatController> _log;

    /// <summary>מקבל את שירות העוזר ואת ה-Logger דרך Dependency Injection.</summary>
    public ChatController(ShoppingAssistant assistant, ILogger<ChatController> log)
    {
        _assistant = assistant;
        _log = log;
    }

    // POST /Chat/Ask   body: {"message":"Laptop under $800 with 16 GB RAM"}
    /// <summary>POST /Chat/Ask — מקבל שאלה ב-JSON ומחזיר תשובה (200), שגיאת קלט (400) או AI לא זמין (503).</summary>
    [HttpPost, ValidateAntiForgeryToken]
    [Produces("application/json")]
    public async Task<IActionResult> Ask([FromBody] ChatRequestDto request, CancellationToken ct)
    {
        var message = request?.Message?.Trim() ?? "";
        if (message.Length == 0)
            return BadRequest(new { error = "Please type a question." });                       // 400
        if (message.Length > MaxMessageLength)
            return BadRequest(new { error = $"Please keep your question under {MaxMessageLength} characters." });

        try
        {
            ChatResponseDto response = await _assistant.AskAsync(message, ct);
            return Ok(response);                                                                 // 200
        }
        catch (AiUnavailableException ex)
        {
            _log.LogWarning(ex, "AI assistant unavailable");
            // 503: the chat shows an error, but browsing/cart/checkout keep working normally.
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "The AI assistant is temporarily unavailable. You can keep browsing and shopping as usual.",
                detail = ex.Message,
            });
        }
    }

    // POST /Chat/Reset → clears the conversation history kept in the session
    /// <summary>POST /Chat/Reset — מוחק את היסטוריית השיחה מה-Session.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Reset()
    {
        _assistant.ClearHistory();
        return NoContent();                                                                      // 204
    }
}
