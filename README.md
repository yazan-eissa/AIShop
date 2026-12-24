# AIShop — AI-Powered Online Shop

An online electronics shop with an AI shopping assistant that recommends only real products from the shop's database.
Course project, Introduction to Computer Communications.

**Highlights**
- AI assistant grounded in the product database: every product ID the model returns is checked against the DB, and the shop keeps working when the AI is down
- Safe checkout: atomic stock update in a transaction, idempotent orders (no double order on a double click) and server-side re-pricing
- Role-based admin with ASP.NET Core Identity, soft delete that keeps order history, and stock and price rules enforced in code and in DB CHECK constraints

**Stack:** ASP.NET Core 8 MVC · C# · Entity Framework Core 8 (Oracle provider) · ASP.NET Core Identity · Bootstrap 5

---

## 1. Prerequisites

| Tool | Notes |
|---|---|
| .NET 8 SDK | `dotnet --version` should print 8.x |
| Oracle Database 21c XE **or** 23ai Free | local install or Docker (see below), version 12.2+ required |
| EF Core CLI | `dotnet tool install --global dotnet-ef --version 8.*` |
| HTTPS dev certificate | `dotnet dev-certs https --trust` |
| Free AI API key | e.g. Google AI Studio (Gemini), free tier |

## 2. Create the Oracle user

### Option A – Oracle 21c XE installed on Windows
Connect as `SYSTEM` (SQL Developer / SQL*Plus) and run:

```sql
ALTER SESSION SET CONTAINER = XEPDB1;
CREATE USER AISHOP IDENTIFIED BY AiShop2027 QUOTA UNLIMITED ON USERS;
GRANT CREATE SESSION, CREATE TABLE, CREATE SEQUENCE, CREATE VIEW,
      CREATE PROCEDURE, CREATE TRIGGER TO AISHOP;
```
Put this connection string in `appsettings.Development.json` (git-ignored):
`User Id=AISHOP;Password=AiShop2027;Data Source=localhost:1521/XEPDB1;`

### Option B – Docker (Oracle 23ai Free)
```bash
docker run -d --name oracle-free -p 1521:1521 \
  -e ORACLE_PASSWORD=SysPass2027 -e APP_USER=AISHOP -e APP_USER_PASSWORD=AiShop2027 \
  gvenzl/oracle-free
```
Then in `appsettings.json` change `Data Source=localhost:1521/FREEPDB1;`.
You can leave `"Oracle:CompatibilityVersion": 21`: it works on 23ai too and stores `bool` as `NUMBER(1)`.

> **Your real connection string** goes in `appsettings.Development.json` (git-ignored), not in `appsettings.json`:
> ```json
> { "ConnectionStrings": { "Oracle": "User Id=...;Password=...;Data Source=localhost:1521/XEPDB1;" } }
> ```

## 3. Configure the AI key (kept server-side, never in Git)

```bash
dotnet user-secrets set "Ai:ApiKey" "YOUR_GEMINI_KEY"
```
By default `appsettings.json` points to Groq. Any OpenAI-compatible provider in the table below works without code changes.
Model names change. If you get HTTP 404 from the AI, pick a current *flash* model in Google AI Studio and put it in `Ai:Model`.

If the provider answers HTTP 400 because of `response_format`, set `"Ai:UseJsonMode": false`. The server still extracts the JSON from the reply.

Any OpenAI-compatible service works, without code changes:

| Provider | `Ai:BaseUrl` | `Ai:Model` example |
|---|---|---|
| Google Gemini (free tier) | `https://generativelanguage.googleapis.com/v1beta/openai` | `gemini-flash-latest` |
| Groq (free tier) | `https://api.groq.com/openai/v1` | a current Llama model |
| Ollama (local, no key) | `http://localhost:11434/v1` | `llama3.1` |

## 4. Create the database and run

```bash
dotnet restore
dotnet ef migrations add InitialCreate
dotnet run --launch-profile https
```
On first start the app applies the migration and seeds:
- 5 categories, **30 realistic products** (from `Data/seed-products.json`): 3 on sale, 3 out of stock, 1 with stock 1
- Accounts:

| Role | Email | Password |
|---|---|---|
| Admin | `admin@aishop.local` | `Admin#2027` |
| Customer | `noa.levi@example.com` | `Customer#2027` |
| Customer | `daniel.cohen@example.com` | `Customer#2027` |
| Customer | `maya.friedman@example.com` | `Customer#2027` |
| Customer | `yosef.mizrahi@example.com` | `Customer#2027` |

- 7 historical orders (so "sort by popularity" has data)

Open `https://localhost:7243`.

> To start over, run `DROP USER AISHOP CASCADE;` as SYSTEM, re-create the user, then run again.

---

## 5. Architecture

```
Browser ──HTTP(S)──▶ Controllers ──▶ Services ──▶ AppDbContext (EF Core) ──▶ Oracle
                         │                │
                         ▼                └──▶ AiChatClient ──HTTPS/JSON──▶ external AI API
                       Views (Razor)
```

| Folder | Content |
|---|---|
| `Models/Entities.cs` | `Product`, `Category`, `CartItem`, `Order`, `OrderItem`, `ApplicationUser` |
| `Data/AppDbContext.cs` | EF Core model, unique indexes, CHECK constraints (`Stock >= 0`, `Price > 0`) |
| `Services/CartService.cs` | DB cart for users, **session** cart for guests (merged on login) |
| `Services/OrderService.cs` | Checkout: re-pricing, **atomic stock update**, **idempotency**, payment |
| `Services/PaymentSimulator.cs` | Predictable success/failure, validation (Luhn, expiry, CVV) |
| `Services/Ai/*` | AI client + shopping assistant (retrieval → AI → ID validation) |
| `Controllers/ChatController.cs` | `POST /Chat/Ask` JSON endpoint |
| `Controllers/AdminController.cs` | All admin features, `[Authorize(Roles="Admin")]` |

### How key requirements are met

| Requirement | Where / how |
|---|---|
| Hidden/removed products not in catalog or AI | `ProductQueries.Visible()` and the AI also filters `!IsHidden && !IsDeleted` |
| Removal keeps old orders | `OrderItem` snapshots name and price. Products with orders are soft-deleted (`IsDeleted`); others are really deleted |
| Discount ≤ 7 days, crossed-out price | `Product.Validate()` + `_Price.cshtml` |
| Negative stock / bad price rejected | `[Range]` validation, `AdjustStock` conditional update, DB CHECK constraints |
| Popularity sort | `ProductQueries.OrderByPopularity()`: SUM of quantities in **Paid** orders |
| Home page count from DB | `HomeController.Index` → `Products.Visible().CountAsync()` |
| Last unit bought simultaneously | `OrderService`: `UPDATE … SET Stock = Stock - :q WHERE Id = :id AND Stock >= :q` inside a transaction; 0 rows → rejected |
| No double order on double-click/refresh | Each checkout page gets a `CheckoutId` (GUID) with a **UNIQUE index**. It's checked first, and a duplicate insert (ORA-00001) is caught. The flow also uses Post/Redirect/Get |
| Failed payment does not reduce stock | Payment is charged inside the transaction; declined → `ROLLBACK` |
| Server recalculates prices | `OrderService.PriceItemsAsync`. If the total changed since the page was shown, checkout stops |
| Customers can't see admin pages / others' orders | `[Authorize(Roles=…)]`; `OrdersController.Details` returns **403** for a foreign order |
| AI IDs verified, DB values shown | `ShoppingAssistant.AskAsync` steps 4–5: invalid/hidden/out-of-stock/over-budget IDs dropped, max 3 |
| AI failure doesn't break the shop | `AiUnavailableException` → **HTTP 503** JSON → error bubble in chat |
| API key server-side | `user-secrets`; the browser only talks to `/Chat/Ask` |
| HTTPS | `UseHttpsRedirection`, HSTS, `[RequireHttps]` on checkout, secure cookies |

---

## 6. Defense demo script

1. **Catalog**: home page count → admin hides a product → count drops. Show search "noise", filter by price/on-sale, sort by popularity.
2. **Roles / status codes**: as a customer open `/Admin` → **403**. Open `/Products/Details/99999` → **404**. Open another customer's order `/Orders/Details/1` → **403**.
3. **Cookies / session**: DevTools → Application → Cookies: `AIShop.Auth` (authentication), `AIShop.Session` (guest cart + chat history). Add to cart as a guest, log in, and the cart is merged.
4. **AI chat + Network tab**: DevTools → Network → ask *"Laptop under $800 with 16 GB RAM"* → select the `Ask` request:
   - Method **POST**, Status **200**, request header `Content-Type: application/json`
   - Payload `{"message":"…"}`, Response `{"answer":…, "products":[…]}`
   - Explain: our controller → DB products → server calls the AI API over HTTPS (that call is server-side, so it doesn't appear in the browser) → IDs validated → DB values returned.
   - Also try: *"Compare the iPhone 15 and the Galaxy S24"*, *"What is the battery life of the Galaxy Tab S9?"* (not in specs → "not available").
5. **AI failure**: Admin dashboard → *Turn simulation ON* → ask again → Network shows **503**, chat shows an error, then add to cart & checkout still work. (Or set `Ai:BaseUrl` to `http://localhost:9`.)
6. **Payment**: `4000 0000 0000 0002` → declined, stock unchanged. `4242 4242 4242 4242` → order created.
7. **Idempotency**: after a successful order press browser **Back** to the checkout page and click *Confirm Payment* again → "already confirmed", no new order, stock unchanged.
8. **Concurrency**: Admin → *Concurrency demo* → pick *Google Pixel Watch 2 (stock: 1)* → one SUCCESS, one REJECTED, stock 0.
9. **Admin**: edit price, add a 5-day discount (try 8 days → error), adjust stock by −1000 → rejected, update an order status.

---

## 7. Bonus features included
- AI conversation history (last 3 turns, in session; reset button in the chat)
- Multilingual chat: the AI answers in the customer's language

Possible next bonuses: order cancellation with stock restoration, reviews by purchasers, e-mail notifications.
