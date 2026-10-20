using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using VaultBackend.Controllers;
using VaultBackend.Data;
using VaultBackend.Models;
using Xunit;

namespace VaultBackend.Tests;

public sealed class WalletMoneyTests : IDisposable
{
    private const int UserId = 42;
    private readonly string path = Path.Combine(Path.GetTempPath(), $"vault-wallet-{Guid.NewGuid():N}.db");

    private AppDbContext NewContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite($"Data Source={path};Pooling=False").Options);

    private async Task<AppDbContext> SeedWallet(decimal balance, int vaultPoints = 0)
    {
        var db = NewContext();
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new User
        {
            UserId = UserId,
            Username = "wallet-test",
            Email = "wallet-test@example.com",
            PasswordHash = "unused",
            Wallet = new Wallet { Balance = balance, VaultPoints = vaultPoints }
        });
        await db.SaveChangesAsync();
        return db;
    }

    private static WalletController Controller(AppDbContext db)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var controller = new WalletController(db, config, new TestEnvironment(),
            new MemoryCache(new MemoryCacheOptions()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.NameIdentifier, UserId.ToString()) }, "test"))
            }
        };
        return controller;
    }

    [Fact]
    public async Task ConvertRequiresFivePkrConvertsWholeUnitsAndRecordsPkr()
    {
        await using var db = await SeedWallet(20);
        var controller = Controller(db);

        Assert.IsType<BadRequestObjectResult>(await controller.Convert(new ConvertRequest { AmountPkr = 4.99m }));
        Assert.IsType<OkObjectResult>(await controller.Convert(new ConvertRequest { AmountPkr = 5m }));
        Assert.IsType<OkObjectResult>(await controller.Convert(new ConvertRequest { AmountPkr = 9m }));

        var wallet = await db.Wallets.SingleAsync();
        Assert.Equal(10m, wallet.Balance);
        Assert.Equal(2, wallet.VaultPoints);
        var transactions = await db.Transactions.ToListAsync();
        Assert.Equal(2, transactions.Count);
        Assert.All(transactions, transaction =>
        {
            Assert.Equal(5m, transaction.Amount);
            Assert.Equal(TransactionUnit.Pkr, transaction.Unit);
        });
    }

    [Fact]
    public async Task ConvertRejectsInsufficientPkr()
    {
        await using var db = await SeedWallet(4.99m);
        Assert.IsType<ObjectResult>(await Controller(db).Convert(new ConvertRequest { AmountPkr = 5m }));
        Assert.Equal(4.99m, (await db.Wallets.SingleAsync()).Balance);
        Assert.Empty(await db.Transactions.ToListAsync());
    }

    [Fact]
    public async Task ConcurrentStaleWalletUpdateThrowsConcurrencyException()
    {
        await using var firstDb = await SeedWallet(100);
        await using var staleDb = NewContext();
        var first = await firstDb.Wallets.SingleAsync();
        var stale = await staleDb.Wallets.SingleAsync();
        first.Balance -= 10;
        await firstDb.SaveChangesAsync();
        stale.Balance -= 10;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => staleDb.SaveChangesAsync());
    }

    [Fact]
    public async Task PurchaseDebitsVaultPointsAndRecordsVaultPointsUnit()
    {
        await using var db = await SeedWallet(0, 6000);
        Assert.IsType<OkObjectResult>(await Controller(db).Purchase(new PurchaseRequest { ProductId = 1 }));

        Assert.Equal(1000, (await db.Wallets.SingleAsync()).VaultPoints);
        var transaction = await db.Transactions.SingleAsync();
        Assert.Equal(5000m, transaction.Amount);
        Assert.Equal(TransactionType.Purchase, transaction.Type);
        Assert.Equal(TransactionUnit.VaultPoints, transaction.Unit);
    }

    [Fact]
    public async Task PurchaseRejectsInsufficientVaultPoints()
    {
        await using var db = await SeedWallet(0, 4999);
        Assert.IsType<ObjectResult>(await Controller(db).Purchase(new PurchaseRequest { ProductId = 1 }));
        Assert.Equal(4999, (await db.Wallets.SingleAsync()).VaultPoints);
        Assert.Empty(await db.Transactions.ToListAsync());
    }

    public void Dispose() => File.Delete(path);

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
