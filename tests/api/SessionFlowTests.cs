using System.Net;
using System.Net.Http.Json;
using EscapeRoom.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EscapeRoom.Api.Tests;

public sealed class SessionFlowTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task HealthEndpointIsAvailable()
    {
        var response = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UnknownApiRouteReturnsNotFoundInsteadOfTheWebApplication()
    {
        var response = await client.GetAsync("/api/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ChallengeContentIsHiddenWhileTheClockIsPausedAfterAWrongAnswer()
    {
        var started = await client.PostAsJsonAsync("/api/sessions/", new { playerName = "Pausspelaren" });
        var session = await started.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(session);
        var challenge = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(challenge);
        Assert.False(challenge.Challenge.ContentHidden);
        Assert.False(string.IsNullOrWhiteSpace(challenge.Challenge.Prompt));
        Assert.NotEmpty(challenge.Challenge.Options);

        Guid wrongOptionId;
        using (var scope = factory.Services.CreateScope())
        {
            wrongOptionId = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .ChallengeOptions
                .Where(option => option.ChallengeId == challenge.Challenge.Id && !option.IsCorrect)
                .Select(option => option.Id)
                .FirstAsync();
        }

        var wrong = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/answers",
            new { challengeId = challenge.Challenge.Id, optionId = wrongOptionId });
        wrong.EnsureSuccessStatusCode();

        var paused = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(paused);
        Assert.True(paused.Challenge.RetryRequired);
        Assert.True(paused.Challenge.ContentHidden);
        Assert.Equal(string.Empty, paused.Challenge.Prompt);
        Assert.Null(paused.Challenge.ImagePath);
        Assert.Empty(paused.Challenge.Options);
        Assert.Equal(challenge.Challenge.Id, paused.Challenge.Id);
        Assert.Equal(4, paused.LivesRemaining);

        await RetryChallengeAsync(session.Id, challenge.Challenge.Id);

        var resumed = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(resumed);
        Assert.False(resumed.Challenge.ContentHidden);
        Assert.Equal(challenge.Challenge.Prompt, resumed.Challenge.Prompt);
        Assert.Equal(challenge.Challenge.Options.Count, resumed.Challenge.Options.Count);
    }

    [Fact]
    public async Task PlayerCanCompleteActiveGameAndReachLeaderboard()
    {
        var started = await client.PostAsJsonAsync("/api/sessions/", new { playerName = "Testspelaren" });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var session = await started.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(session);

        var challenge = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(challenge);
        Assert.DoesNotContain(challenge.Challenge.Options, option => option.IsCorrect is not null);
        Assert.Equal(1, challenge.Challenge.Number);
        Assert.Equal(7, challenge.Challenge.Total);

        Guid correctOptionId;
        using (var scope = factory.Services.CreateScope())
        {
            correctOptionId = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .ChallengeOptions
                .Where(option => option.ChallengeId == challenge.Challenge.Id && option.IsCorrect)
                .Select(option => option.Id)
                .SingleAsync();
        }

        var answer = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/answers",
            new { challengeId = challenge.Challenge.Id, optionId = correctOptionId });
        answer.EnsureSuccessStatusCode();
        var result = await answer.Content.ReadFromJsonAsync<AnswerResponse>();
        Assert.True(result?.Correct);
        Assert.False(result?.Completed);

        for (var question = 1; question < 4; question++)
        {
            var nextQuizResponse = await client.PostAsync(
                $"/api/sessions/{session.Id}/next",
                null);
            Assert.Equal(HttpStatusCode.NoContent, nextQuizResponse.StatusCode);

            challenge = await client.GetFromJsonAsync<ChallengeResponse>(
                $"/api/sessions/{session.Id}/current-challenge");
            Assert.NotNull(challenge);
            Assert.Equal("Quiz", challenge.Game.Type);
            Assert.Equal(question + 1, challenge.Challenge.QuestionNumber);
            Assert.Equal(4, challenge.Challenge.QuestionTotal);
            if (question == 1)
            {
                Assert.Equal("/assets/images/quiz/main-road.png", challenge.Challenge.ImagePath);
            }
            else if (question == 3)
            {
                Assert.Equal(
                    "/assets/images/quiz/mandatory-direction.png",
                    challenge.Challenge.ImagePath);
            }

            using (var scope = factory.Services.CreateScope())
            {
                correctOptionId = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                    .ChallengeOptions
                    .Where(option => option.ChallengeId == challenge.Challenge.Id && option.IsCorrect)
                    .Select(option => option.Id)
                    .SingleAsync();
            }

            var quizAnswer = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/answers",
                new { challengeId = challenge.Challenge.Id, optionId = correctOptionId });
            quizAnswer.EnsureSuccessStatusCode();
            Assert.True((await quizAnswer.Content.ReadFromJsonAsync<AnswerResponse>())?.Correct);
        }

        var nextResponse = await client.PostAsync($"/api/sessions/{session.Id}/next", null);
        Assert.Equal(HttpStatusCode.NoContent, nextResponse.StatusCode);
        var matching = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(matching?.Matching);
        Assert.Equal("Matching", matching.Game.Type);
        Assert.Equal(3, matching.Matching.Scenarios.Count);
        Assert.All(matching.Matching.Destinations, destination => Assert.False(string.IsNullOrWhiteSpace(destination.IconKey)));

        var wrongSelections = matching.Matching.Scenarios
            .Select((scenario, index) =>
            {
                var wrongDestination = matching.Matching.Destinations[
                    (index + 1) % matching.Matching.Destinations.Count];
                var option = scenario.Options.Single(candidate => candidate.Text == wrongDestination.Text);
                return new MatchSelectionRequest(scenario.Id, option.Id);
            })
            .ToList();
        var wrongMatchResponse = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/matches",
            new { challengeId = matching.Challenge.Id, selections = wrongSelections });
        wrongMatchResponse.EnsureSuccessStatusCode();
        var wrongMatchResult = await wrongMatchResponse.Content.ReadFromJsonAsync<MatchingAnswerResponse>();
        Assert.False(wrongMatchResult?.Correct);
        Assert.Equal(3, wrongMatchResult?.IncorrectChallengeIds.Count);
        Assert.True(wrongMatchResult?.RetryRequired);
        await RetryChallengeAsync(session.Id, matching.Challenge.Id);

        List<MatchSelectionRequest> selections;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var scenarioIds = matching.Matching.Scenarios.Select(scenario => scenario.Id).ToList();
            selections = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .ChallengeOptions
                .Where(option => scenarioIds.Contains(option.ChallengeId) && option.IsCorrect)
                .Select(option => new MatchSelectionRequest(option.ChallengeId, option.Id))
                .ToListAsync();
        }

        var matchResponse = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/matches",
            new { challengeId = matching.Challenge.Id, selections });
        matchResponse.EnsureSuccessStatusCode();
        var matchResult = await matchResponse.Content.ReadFromJsonAsync<AnswerResponse>();
        Assert.True(matchResult?.Correct);
        Assert.False(matchResult?.Completed);

        var nextGameResponse = await client.PostAsync($"/api/sessions/{session.Id}/next", null);
        Assert.Equal(HttpStatusCode.NoContent, nextGameResponse.StatusCode);

        var trueFalse = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(trueFalse);
        Assert.Equal("TrueFalse", trueFalse.Game.Type);
        Assert.Equal(3, trueFalse.Challenge.Number);
        Assert.Equal(["Sant", "Falskt"], trueFalse.Challenge.Options.Select(option => option.Text));

        for (var question = 0; question < 3; question++)
        {
            Guid trueFalseOptionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                trueFalseOptionId = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                    .ChallengeOptions
                    .Where(option =>
                        option.ChallengeId == trueFalse.Challenge.Id && option.IsCorrect)
                    .Select(option => option.Id)
                    .SingleAsync();
            }

            var trueFalseAnswer = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/answers",
                new { challengeId = trueFalse.Challenge.Id, optionId = trueFalseOptionId });
            trueFalseAnswer.EnsureSuccessStatusCode();
            var trueFalseResult = await trueFalseAnswer.Content.ReadFromJsonAsync<AnswerResponse>();
            Assert.True(trueFalseResult?.Correct);
            Assert.False(trueFalseResult?.Completed);

            var advanceResponse = await client.PostAsync($"/api/sessions/{session.Id}/next", null);
            Assert.Equal(HttpStatusCode.NoContent, advanceResponse.StatusCode);
            if (question < 2)
            {
                trueFalse = await client.GetFromJsonAsync<ChallengeResponse>(
                    $"/api/sessions/{session.Id}/current-challenge");
                Assert.NotNull(trueFalse);
                Assert.Equal(question + 2, trueFalse.Challenge.QuestionNumber);
            }
        }

        var pixelHunt = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(pixelHunt);
        Assert.Equal("PixelHunt", pixelHunt.Game.Type);
        Assert.Equal(4, pixelHunt.Challenge.Number);
        Assert.Equal(4, pixelHunt.Challenge.QuestionTotal);
        Assert.Equal(0, pixelHunt.Challenge.PixelRevealCount);
        Assert.Equal(4, pixelHunt.Challenge.Options.Count);

        for (var question = 0; question < 4; question++)
        {
            Guid pixelOptionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                pixelOptionId = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                    .ChallengeOptions
                    .Where(option => option.ChallengeId == pixelHunt.Challenge.Id && option.IsCorrect)
                    .Select(option => option.Id)
                    .SingleAsync();
            }

            var pixelAnswer = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/answers",
                new { challengeId = pixelHunt.Challenge.Id, optionId = pixelOptionId });
            pixelAnswer.EnsureSuccessStatusCode();
            var pixelResult = await pixelAnswer.Content.ReadFromJsonAsync<AnswerResponse>();
            Assert.True(pixelResult?.Correct);
            Assert.False(pixelResult?.Completed);

            var advanceResponse = await client.PostAsync($"/api/sessions/{session.Id}/next", null);
            Assert.Equal(HttpStatusCode.NoContent, advanceResponse.StatusCode);
            if (question < 3)
            {
                pixelHunt = await client.GetFromJsonAsync<ChallengeResponse>(
                    $"/api/sessions/{session.Id}/current-challenge");
                Assert.NotNull(pixelHunt);
                Assert.Equal(question + 2, pixelHunt.Challenge.QuestionNumber);
                Assert.Equal(4, pixelHunt.Challenge.Options.Count);
            }
        }

        var sorting = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(sorting?.Sorting);
        Assert.Equal("Sorting", sorting.Game.Type);
        Assert.Equal(5, sorting.Challenge.Number);
        Assert.Equal(12, sorting.Sorting.Cards.Count);
        Assert.Equal(3, sorting.Sorting.Categories.Count);

        var wrongSortingResponse = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/sorting",
            new
            {
                challengeId = sorting.Challenge.Id,
                placements = sorting.Sorting.Cards.Select(card => new { optionId = card.Id, category = (string?)null })
            });
        wrongSortingResponse.EnsureSuccessStatusCode();
        var wrongSortingResult = await wrongSortingResponse.Content.ReadFromJsonAsync<SortingAnswerResponse>();
        Assert.False(wrongSortingResult?.Correct);
        Assert.False(wrongSortingResult?.Expired);
        Assert.Equal(9, wrongSortingResult?.IncorrectOptionIds.Count);
        Assert.Equal(10_000, wrongSortingResult?.CurrentChallengePenaltyMilliseconds);
        Assert.True(wrongSortingResult?.ElapsedMilliseconds >= 10_000);
        Assert.True(wrongSortingResult?.RetryRequired);
        await RetryChallengeAsync(session.Id, sorting.Challenge.Id);

        List<SortingPlacementRequest> sortingPlacements;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            sortingPlacements = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .ChallengeOptions
                .Where(option => option.ChallengeId == sorting.Challenge.Id)
                .OrderBy(option => option.SortOrder)
                .Select(option => new SortingPlacementRequest(option.Id, option.SortingCategory))
                .ToListAsync();
        }

        var sortingResponse = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/sorting",
            new { challengeId = sorting.Challenge.Id, placements = sortingPlacements });
        sortingResponse.EnsureSuccessStatusCode();
        var sortingResult = await sortingResponse.Content.ReadFromJsonAsync<SortingAnswerResponse>();
        Assert.True(sortingResult?.Correct);
        Assert.Empty(sortingResult!.IncorrectOptionIds);

        var wordGameResponse = await client.PostAsync($"/api/sessions/{session.Id}/next", null);
        Assert.Equal(HttpStatusCode.NoContent, wordGameResponse.StatusCode);

        var wordAssembly = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(wordAssembly?.WordAssembly);
        Assert.Equal("WordAssembly", wordAssembly.Game.Type);
        Assert.Equal(6, wordAssembly.Challenge.Number);
        Assert.Equal(4, wordAssembly.Challenge.QuestionTotal);
        Assert.Equal(3, wordAssembly.WordAssembly.Parts.Count);

        List<Guid> firstCorrectWordOrder;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            firstCorrectWordOrder = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .ChallengeOptions
                .Where(option => option.ChallengeId == wordAssembly.Challenge.Id)
                .OrderBy(option => option.SortOrder)
                .Select(option => option.Id)
                .ToListAsync();
        }
        Assert.False(firstCorrectWordOrder.SequenceEqual(
            wordAssembly.WordAssembly.Parts.Select(part => part.Id)));
        var wrongWordOrder = firstCorrectWordOrder.Skip(1).Append(firstCorrectWordOrder[0]);
        var wrongWordResponse = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/word-assembly",
            new
            {
                challengeId = wordAssembly.Challenge.Id,
                orderedOptionIds = wrongWordOrder
            });
        wrongWordResponse.EnsureSuccessStatusCode();
        var wrongWordResult = await wrongWordResponse.Content.ReadFromJsonAsync<WordAssemblyAnswerResponse>();
        Assert.False(wrongWordResult?.Correct);
        Assert.False(wrongWordResult?.Expired);
        Assert.NotEmpty(wrongWordResult!.IncorrectOptionIds);
        Assert.True(wrongWordResult.RetryRequired);
        await RetryChallengeAsync(session.Id, wordAssembly.Challenge.Id);

        for (var question = 0; question < 4; question++)
        {
            List<Guid> correctWordOrder;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                correctWordOrder = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                    .ChallengeOptions
                    .Where(option => option.ChallengeId == wordAssembly.Challenge.Id)
                    .OrderBy(option => option.SortOrder)
                    .Select(option => option.Id)
                    .ToListAsync();
            }

            var wordResponse = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/word-assembly",
                new { challengeId = wordAssembly.Challenge.Id, orderedOptionIds = correctWordOrder });
            wordResponse.EnsureSuccessStatusCode();
            var wordResult = await wordResponse.Content.ReadFromJsonAsync<WordAssemblyAnswerResponse>();
            Assert.True(wordResult?.Correct);
            Assert.Empty(wordResult!.IncorrectOptionIds);

            var advanceResponse = await client.PostAsync($"/api/sessions/{session.Id}/next", null);
            Assert.Equal(HttpStatusCode.NoContent, advanceResponse.StatusCode);
            if (question < 3)
            {
                wordAssembly = await client.GetFromJsonAsync<ChallengeResponse>(
                    $"/api/sessions/{session.Id}/current-challenge");
                Assert.NotNull(wordAssembly?.WordAssembly);
                Assert.Equal(question + 2, wordAssembly.Challenge.QuestionNumber);
            }
        }

        var hangman = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(hangman?.Hangman);
        Assert.Equal("Hangman", hangman.Game.Type);
        Assert.Equal(7, hangman.Challenge.Number);
        Assert.Empty(hangman.Challenge.Options);
        Assert.All(hangman.Hangman.Pattern, character => Assert.Null(character));

        var wrongGuessResponse = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/hangman-guesses",
            new { challengeId = hangman.Challenge.Id, letter = "Z" });
        wrongGuessResponse.EnsureSuccessStatusCode();
        var wrongGuess = await wrongGuessResponse.Content.ReadFromJsonAsync<HangmanAnswerResponse>();
        Assert.False(wrongGuess?.Correct);
        Assert.False(wrongGuess?.Solved);
        Assert.Equal(1, wrongGuess?.Hangman.Mistakes);

        var persistedHangman = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.Contains("Z", persistedHangman!.Hangman!.GuessedLetters);
        Assert.Equal(1, persistedHangman.Hangman.Mistakes);

        HangmanAnswerResponse? solvedHangman = null;
        foreach (var letter in new[] { "T", "R", "A", "F", "I", "K", "V", "E" })
        {
            var guessResponse = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/hangman-guesses",
                new { challengeId = hangman.Challenge.Id, letter });
            guessResponse.EnsureSuccessStatusCode();
            solvedHangman = await guessResponse.Content.ReadFromJsonAsync<HangmanAnswerResponse>();
        }
        Assert.True(solvedHangman?.Solved);
        Assert.True(solvedHangman?.Correct);
        Assert.DoesNotContain(solvedHangman!.Hangman.Pattern, character => character is null);

        var completeResponse = await client.PostAsync($"/api/sessions/{session.Id}/next", null);
        Assert.Equal(HttpStatusCode.NoContent, completeResponse.StatusCode);

        var completedSession = await client.GetFromJsonAsync<SessionStatusResponse>(
            $"/api/sessions/{session.Id}");
        Assert.Equal("Completed", completedSession?.Status);
        Assert.Equal(2, completedSession?.LivesRemaining);
        Assert.True(completedSession?.Score > 0);

        var leaderboard = await client.GetFromJsonAsync<List<LeaderboardResponse>>("/api/leaderboard");
        Assert.Contains(leaderboard!, entry =>
            entry.PlayerName == "Testspelaren" && entry.Score == completedSession?.Score);
    }

    [Fact]
    public async Task LivesAndScorePersistAcrossQuestionsAndGames()
    {
        var started = await client.PostAsJsonAsync(
            "/api/sessions/",
            new { playerName = "Beständig spelare" });
        var session = await started.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(session);
        Assert.Equal(5, session.LivesRemaining);

        var quiz = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(quiz);

        (Guid Correct, Guid Wrong) options;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storedOptions = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .ChallengeOptions
                .Where(option => option.ChallengeId == quiz.Challenge.Id)
                .Select(option => new { option.Id, option.IsCorrect })
                .ToListAsync();
            options = (
                storedOptions.Single(option => option.IsCorrect).Id,
                storedOptions.First(option => !option.IsCorrect).Id);
        }

        var wrongResponse = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/answers",
            new { challengeId = quiz.Challenge.Id, optionId = options.Wrong });
        var wrong = await wrongResponse.Content.ReadFromJsonAsync<AnswerResponse>();
        Assert.False(wrong?.Correct);
        Assert.True(wrong?.Progress.LifeLost);
        Assert.Equal(4, wrong?.Progress.LivesRemaining);
        Assert.True(wrong?.RetryRequired);

        var afterWrong = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.Equal(4, afterWrong?.LivesRemaining);
        Assert.Equal(0, afterWrong?.Score);
        Assert.True(afterWrong?.Challenge.RetryRequired);

        await RetryChallengeAsync(session.Id, quiz.Challenge.Id);

        var correctResponse = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/answers",
            new { challengeId = quiz.Challenge.Id, optionId = options.Correct });
        var correct = await correctResponse.Content.ReadFromJsonAsync<AnswerResponse>();
        Assert.True(correct?.Correct);
        Assert.Equal(4, correct?.Progress.LivesRemaining);
        Assert.InRange(correct!.Progress.ScoreAwarded, 100, 1_000);

        for (var question = 1; question < 4; question++)
        {
            var nextQuizResponse = await client.PostAsync(
                $"/api/sessions/{session.Id}/next",
                null);
            Assert.Equal(HttpStatusCode.NoContent, nextQuizResponse.StatusCode);

            var nextQuiz = await client.GetFromJsonAsync<ChallengeResponse>(
                $"/api/sessions/{session.Id}/current-challenge");
            Assert.NotNull(nextQuiz);
            Assert.Equal("Quiz", nextQuiz.Game.Type);

            Guid nextCorrectOptionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                nextCorrectOptionId = await scope.ServiceProvider
                    .GetRequiredService<AppDbContext>()
                    .ChallengeOptions
                    .Where(option =>
                        option.ChallengeId == nextQuiz.Challenge.Id && option.IsCorrect)
                    .Select(option => option.Id)
                    .SingleAsync();
            }

            var nextQuizAnswer = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/answers",
                new
                {
                    challengeId = nextQuiz.Challenge.Id,
                    optionId = nextCorrectOptionId
                });
            nextQuizAnswer.EnsureSuccessStatusCode();
        }

        var nextResponse = await client.PostAsync($"/api/sessions/{session.Id}/next", null);
        Assert.Equal(HttpStatusCode.NoContent, nextResponse.StatusCode);
        var nextGame = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.Equal("Matching", nextGame?.Game.Type);
        Assert.Equal(4, nextGame?.LivesRemaining);
        Assert.True(nextGame?.Score > correct.Progress.Score);
    }

    [Fact]
    public async Task FifthWrongAnswerEndsTheEntireSession()
    {
        var started = await client.PostAsJsonAsync(
            "/api/sessions/",
            new { playerName = "Fem fel" });
        var session = await started.Content.ReadFromJsonAsync<SessionResponse>();
        var quiz = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session!.Id}/current-challenge");

        Guid wrongOptionId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            wrongOptionId = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .ChallengeOptions
                .Where(option => option.ChallengeId == quiz!.Challenge.Id && !option.IsCorrect)
                .Select(option => option.Id)
                .FirstAsync();
        }

        AnswerResponse? result = null;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var response = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/answers",
                new { challengeId = quiz!.Challenge.Id, optionId = wrongOptionId });
            response.EnsureSuccessStatusCode();
            result = await response.Content.ReadFromJsonAsync<AnswerResponse>();
            Assert.Equal(5 - attempt, result?.Progress.LivesRemaining);
            if (attempt < 5)
            {
                Assert.True(result?.RetryRequired);
                await RetryChallengeAsync(session.Id, quiz.Challenge.Id);
            }
        }

        Assert.True(result?.Progress.GameOver);
        var terminal = await client.GetFromJsonAsync<FailedSessionResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.True(terminal?.Completed);
        Assert.True(terminal?.Failed);
        Assert.Equal(0, terminal?.LivesRemaining);

        var leaderboard = await client.GetFromJsonAsync<List<LeaderboardResponse>>(
            "/api/leaderboard");
        var failedResult = leaderboard?.Single(entry => entry.PlayerName == "Fem fel");
        Assert.Equal("Abandoned", failedResult?.Status);
    }

    [Fact]
    public async Task LeaderboardRanksScoreBeforeCompletionTime()
    {
        var now = DateTimeOffset.UtcNow;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.GameSessions.AddRange(
                new EscapeRoom.Api.Domain.GameSession
                {
                    PlayerName = "Snabb med låg poäng",
                    StartedAtUtc = now.AddSeconds(-10),
                    CompletedAtUtc = now,
                    Status = EscapeRoom.Api.Domain.SessionStatus.Completed,
                    Score = 100
                },
                new EscapeRoom.Api.Domain.GameSession
                {
                    PlayerName = "Långsam med hög poäng",
                    StartedAtUtc = now.AddMinutes(-2),
                    CompletedAtUtc = now,
                    Status = EscapeRoom.Api.Domain.SessionStatus.Completed,
                    Score = 900
                });
            await db.SaveChangesAsync();
        }

        var leaderboard = await client.GetFromJsonAsync<List<LeaderboardResponse>>(
            "/api/leaderboard");
        var entries = leaderboard ?? throw new InvalidOperationException("Topplistan saknas.");
        var highScore = entries.Single(entry =>
            entry.PlayerName == "Långsam med hög poäng");
        var lowScore = entries.Single(entry =>
            entry.PlayerName == "Snabb med låg poäng");

        Assert.True(highScore.Rank < lowScore.Rank);
    }

    [Fact]
    public async Task ExpiredChallengeIsRegisteredAndItsTimerRestarts()
    {
        var started = await client.PostAsJsonAsync("/api/sessions/", new { playerName = "Tidstestaren" });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var session = await started.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(session);

        var challenge = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.NotNull(challenge);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storedSession = await db.GameSessions.SingleAsync(candidate => candidate.Id == session.Id);
            storedSession.CurrentChallengeStartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync();
        }

        var timeout = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/timeout",
            new { challengeId = challenge.Challenge.Id });
        timeout.EnsureSuccessStatusCode();
        var result = await timeout.Content.ReadFromJsonAsync<TimeoutResponse>();
        Assert.True(result?.Expired);
        Assert.Equal(
            "Game over – tiden tog slut. Alla liv är förlorade.",
            result?.Message);
        Assert.True(result?.Progress.GameOver);
        Assert.True(result?.Progress.TimedOut);
        Assert.Equal(0, result?.Progress.LivesRemaining);

        await using var verificationScope = factory.Services.CreateAsyncScope();
        var attempt = await verificationScope.ServiceProvider
            .GetRequiredService<AppDbContext>()
            .ChallengeAttempts
            .SingleAsync(candidate =>
                candidate.GameSessionId == session.Id && candidate.ChallengeId == challenge.Challenge.Id);
        Assert.True(attempt.WasExpired);
        Assert.False(attempt.IsCorrect);
        Assert.Null(attempt.SelectedOptionId);
    }

    [Fact]
    public async Task SixWrongSignalWordGuessesCostALifeAndResetAfterRetry()
    {
        var started = await client.PostAsJsonAsync("/api/sessions/", new { playerName = "Signaltestaren" });
        started.EnsureSuccessStatusCode();
        var session = await started.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(session);

        Guid hangmanChallengeId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            hangmanChallengeId = await db.Challenges
                .Where(challenge => challenge.Game.Type == EscapeRoom.Api.Domain.GameType.Hangman)
                .Select(challenge => challenge.Id)
                .SingleAsync();
            var storedSession = await db.GameSessions.SingleAsync(candidate => candidate.Id == session.Id);
            storedSession.CurrentChallengeId = hangmanChallengeId;
            storedSession.CurrentChallengeStartedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        HangmanAnswerResponse? lastResult = null;
        foreach (var letter in new[] { "B", "C", "D", "G", "H", "J" })
        {
            var response = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/hangman-guesses",
                new { challengeId = hangmanChallengeId, letter });
            response.EnsureSuccessStatusCode();
            lastResult = await response.Content.ReadFromJsonAsync<HangmanAnswerResponse>();
        }

        Assert.True(lastResult?.RoundReset);
        Assert.True(lastResult?.RetryRequired);
        Assert.Equal(4, lastResult?.Progress.LivesRemaining);
        Assert.Equal(0, lastResult?.Hangman.Mistakes);

        var whilePaused = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/hangman-guesses",
            new { challengeId = hangmanChallengeId, letter = "K" });
        Assert.Equal(HttpStatusCode.Conflict, whilePaused.StatusCode);

        var paused = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.True(paused!.Challenge.RetryRequired);

        var retried = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/retry",
            new { challengeId = hangmanChallengeId });
        retried.EnsureSuccessStatusCode();

        var restarted = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.False(restarted!.Challenge.RetryRequired);
        Assert.Empty(restarted.Hangman!.GuessedLetters);
        Assert.Equal(0, restarted.Hangman.Mistakes);

        var afterRetry = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/hangman-guesses",
            new { challengeId = hangmanChallengeId, letter = "B" });
        afterRetry.EnsureSuccessStatusCode();
        var afterRetryResult = await afterRetry.Content.ReadFromJsonAsync<HangmanAnswerResponse>();
        Assert.Equal(1, afterRetryResult?.Hangman.Mistakes);

        await using var verificationScope = factory.Services.CreateAsyncScope();
        var verifiedSession = await verificationScope.ServiceProvider.GetRequiredService<AppDbContext>()
            .GameSessions.SingleAsync(candidate => candidate.Id == session.Id);
        Assert.Equal(0, verifiedSession.TotalPenaltyMilliseconds);
        Assert.Equal(4, verifiedSession.LivesRemaining);
    }

    [Fact]
    public async Task PixelRevealsAddPermanentPenaltyAndResetAfterWrongAnswerAndTimeout()
    {
        var started = await client.PostAsJsonAsync("/api/sessions/", new { playerName = "Pixeltestaren" });
        var session = await started.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(session);

        Guid pixelChallengeId;
        Guid wrongOptionId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pixelChallenge = await db.Challenges
                .Include(challenge => challenge.Game)
                .Include(challenge => challenge.Options)
                .Where(challenge => challenge.Game.Type == EscapeRoom.Api.Domain.GameType.PixelHunt)
                .OrderBy(challenge => challenge.SortOrder)
                .FirstAsync();
            pixelChallengeId = pixelChallenge.Id;
            wrongOptionId = pixelChallenge.Options.Single(option => !option.IsCorrect && option.SortOrder == 1).Id;
            var storedSession = await db.GameSessions.SingleAsync(candidate => candidate.Id == session.Id);
            storedSession.CurrentChallengeId = pixelChallengeId;
            storedSession.CurrentChallengeStartedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        var unrelatedReveal = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/pixel-reveal",
            new { challengeId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, unrelatedReveal.StatusCode);

        for (var reveal = 1; reveal <= 5; reveal++)
        {
            var response = await client.PostAsJsonAsync(
                $"/api/sessions/{session.Id}/pixel-reveal",
                new { challengeId = pixelChallengeId });
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<PixelRevealResponse>();
            Assert.Equal(reveal, result?.PixelRevealCount);
            Assert.Equal(reveal * 5, result?.PenaltySeconds);
            Assert.True(result?.ElapsedMilliseconds >= reveal * 5_000);
        }

        var sixthReveal = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/pixel-reveal",
            new { challengeId = pixelChallengeId });
        Assert.Equal(HttpStatusCode.Conflict, sixthReveal.StatusCode);

        var wrongAnswer = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/answers",
            new { challengeId = pixelChallengeId, optionId = wrongOptionId });
        wrongAnswer.EnsureSuccessStatusCode();
        Assert.False((await wrongAnswer.Content.ReadFromJsonAsync<AnswerResponse>())?.Correct);

        var restarted = await client.GetFromJsonAsync<ChallengeResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.Equal(0, restarted?.Challenge.PixelRevealCount);
        Assert.True(restarted?.ElapsedMilliseconds >= 25_000);
        Assert.True(restarted?.Challenge.RetryRequired);
        await RetryChallengeAsync(session.Id, pixelChallengeId);

        var oneMoreReveal = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/pixel-reveal",
            new { challengeId = pixelChallengeId });
        oneMoreReveal.EnsureSuccessStatusCode();
        Assert.Equal(30, (await oneMoreReveal.Content.ReadFromJsonAsync<PixelRevealResponse>())?.PenaltySeconds);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storedSession = await db.GameSessions.SingleAsync(candidate => candidate.Id == session.Id);
            storedSession.CurrentChallengeStartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync();
        }

        var timeout = await client.PostAsJsonAsync(
            $"/api/sessions/{session.Id}/timeout",
            new { challengeId = pixelChallengeId });
        timeout.EnsureSuccessStatusCode();
        Assert.True((await timeout.Content.ReadFromJsonAsync<TimeoutResponse>())?.Expired);

        var afterTimeout = await client.GetFromJsonAsync<FailedSessionResponse>(
            $"/api/sessions/{session.Id}/current-challenge");
        Assert.True(afterTimeout?.Completed);
        Assert.True(afterTimeout?.Failed);
        Assert.Equal(0, afterTimeout?.LivesRemaining);
        await using var verificationScope = factory.Services.CreateAsyncScope();
        var verifiedSession = await verificationScope.ServiceProvider.GetRequiredService<AppDbContext>()
            .GameSessions.SingleAsync(candidate => candidate.Id == session.Id);
        Assert.Equal(30_000, verifiedSession.TotalPenaltyMilliseconds);
    }

    private async Task RetryChallengeAsync(Guid sessionId, Guid challengeId)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/sessions/{sessionId}/retry",
            new { challengeId });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed record SessionResponse(Guid Id, int Score, int LivesRemaining);
    private sealed record ChallengeResponse(
        GameBody Game,
        ChallengeBody Challenge,
        MatchingBody? Matching,
        SortingBody? Sorting,
        WordAssemblyBody? WordAssembly,
        HangmanBody? Hangman,
        long ElapsedMilliseconds,
        int Score,
        int LivesRemaining);
    private sealed record GameBody(string Type);
    private sealed record ChallengeBody(
        Guid Id,
        int Number,
        int Total,
        int QuestionNumber,
        int QuestionTotal,
        string? ImagePath,
        int PixelRevealCount,
        bool RetryRequired,
        List<OptionBody> Options,
        string Prompt = "",
        bool ContentHidden = false);
    private sealed record MatchingBody(
        List<MatchingScenarioBody> Scenarios,
        List<MatchingDestinationBody> Destinations);
    private sealed record MatchingDestinationBody(string Text, string IconKey);
    private sealed record MatchingScenarioBody(Guid Id, string Prompt, List<OptionBody> Options);
    private sealed record SortingBody(List<OptionBody> Cards, List<string> Categories);
    private sealed record WordAssemblyBody(List<OptionBody> Parts);
    private sealed record HangmanBody(
        List<string?> Pattern,
        List<string> GuessedLetters,
        int Mistakes,
        int MaxMistakes,
        bool Solved);
    private sealed record MatchSelectionRequest(Guid ChallengeId, Guid OptionId);
    private sealed record SortingPlacementRequest(Guid OptionId, string? Category);
    private sealed record OptionBody(Guid Id, string Text, bool? IsCorrect);
    private sealed record ProgressResponse(
        int Score,
        int ScoreAwarded,
        int LivesRemaining,
        bool LifeLost,
        bool GameOver,
        bool TimedOut);
    private sealed record AnswerResponse(
        bool Correct,
        bool Completed,
        ProgressResponse Progress,
        bool RetryRequired);
    private sealed record MatchingAnswerResponse(
        bool Correct,
        List<Guid> IncorrectChallengeIds,
        bool RetryRequired);
    private sealed record SortingAnswerResponse(
        bool Correct,
        bool Expired,
        List<Guid> IncorrectOptionIds,
        long CurrentChallengePenaltyMilliseconds,
        long ElapsedMilliseconds,
        bool RetryRequired);
    private sealed record WordAssemblyAnswerResponse(
        bool Correct,
        bool Expired,
        List<Guid> IncorrectOptionIds,
        bool RetryRequired);
    private sealed record HangmanAnswerResponse(
        bool Correct,
        bool Solved,
        bool RoundReset,
        bool RetryRequired,
        HangmanBody Hangman,
        ProgressResponse Progress);
    private sealed record SessionStatusResponse(string Status, int Score, int LivesRemaining);
    private sealed record FailedSessionResponse(bool Completed, bool Failed, int Score, int LivesRemaining);
    private sealed record TimeoutResponse(
        bool Expired,
        string Message,
        ProgressResponse Progress);
    private sealed record PixelRevealResponse(int PixelRevealCount, int PenaltySeconds, long ElapsedMilliseconds);
    private sealed record LeaderboardResponse(
        int Rank,
        string PlayerName,
        int Score,
        string Status);
}
