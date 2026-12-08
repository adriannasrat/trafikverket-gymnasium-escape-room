using EscapeRoom.Api.Domain;
using EscapeRoom.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EscapeRoom.Api.Features.Sessions;

public static partial class SessionEndpoints
{
    private static async Task<IResult> SubmitHangmanGuessAsync(
        Guid sessionId,
        SubmitHangmanGuessRequest request,
        AppDbContext db,
        TimeProvider timeProvider,
        SessionProgressService progressService,
        CancellationToken cancellationToken)
    {
        var session = await db.GameSessions
            .SingleOrDefaultAsync(candidate => candidate.Id == sessionId, cancellationToken);
        if (session is null)
        {
            return Results.NotFound();
        }

        if (session.Status != SessionStatus.InProgress || session.CurrentChallengeId is null)
        {
            return Results.Conflict(new { message = "Spelsessionen är redan avslutad." });
        }

        if (session.CurrentChallengeId != request.ChallengeId)
        {
            return Results.BadRequest(new { message = "Bokstaven tillhör inte det aktuella uppdraget." });
        }

        if (session.CurrentChallengeStartedAtUtc is null)
        {
            return Results.Conflict(new { message = "Ordet är redan löst. Gå vidare när du är redo." });
        }

        if (session.PausedAtUtc is not null)
        {
            return Results.Conflict(new { message = "Tryck på Försök igen innan du gissar nästa bokstav." });
        }

        var challenge = await db.Challenges
            .Include(candidate => candidate.Game)
            .Include(candidate => candidate.Options)
            .SingleAsync(candidate => candidate.Id == request.ChallengeId, cancellationToken);
        if (challenge.Game.Type != GameType.Hangman || challenge.Options.Count != 1)
        {
            return Results.BadRequest(new { message = "Det aktuella uppdraget är inte ett signalord." });
        }

        var letter = request.Letter.Trim().ToUpperInvariant();
        if (letter.Length != 1 || !char.IsLetter(letter[0]) || !HangmanRules.Alphabet.Contains(letter, StringComparison.Ordinal))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["letter"] = ["Välj en bokstav från det svenska alfabetet."]
            });
        }

        var roundStartedAt = session.CurrentChallengeStartedAtUtc.Value;
        var previousGuesses = await db.ChallengeAttempts.AsNoTracking()
            .Where(attempt => attempt.GameSessionId == session.Id &&
                attempt.ChallengeId == challenge.Id &&
                attempt.SubmittedValue != null &&
                attempt.SubmittedAtUtc > roundStartedAt)
            .Select(attempt => attempt.SubmittedValue!)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (previousGuesses.Contains(letter, StringComparer.Ordinal))
        {
            return Results.Conflict(new { message = "Den bokstaven är redan gissad." });
        }

        var now = timeProvider.GetUtcNow();
        var timeLimit = SessionTimeCalculator.GetTimeLimitSeconds(challenge);
        var expired = now - roundStartedAt >= TimeSpan.FromSeconds(timeLimit);
        var answer = HangmanRules.NormalizeAnswer(challenge.Options.Single().Text);
        var letterIsCorrect = answer.Contains(letter, StringComparison.Ordinal);
        db.ChallengeAttempts.Add(new ChallengeAttempt
        {
            GameSessionId = session.Id,
            ChallengeId = challenge.Id,
            SubmittedValue = letter,
            SubmittedAtUtc = now,
            IsCorrect = letterIsCorrect && !expired,
            WasExpired = expired
        });

        if (expired)
        {
            var progress = progressService.RegisterTimeout(session, now);
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new
            {
                correct = false,
                solved = false,
                expired = true,
                roundReset = true,
                message = "Game over – tiden tog slut. Alla liv är förlorade.",
                challengeStartedAtUtc = now,
                timeLimitSeconds = timeLimit,
                hangman = HangmanRules.BuildState(answer, []),
                progress
            });
        }

        var guesses = previousGuesses.Append(letter).Distinct(StringComparer.Ordinal).ToList();
        var state = HangmanRules.BuildState(answer, guesses);
        if (state.Solved)
        {
            var progress = progressService.AwardChallengeScore(session, challenge, now);
            session.CurrentChallengeStartedAtUtc = null;
            session.PausedAtUtc = now;
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new
            {
                correct = true,
                solved = true,
                expired = false,
                roundReset = false,
                challenge.Game.SuccessMessage,
                elapsedMilliseconds = SessionTimeCalculator.CalculateElapsedMilliseconds(session, now),
                hangman = state,
                progress
            });
        }

        if (state.Mistakes >= HangmanRules.MaximumMistakes)
        {
            // A failed word costs a life, like a wrong answer in the other
            // games. The letters and the clock start over when the player
            // presses Försök igen, so the round is paused here.
            session.CurrentChallengeStartedAtUtc = now;
            var progress = progressService.RegisterFailedAttempt(session, now);
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new
            {
                correct = false,
                solved = false,
                expired = false,
                roundReset = true,
                retryRequired = !progress.GameOver,
                message = progress.GameOver
                    ? "Signalen visar stopp och det sista livet försvann. Uppdraget är avslutat."
                    : "Signalen visar stopp och du förlorade ett liv. Bokstäverna återställs när du trycker på Försök igen.",
                challengeStartedAtUtc = now,
                timeLimitSeconds = timeLimit,
                secondsRemaining = timeLimit,
                elapsedMilliseconds = SessionTimeCalculator.CalculateElapsedMilliseconds(session, now),
                hangman = HangmanRules.BuildState(answer, []),
                progress
            });
        }

        var currentProgress = progressService.Snapshot(session);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new
        {
            correct = letterIsCorrect,
            solved = false,
            expired = false,
            roundReset = false,
            message = letterIsCorrect ? "Bokstaven finns i ordet." : "Bokstaven finns inte i ordet.",
            elapsedMilliseconds = SessionTimeCalculator.CalculateElapsedMilliseconds(session, now),
            hangman = state,
            progress = currentProgress
        });
    }
}

