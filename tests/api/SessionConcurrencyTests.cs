using EscapeRoom.Api.Domain;
using EscapeRoom.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EscapeRoom.Api.Tests;

public sealed class SessionConcurrencyTests
{
    [Fact]
    public async Task ParallelUpdatesToTheSameSessionCannotBothBeSaved()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"concurrency-{Guid.NewGuid()}")
            .Options;
        var sessionId = Guid.NewGuid();
        await using (var setup = new AppDbContext(options))
        {
            setup.GameSessions.Add(new GameSession
            {
                Id = sessionId,
                PlayerName = "Testspelaren",
                StartedAtUtc = DateTimeOffset.UtcNow
            });
            await setup.SaveChangesAsync();
        }

        // Two requests read the same session before either has saved,
        // like two identical correct answers submitted in parallel.
        await using var first = new AppDbContext(options);
        await using var second = new AppDbContext(options);
        var firstSession = await first.GameSessions.SingleAsync(s => s.Id == sessionId);
        var secondSession = await second.GameSessions.SingleAsync(s => s.Id == sessionId);

        firstSession.Score += 1_000;
        secondSession.Score += 1_000;
        await first.SaveChangesAsync();

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => second.SaveChangesAsync());

        await using var verify = new AppDbContext(options);
        var stored = await verify.GameSessions.SingleAsync(s => s.Id == sessionId);
        Assert.Equal(1_000, stored.Score);
        Assert.Equal(1, stored.Version);
    }
}
