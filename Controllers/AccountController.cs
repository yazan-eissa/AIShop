// ======================================================================
// קובץ: Controllers/AccountController.cs
// Controller של הרשמה, התחברות והתנתקות (ASP.NET Core Identity).
// ======================================================================

using AIShop.Models;
using AIShop.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace AIShop.Controllers;

public class AccountController : Controller
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly SignInManager<ApplicationUser> _signIn;
    private readonly CartService _cart;

    /// <summary>מקבל את שירותי Identity ואת שירות העגלה דרך Dependency Injection.</summary>
    public AccountController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, CartService cart)
    {
        _users = users;
        _signIn = signIn;
        _cart = cart;
    }

    /// <summary>GET — מציג את טופס ההרשמה.</summary>
    [HttpGet, AllowAnonymous]
    public IActionResult Register(string? returnUrl = null) => View(new RegisterViewModel { ReturnUrl = returnUrl });

    /// <summary>POST — יוצר משתמש חדש בתפקיד Customer, מחבר אותו ומעביר אליו את עגלת האורח.</summary>
    [HttpPost, AllowAnonymous, ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel vm)
    {
        if (!ModelState.IsValid) return View(vm);

        var user = new ApplicationUser { UserName = vm.Email, Email = vm.Email, FullName = vm.FullName.Trim() };
        var result = await _users.CreateAsync(user, vm.Password);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError(string.Empty, e.Description);
            return View(vm);
        }
        await _users.AddToRoleAsync(user, Roles.Customer); // everyone who registers is a Customer

        await _signIn.SignInAsync(user, isPersistent: false);
        await _cart.MergeGuestCartAsync(user.Id);
        TempData["Success"] = $"Welcome, {user.FullName}! Your account was created.";
        return RedirectToLocal(vm.ReturnUrl);
    }

    /// <summary>GET — מציג את טופס ההתחברות.</summary>
    [HttpGet, AllowAnonymous]
    public IActionResult Login(string? returnUrl = null) => View(new LoginViewModel { ReturnUrl = returnUrl });

    /// <summary>POST — בודק סיסמה (נעילה אחרי 5 ניסיונות), מחבר ומעביר את עגלת האורח למסד.</summary>
    [HttpPost, AllowAnonymous, ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel vm)
    {
        if (!ModelState.IsValid) return View(vm);

        var result = await _signIn.PasswordSignInAsync(vm.Email, vm.Password, vm.RememberMe, lockoutOnFailure: true);
        if (result.IsLockedOut)
        {
            ModelState.AddModelError(string.Empty, "Too many failed attempts. The account is locked for a few minutes.");
            return View(vm);
        }
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, "Invalid email or password.");
            return View(vm);
        }

        var user = await _users.FindByEmailAsync(vm.Email);
        if (user != null) await _cart.MergeGuestCartAsync(user.Id);
        return RedirectToLocal(vm.ReturnUrl);
    }

    /// <summary>POST — מנתק את המשתמש ומנקה את ה-Session.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await _signIn.SignOutAsync();
        HttpContext.Session.Clear();
        return RedirectToAction("Index", "Home");
    }

    /// <summary>דף 403 למשתמש מחובר שאין לו הרשאה.</summary>
    [HttpGet, AllowAnonymous]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View();
    }

    /// <summary>מפנה לכתובת חזרה רק אם היא בתוך האתר (מונע Open Redirect).</summary>
    private IActionResult RedirectToLocal(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction("Index", "Home");
}
