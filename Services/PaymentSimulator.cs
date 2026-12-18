// ======================================================================
// קובץ: Services/PaymentSimulator.cs
// סימולטור תשלום: ולידציה של פרטי הכרטיס ותוצאה צפויה לפי ארבע הספרות האחרונות.
// מספר הכרטיס וה-CVV לא נשמרים ולא נכתבים ללוג.
// ======================================================================

using System.Globalization;

namespace AIShop.Services;

public class PaymentInput
{
    public string CardholderName { get; set; } = "";
    public string CardNumber { get; set; } = "";
    public string Expiry { get; set; } = "";   // MM/YY
    public string Cvv { get; set; } = "";
}

/// <summary>תוצאת החיוב: אושר/נדחה, הודעה וארבע הספרות האחרונות.</summary>
public record PaymentResult(bool Approved, string Message, string? Last4);

/// <summary>
/// Simulated payment gateway with a predictable rule, so success and failure can be demonstrated at the defense:
///   • 4242 4242 4242 4242 (or any other valid card)  → approved
///   • 4000 0000 0000 0002 (any card ending in 0002)   → declined: insufficient funds
///   • 4000 0000 0000 0069 (any card ending in 0069)   → declined: card expired at issuer
/// Card number and CVV are only used in memory and are never stored or logged.
/// </summary>
public class PaymentSimulator
{
    /// <summary>בודק שם, 16 ספרות, Luhn, תוקף עתידי ו-CVV של 3 ספרות.</summary>
    public List<string> Validate(PaymentInput input)
    {
        var errors = new List<string>();
        var digits = new string((input.CardNumber ?? "").Where(char.IsDigit).ToArray());

        if (string.IsNullOrWhiteSpace(input.CardholderName) || input.CardholderName.Trim().Length < 3)
            errors.Add("Please enter the cardholder name as it appears on the card.");

        if (digits.Length != 16)
            errors.Add("The card number must contain exactly 16 digits.");
        else if (!LuhnValid(digits))
            errors.Add("The card number is not valid (checksum failed).");

        if (!DateTime.TryParseExact(input.Expiry?.Trim(), "MM/yy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exp))
            errors.Add("Expiry date must be in MM/YY format.");
        else
        {
            var endOfMonth = new DateTime(exp.Year, exp.Month, 1).AddMonths(1);
            if (endOfMonth <= DateTime.Now) errors.Add("The card has expired.");
        }

        if (input.Cvv is null || input.Cvv.Length != 3 || !input.Cvv.All(char.IsDigit))
            errors.Add("CVV must be 3 digits.");

        return errors;
    }

    /// <summary>מחייב (מדומה): כרטיס שמסתיים ב-0002 או ב-0069 נדחה, כל השאר מאושר.</summary>
    public PaymentResult Charge(PaymentInput input, decimal amount)
    {
        var digits = new string(input.CardNumber.Where(char.IsDigit).ToArray());
        var last4 = digits[^4..];
        return last4 switch
        {
            "0002" => new PaymentResult(false, "Payment declined by the bank: insufficient funds.", last4),
            "0069" => new PaymentResult(false, "Payment declined: the issuer reports this card as expired.", last4),
            _ => new PaymentResult(true, $"Payment of ${amount:N2} approved.", last4),
        };
    }

    /// <summary>בדיקת ספרת ביקורת (אלגוריתם Luhn) של מספר הכרטיס.</summary>
    private static bool LuhnValid(string digits)
    {
        int sum = 0; bool dbl = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int d = digits[i] - '0';
            if (dbl) { d *= 2; if (d > 9) d -= 9; }
            sum += d; dbl = !dbl;
        }
        return sum % 10 == 0;
    }
}
