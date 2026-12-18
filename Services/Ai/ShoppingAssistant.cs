// ======================================================================
// קובץ: Services/Ai/ShoppingAssistant.cs
// עוזר הקניות: שולף מוצרים מהמסד, שולח אותם עם השאלה ל-AI,
// מאמת את מזהי המוצרים שחזרו ומחזיר פרטים מהמסד בלבד.
// ======================================================================

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIShop.Data;
using AIShop.Models;
using Microsoft.EntityFrameworkCore;

namespace AIShop.Services.Ai;

// ---------- DTOs exchanged with the browser (JSON) ----------
public class ChatRequestDto
{
    public string Message { get; set; } = "";
}

public class ChatProductDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public decimal Price { get; set; }
    public decimal? OriginalPrice { get; set; }
    public int Stock { get; set; }
    public string? Specifications { get; set; }
    public string? ImageUrl { get; set; }
    public string DetailsUrl { get; set; } = "";
}

public class ChatResponseDto
{
    public string Answer { get; set; } = "";
    public string Type { get; set; } = "other";
    public List<ChatProductDto> Products { get; set; } = new();
}

/// <summary>
/// Flow (all on the server):
///   1. Retrieve relevant, visible products from the database.
///   2. Send the question + compact product data to the AI API.
///   3. Parse the AI's JSON (answer + product IDs).
///   4. Verify every ID against the database; drop invalid / hidden / deleted / out-of-stock products.
///   5. Return product details from the DATABASE records, never from AI text.
/// The AI has no tools and no write access: it cannot change prices, stock, orders or payments.
/// </summary>
public class ShoppingAssistant
{
    public const int MaxRecommendations = 3;
    private const int MaxProductsInPrompt = 40;
    private const string HistoryKey = "AiChatHistory";
    private const int MaxHistoryMessages = 6;

    private readonly AppDbContext _db;
    private readonly AiChatClient _ai;
    private readonly IHttpContextAccessor _http;
    private readonly ILogger<ShoppingAssistant> _log;

    /// <summary>מקבל את המסד, לקוח ה-AI וה-HttpContext (להיסטוריה ב-Session).</summary>
    public ShoppingAssistant(AppDbContext db, AiChatClient ai, IHttpContextAccessor http, ILogger<ShoppingAssistant> log)
    {
        _db = db;
        _ai = ai;
        _http = http;
        _log = log;
    }

    /// <summary>הזרימה המלאה: שליפת מוצרים → פרומפט → קריאה ל-AI → אימות מזהים (עד 3, במלאי, בתקציב) → תשובה.</summary>
    public async Task<ChatResponseDto> AskAsync(string question, CancellationToken ct)
    {
        // ---- 1. Retrieve candidate products from the DB ----
        var candidates = await RetrieveCandidatesAsync(question, ct);

        // ---- 2. Build the prompt ----
        var messages = new List<ChatMessage> { new("system", SystemPrompt) };
        messages.AddRange(LoadHistory());
        messages.Add(new("user",
            "PRODUCT DATA (from the shop database, JSON lines):\n" + SerializeProducts(candidates) +
            "\n\nCUSTOMER QUESTION:\n" + question));

        // ---- 3. Call the external AI API (throws AiUnavailableException on failure) ----
        var raw = await _ai.CompleteAsync(messages, ct);
        var parsed = ParseAiJson(raw);

        // ---- 4. Verify IDs against the database ----
        var budget = ExtractBudget(question);
        var ids = parsed.ProductIds.Distinct().Take(10).ToList();
        var dbProducts = await _db.Products.AsNoTracking().Include(p => p.Category)
            .Where(p => ids.Contains(p.Id) && !p.IsHidden && !p.IsDeleted)
            .ToListAsync(ct);

        bool isRecommendation = parsed.Type == "recommendation";
        var valid = ids
            .Select(id => dbProducts.FirstOrDefault(p => p.Id == id))
            .Where(p => p != null)
            .Select(p => p!)
            .Where(p => !isRecommendation || p.Stock > 0)                                 // only in-stock recommendations
            .Where(p => !isRecommendation || budget == null || p.CurrentPrice <= budget)  // never contradict the stated budget
            .Take(MaxRecommendations)
            .ToList();

        var answer = parsed.Answer;
        if (isRecommendation && valid.Count == 0)
            answer = "Sorry, no suitable products were found in our shop for your request. "
                     + "Try a different budget, category or feature.";

        SaveHistory(question, answer);

        // ---- 5. Respond with database-backed details ----
        return new ChatResponseDto
        {
            Answer = answer,
            Type = parsed.Type,
            Products = valid.Select(p => new ChatProductDto
            {
                Id = p.Id,
                Name = p.Name,
                Category = p.Category?.Name ?? "",
                Price = p.CurrentPrice,
                OriginalPrice = p.HasActiveDiscount ? p.Price : null,
                Stock = p.Stock,
                Specifications = p.Specifications,
                ImageUrl = p.ImageUrl,
                DetailsUrl = $"/Products/Details/{p.Id}",
            }).ToList(),
        };
    }

    /// <summary>מוחק את היסטוריית השיחה מה-Session.</summary>
    public void ClearHistory() => _http.HttpContext?.Session.Remove(HistoryKey);

    // =====================================================================
    // Retrieval: simple keyword / category / budget scoring (no vector DB needed)
    // =====================================================================
    /// <summary>בוחר אילו מוצרים לשלוח ל-AI: כולם אם יש עד 40, אחרת ה-40 הרלוונטיים ביותר לפי מילים בשאלה.</summary>
    private async Task<List<Product>> RetrieveCandidatesAsync(string question, CancellationToken ct)
    {
        var all = await _db.Products.AsNoTracking().Include(p => p.Category)
            .Where(p => !p.IsHidden && !p.IsDeleted)
            .ToListAsync(ct);

        if (all.Count <= MaxProductsInPrompt) return all;

        var words = Regex.Matches(question.ToLowerInvariant(), @"[\p{L}\p{N}]+")
            .Select(m => m.Value).Where(w => w.Length > 1).ToHashSet();

        int Score(Product p)
        {
            var text = $"{p.Name} {p.Category?.Name} {p.Description} {p.Specifications}".ToLowerInvariant();
            int s = words.Count(w => text.Contains(w));
            if (p.Category != null && words.Any(w => p.Category.Name.ToLowerInvariant().Contains(w.TrimEnd('s')))) s += 3;
            if (words.Any(w => p.Name.ToLowerInvariant().Contains(w))) s += 2;
            return s;
        }

        return all.OrderByDescending(Score).ThenByDescending(p => p.Stock > 0).Take(MaxProductsInPrompt).ToList();
    }

    /// <summary>ממיר את המוצרים לשורות JSON קצרות בשביל הפרומפט.</summary>
    private static string SerializeProducts(IEnumerable<Product> products)
    {
        var sb = new StringBuilder();
        foreach (var p in products)
        {
            sb.AppendLine(JsonSerializer.Serialize(new
            {
                id = p.Id,
                name = p.Name,
                category = p.Category?.Name,
                price = p.CurrentPrice,
                regularPrice = p.HasActiveDiscount ? p.Price : (decimal?)null,
                stock = p.Stock,
                description = p.Description,
                specifications = p.Specifications ?? "",
            }));
        }
        return sb.ToString();
    }

    /// <summary>מזהה תקציב בשאלה ("under $800") כדי לסנן המלצות יקרות מדי.</summary>
    public static decimal? ExtractBudget(string question)
    {
        // The negative look-ahead skips non-money numbers such as "up to 18 hours" or "max 16 GB".
        var m = Regex.Match(question,
            @"(?:under|below|less than|cheaper than|up to|max(?:imum)?|at most|budget(?: of| is)?|<=?)\s*\$?\s*" +
            @"(\d{1,3}(?:,\d{3})+|\d+(?:\.\d+)?)(?![\d.,])\s*(k\b)?" +
            @"(?!\s*(?:gb|tb|mb|hours?|hrs?|h\b|days?|mm|mah|hz|kg|g\b|w\b|inch|""|%|mp|units?|pcs))",
            RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        if (!decimal.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var v))
            return null;
        if (m.Groups[2].Success) v *= 1000;
        return v;
    }

    // =====================================================================
    // AI response parsing (defensive: models sometimes wrap JSON in text/markdown)
    // =====================================================================
    /// <summary>התשובה של ה-AI אחרי פענוח: סוג, טקסט ומזהי מוצרים.</summary>
    private record ParsedAi(string Type, string Answer, List<int> ProductIds);

    /// <summary>מפענח את ה-JSON שה-AI החזיר, גם אם הוא עטוף בטקסט נוסף.</summary>
    private ParsedAi ParseAiJson(string raw)
    {
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
            return new ParsedAi("other", raw.Trim(), new());

        try
        {
            using var doc = JsonDocument.Parse(raw[start..(end + 1)]);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString()!.ToLowerInvariant() : "other";
            string answer = root.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String
                ? a.GetString()! : "";
            var ids = new List<int>();
            if (root.TryGetProperty("productIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n)) ids.Add(n);
                    else if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var s)) ids.Add(s);
                }
            return new ParsedAi(type, string.IsNullOrWhiteSpace(answer) ? "Here is what I found." : answer, ids);
        }
        catch (JsonException ex)
        {
            _log.LogWarning(ex, "AI returned non-JSON content");
            return new ParsedAi("other", raw.Trim(), new());
        }
    }

    // =====================================================================
    // Conversation history (bonus): last few turns kept in the session
    // =====================================================================
    /// <summary>טוען את היסטוריית השיחה מה-Session.</summary>
    private List<ChatMessage> LoadHistory()
    {
        var json = _http.HttpContext?.Session.GetString(HistoryKey);
        return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<List<ChatMessage>>(json) ?? new();
    }

    /// <summary>שומר את השאלה והתשובה ב-Session (עד 6 הודעות אחרונות).</summary>
    private void SaveHistory(string question, string answer)
    {
        var session = _http.HttpContext?.Session;
        if (session == null) return;
        var history = LoadHistory();
        history.Add(new ChatMessage("user", question));
        history.Add(new ChatMessage("assistant", answer));
        if (history.Count > MaxHistoryMessages) history = history.Skip(history.Count - MaxHistoryMessages).ToList();
        session.SetString(HistoryKey, JsonSerializer.Serialize(history));
    }

    private const string SystemPrompt = """
        You are the shopping assistant of "AIShop", an online electronics store.
        You only know the products listed in PRODUCT DATA. Each line is one product with: id, name, category,
        price (current price in USD, already discounted if a discount is active), regularPrice (only when discounted),
        stock (units available), description and specifications.

        Rules:
        1. Use ONLY the given product data. Never invent products, prices, stock levels or specifications.
        2. If the customer asks about a specification that is not in a product's specifications or description,
           say explicitly that this information is not available for that product.
        3. Recommendations: suggest at most 3 products, only with stock > 0, and only products that satisfy ALL stated
           requirements (category, budget compared with "price", features such as RAM, storage, noise cancelling...).
           Never suggest a product that clearly contradicts a requirement. If nothing matches, return an empty
           productIds list and say that no suitable product was found.
        4. Comparisons: compare the requested products using their prices and the relevant specifications only.
        5. You cannot change prices, stock, orders or payments, and you cannot place orders. If asked, explain that the
           customer can do this on the website.
        6. Answer in the same language as the customer, briefly (at most about 120 words). Refer to products by name.
        7. Politely decline questions unrelated to shopping in this store.

        Respond with a single JSON object and nothing else, in this exact shape:
        {"type": "recommendation" | "comparison" | "info" | "other",
         "answer": "<your answer to the customer>",
         "productIds": [<ids of the products your answer is about, at most 3>]}
        """;
}
