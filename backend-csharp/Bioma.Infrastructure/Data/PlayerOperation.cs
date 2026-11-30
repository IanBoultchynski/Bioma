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
            // Takes the player's write lock before reading any balances or active questions.
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Players\" SET \"Id\" = \"Id\" WHERE \"Id\" = {playerId}", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}
