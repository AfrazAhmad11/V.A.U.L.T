using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Claims;
using VaultBackend.Data;
using VaultBackend.Models;
using Stripe.Checkout;
using Stripe;

namespace VaultBackend.Controllers
{
    [ApiController]
    [Route("api/wallet")]
    [Authorize]
    public class WalletController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly IConfiguration _config;
        private readonly IWebHostEnvironment _environment;
        private readonly IMemoryCache _cache;

        private static readonly IReadOnlyDictionary<int, ShopProduct> ShopCatalog =
            new Dictionary<int, ShopProduct>
            {
                [1] = new("Steam Gift Card ($10)", 5000),
                [2] = new("Xbox Game Pass (1 Month)", 7500),
                [3] = new("Amazon Gift Card ($20)", 10000)
            };

        public WalletController(
            AppDbContext db,
            IConfiguration config,
            IWebHostEnvironment environment,
            IMemoryCache cache)
        {
            _db = db;
            _config = config;
            _environment = environment;
            _cache = cache;
            StripeConfiguration.ApiKey = _config["Stripe:SecretKey"];
        }

        private bool MockPaymentsEnabled =>
            _environment.IsDevelopment() &&
            _config.GetValue<bool>("Payments:EnableMockMode");

        [HttpGet("my-balance")]
        public async Task<IActionResult> GetBalance()
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var wallet = await _db.Wallets
                .Include(w => w.Transactions)
                .FirstOrDefaultAsync(w => w.UserId == userId);

            if (wallet == null) return NotFound(new { message = "Wallet not found" });

            return Ok(new
            {
                wallet.WalletId,
                wallet.Balance,
                wallet.VaultPoints,
                wallet.Currency,
                wallet.CreatedAt,
            });
        }

        [HttpPost("create-checkout-session")]
        public async Task<IActionResult> CreateCheckoutSession([FromBody] DepositRequest request)
        {
            if (request.Amount <= 0)
                return BadRequest(new { message = "Amount must be greater than 0" });

            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var wallet = await _db.Wallets.FirstOrDefaultAsync(w => w.UserId == userId);
            if (wallet == null) return NotFound(new { message = "Wallet not found" });

            var domain = VaultBackend.Deployment.StagingSettings.FrontendOrigin(
                _config["Frontend:Origin"], _environment.IsDevelopment());

            if (MockPaymentsEnabled)
            {
                var mockSessionId = "mock_session_" + Guid.NewGuid().ToString("N");
                _cache.Set(
                    $"mock-payment:{mockSessionId}",
                    new MockPaymentSession(userId, request.Amount),
                    TimeSpan.FromMinutes(10));

                return Ok(new { url = domain + $"/wallet?session_id={mockSessionId}" });
            }

            if (string.IsNullOrWhiteSpace(_config["Stripe:SecretKey"]))
                return StatusCode(503, new { message = "Payments are not configured on this environment." });

            var options = new SessionCreateOptions
            {
                PaymentMethodTypes = new List<string> { "card" },
                LineItems = new List<SessionLineItemOptions>
                {
                    new()
                    {
                        PriceData = new SessionLineItemPriceDataOptions
                        {
                            UnitAmount = (long)(request.Amount * 100),
                            Currency = "pkr",
                            ProductData = new SessionLineItemPriceDataProductDataOptions
                            {
                                Name = "V.A.U.L.T. Wallet Deposit",
                                Description = "PKR deposit to your platform wallet"
                            },
                        },
                        Quantity = 1,
                    },
                },
                Mode = "payment",
                SuccessUrl = domain + "/wallet?session_id={CHECKOUT_SESSION_ID}",
                CancelUrl = domain + "/wallet",
                Metadata = new Dictionary<string, string>
                {
                    { "UserId", userId.ToString() },
                    { "Amount", request.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                }
            };

            try
            {
                var service = new SessionService();
                Session session = await service.CreateAsync(options);
                return Ok(new { url = session.Url });
            }
            catch (StripeException e)
            {
                var errorMsg = e.StripeError?.Message ?? e.Message;
                return BadRequest(new { message = $"Stripe Error: {errorMsg}" });
            }
        }

        [HttpPost("verify-session")]
        public async Task<IActionResult> VerifySession([FromBody] VerifySessionRequest request)
        {
            if (string.IsNullOrEmpty(request.SessionId))
                return BadRequest(new { message = "Session ID is required" });

            if (request.SessionId.StartsWith("mock_session_", StringComparison.Ordinal))
            {
                if (!MockPaymentsEnabled)
                    return BadRequest(new { message = "Mock payment sessions are disabled." });

                if (!_cache.TryGetValue<MockPaymentSession>(
                        $"mock-payment:{request.SessionId}",
                        out var mockSession) ||
                    mockSession == null)
                {
                    return BadRequest(new { message = "Invalid or expired mock payment session." });
                }

                var currentUserId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
                if (mockSession.UserId != currentUserId)
                    return Forbid();

                var mockWallet = await _db.Wallets.FirstOrDefaultAsync(w => w.UserId == currentUserId);
                if (mockWallet == null) return NotFound(new { message = "Wallet not found" });

                mockWallet.Balance += mockSession.Amount;
                _db.Transactions.Add(new Transaction
                {
                    WalletId = mockWallet.WalletId,
                    Amount = mockSession.Amount,
                    Unit = TransactionUnit.Pkr,
                    Type = TransactionType.Deposit,
                    Description = $"Wallet Deposit (Mock) {request.SessionId} - PKR {mockSession.Amount:N0}"
                });

                await _db.SaveChangesAsync();
                _cache.Remove($"mock-payment:{request.SessionId}");

                return Ok(new
                {
                    message = $"PKR {mockSession.Amount:N0} deposited successfully!",
                    newBalance = mockWallet.Balance
                });
            }

            if (string.IsNullOrWhiteSpace(_config["Stripe:SecretKey"]))
                return StatusCode(503, new { message = "Payments are not configured on this environment." });

            var service = new SessionService();
            Session session;
            try
            {
                session = await service.GetAsync(request.SessionId);
            }
            catch (Exception)
            {
                return BadRequest(new { message = "Invalid session ID" });
            }

            if (session.PaymentStatus != "paid")
                return BadRequest(new { message = "Payment not completed" });

            if (!session.Metadata.TryGetValue("UserId", out var userIdText) ||
                !int.TryParse(userIdText, out var userId) ||
                !session.Metadata.TryGetValue("Amount", out var amountText) ||
                !decimal.TryParse(
                    amountText,
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var amount))
            {
                return BadRequest(new { message = "Payment session metadata is invalid." });
            }

            var currentUser = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            if (userId != currentUser)
                return Forbid();

            var wallet = await _db.Wallets.FirstOrDefaultAsync(w => w.UserId == userId);
            if (wallet == null) return NotFound(new { message = "Wallet not found" });

            var alreadyProcessed = await _db.Transactions.AnyAsync(t => t.Description.Contains(session.Id));
            if (alreadyProcessed)
                return Ok(new { message = "Session already processed", newBalance = wallet.Balance });

            wallet.Balance += amount;

            _db.Transactions.Add(new Transaction
            {
                WalletId = wallet.WalletId,
                Amount = amount,
                Unit = TransactionUnit.Pkr,
                Type = TransactionType.Deposit,
                Description = $"Stripe Deposit {session.Id} - PKR {amount:N0}"
            });

            await _db.SaveChangesAsync();

            return Ok(new { message = $"PKR {amount:N0} deposited successfully!", newBalance = wallet.Balance });
        }

        [HttpPost("convert")]
        public async Task<IActionResult> Convert([FromBody] ConvertRequest request)
        {
            if (request.AmountPkr <= 0)
                return BadRequest(new { message = "Amount must be greater than 0" });

            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var wallet = await _db.Wallets.FirstOrDefaultAsync(w => w.UserId == userId);

            if (wallet == null) return NotFound(new { message = "Wallet not found" });

            if (wallet.Balance < request.AmountPkr)
                return StatusCode(402, new { message = "Insufficient PKR balance" });

            int vpAmount = (int)(request.AmountPkr / 5);
            decimal actualPkrDeducted = vpAmount * 5;

            if (vpAmount <= 0)
                return BadRequest(new { message = "Minimum conversion is 5 PKR" });

            wallet.Balance -= actualPkrDeducted;
            wallet.VaultPoints += vpAmount;

            _db.Transactions.Add(new Transaction
            {
                WalletId = wallet.WalletId,
                Amount = actualPkrDeducted,
                Unit = TransactionUnit.Pkr,
                Type = TransactionType.Convert,
                Description = $"Converted PKR {actualPkrDeducted:N0} to {vpAmount:N0} VP"
            });

            await _db.SaveChangesAsync();

            return Ok(new
            {
                message = $"Successfully converted to {vpAmount:N0} VP!",
                newBalance = wallet.Balance,
                newVaultPoints = wallet.VaultPoints
            });
        }

        [HttpPost("purchase")]
        public async Task<IActionResult> Purchase([FromBody] PurchaseRequest request)
        {
            if (!ShopCatalog.TryGetValue(request.ProductId, out var product))
                return BadRequest(new { message = "Unknown shop product" });

            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var wallet = await _db.Wallets.FirstOrDefaultAsync(w => w.UserId == userId);

            if (wallet == null) return NotFound(new { message = "Wallet not found" });

            if (wallet.VaultPoints < product.CostVp)
                return StatusCode(402, new { message = "Insufficient Vault Points" });

            wallet.VaultPoints -= product.CostVp;

            _db.Transactions.Add(new Transaction
            {
                WalletId = wallet.WalletId,
                Amount = product.CostVp,
                Unit = TransactionUnit.VaultPoints,
                Type = TransactionType.Purchase,
                Description = $"Purchased {product.Name} for {product.CostVp:N0} VP"
            });

            await _db.SaveChangesAsync();

            return Ok(new
            {
                message = $"Successfully purchased {product.Name}!",
                itemName = product.Name,
                costVp = product.CostVp,
                newVaultPoints = wallet.VaultPoints
            });
        }

        [HttpGet("transactions")]
        public async Task<IActionResult> GetTransactions()
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            var wallet = await _db.Wallets
                .Include(w => w.Transactions)
                .FirstOrDefaultAsync(w => w.UserId == userId);

            if (wallet == null) return NotFound(new { message = "Wallet not found" });

            var txns = wallet.Transactions
                .OrderByDescending(t => t.CreatedAt)
                .Select(t => new
                {
                    t.TransactionId,
                    t.Amount,
                    Type = t.Type.ToString(),
                    t.Description,
                    t.CreatedAt,
                })
                .ToList();

            return Ok(txns);
        }
    }

    public class DepositRequest
    {
        public decimal Amount { get; set; }
    }

    public class ConvertRequest
    {
        public decimal AmountPkr { get; set; }
    }

    public class VerifySessionRequest
    {
        public string SessionId { get; set; } = string.Empty;
    }

    public class PurchaseRequest
    {
        public int ProductId { get; set; }
    }

    public record ShopProduct(string Name, int CostVp);
    public record MockPaymentSession(int UserId, decimal Amount);
}
