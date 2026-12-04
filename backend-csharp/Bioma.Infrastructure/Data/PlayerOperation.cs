using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Bioma.Infrastructure.Data;

// Durable receipts are committed alongside the inventory/reward changes they describe.
public sealed class PlayerOperation
{
    public required string Id { get; set; }
    public required string Payload { get; set; }
}

internal static class PlayerTransactions
{
    internal static async Task<IDbContextTransaction?> BeginAsync(BiomaDbContext db, Guid playerId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        if (!db.Database.IsRelational()) return null;
        var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Takes the player's write lock before reading any balances, cards, or active operations.
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Players\" SET \"Id\" = \"Id\" WHERE \"Id\" = {playerId}", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Acquires deterministic row-level write locks on two players in ascending Guid order
    /// to prevent deadlocks and double-spends across trades, gifts, friendships, and 1v1 battles.
    /// </summary>
    internal static async Task<IDbContextTransaction?> BeginPairAsync(BiomaDbContext db, Guid playerAId, Guid playerBId, CancellationToken ct)
    {
        if (playerAId == playerBId)
        {
            return await BeginAsync(db, playerAId, ct);
        }

        var (first, second) = playerAId.CompareTo(playerBId) < 0
            ? (playerAId, playerBId)
            : (playerBId, playerAId);

        db.ChangeTracker.Clear();
        if (!db.Database.IsRelational()) return null;
        var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Players\" SET \"Id\" = \"Id\" WHERE \"Id\" = {first}", ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Players\" SET \"Id\" = \"Id\" WHERE \"Id\" = {second}", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    internal static async Task<T?> TryGetReceiptAsync<T>(BiomaDbContext db, string operationId, CancellationToken ct)
    {
        var existing = await db.PlayerOperations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == operationId, ct);
        if (existing is null || string.IsNullOrWhiteSpace(existing.Payload))
        {
            return default;
        }
        return JsonSerializer.Deserialize<T>(existing.Payload);
    }

    internal static void WriteReceipt<T>(BiomaDbContext db, string operationId, T payload)
    {
        var json = JsonSerializer.Serialize(payload);
        db.PlayerOperations.Add(new PlayerOperation
        {
            Id = operationId,
            Payload = json
        });
    }
}
