import { expect, test, type Page } from "@playwright/test";
import type { ChallengeResponse, GameType } from "../src/types";

// The start button stays locked until the backend reports that it is ready.
test.beforeEach(async ({ page }) => {
  await page.route("**/health/ready", (route) => route.fulfill({ json: { status: "Healthy" } }));
});

const sessionId = "00000000-0000-0000-0000-000000000001";

function challengeResponse(type: GameType): ChallengeResponse {
  return {
    completed: false,
    sessionId,
    playerName: "Ada",
    startedAtUtc: new Date().toISOString(),
    elapsedMilliseconds: 1_000,
    score: 0,
    livesRemaining: 5,
    game: {
      id: `game-${type}`,
      slug: type.toLowerCase(),
      title: type,
      summary: "Lös uppgiften.",
      sortOrder: 1,
      type,
    },
    challenge: {
      id: `challenge-${type}`,
      prompt: `Uppgift för ${type}`,
      imagePath: null,
      number: 1,
      total: 7,
      timeLimitSeconds: 300,
      questionNumber: 1,
      questionTotal: 2,
      pixelRevealCount: 0,
      currentChallengePenaltyMilliseconds: 0,
      awaitingNext: false,
      retryRequired: false,
      challengeStartedAtUtc: new Date().toISOString(),
      secondsRemaining: 300,
      options: [],
    },
    matching: null,
    sorting: null,
    wordAssembly: null,
    hangman: null,
  };
}

async function mockCurrentChallenge(page: Page, response: ChallengeResponse) {
  await page.route(`**/api/sessions/${sessionId}/current-challenge`, (route) =>
    route.fulfill({ json: response }));
}

async function mockSubmission(
  page: Page,
  endpoint: string,
  response: object,
) {
  await page.route(`**/api/sessions/${sessionId}/${endpoint}`, (route) =>
    route.fulfill({ json: response }));
}

test("en besökare kan starta en ny spelomgång", async ({ page }) => {
  const quiz = challengeResponse("Quiz");
  quiz.challenge.prompt = "Vilket färdmedel går på räls?";
  quiz.challenge.options = [
    { id: "train", text: "Tåg" },
    { id: "car", text: "Bil" },
  ];

  await page.route("**/api/games", (route) => route.fulfill({
    json: [quiz.game],
  }));
  await page.route("**/api/leaderboard", (route) => route.fulfill({ json: [] }));
  await page.route("**/api/privacy", (route) => route.fulfill({
    json: { mode: "Event", retentionDays: 30 },
  }));
  await page.route("**/api/sessions/", async (route) => {
    expect(route.request().postDataJSON()).toEqual({ playerName: "Ada" });
    await route.fulfill({
      json: {
        id: sessionId,
        playerName: "Ada",
        experienceMode: "Event",
        startedAtUtc: new Date().toISOString(),
        completedAtUtc: null,
        status: "InProgress",
        elapsedMilliseconds: 0,
        score: 0,
        livesRemaining: 5,
      },
    });
  });
  await mockCurrentChallenge(page, quiz);

  await page.goto("/");
  await page.getByLabel("DITT SMEKNAMN").fill("Ada");
  await page.getByRole("button", { name: /starta uppdraget/i }).click();

  await expect(page).toHaveURL(`/play/${sessionId}`);
  await expect(page.getByRole("heading", { name: "Vilket färdmedel går på räls?" }))
    .toBeVisible();
});

test("en spelare utan liv kan börja om med samma namn", async ({ page }) => {
  const retrySessionId = "00000000-0000-0000-0000-000000000002";
  const restartedChallenge = challengeResponse("Quiz");
  restartedChallenge.sessionId = retrySessionId;
  restartedChallenge.challenge.prompt = "Första aktiva uppdraget";
  restartedChallenge.challenge.options = [
    { id: "train", text: "Tåg" },
    { id: "car", text: "Bil" },
  ];

  await page.route(`**/api/sessions/${sessionId}/current-challenge`, (route) =>
    route.fulfill({
      json: {
        completed: true,
        failed: true,
        playerName: "Ada",
        elapsedMilliseconds: 12_000,
        score: 1_800,
        livesRemaining: 0,
      },
    }));
  await page.route("**/api/sessions/", async (route) => {
    expect(route.request().postDataJSON()).toEqual({ playerName: "Ada" });
    await route.fulfill({
      json: {
        id: retrySessionId,
        playerName: "Ada",
        experienceMode: "Event",
        startedAtUtc: new Date().toISOString(),
        completedAtUtc: null,
        status: "InProgress",
        elapsedMilliseconds: 0,
        score: 0,
        livesRemaining: 5,
      },
    });
  });
  await page.route(`**/api/sessions/${retrySessionId}/current-challenge`,
    (route) => route.fulfill({ json: restartedChallenge }));

  await page.goto(`/play/${sessionId}`);
  await expect(page.getByRole("heading", { name: "Uppdraget misslyckades." }))
    .toBeVisible();
  await page.getByRole("button", { name: "Försök igen" }).click();

  await expect(page).toHaveURL(`/play/${retrySessionId}`);
  await expect(page.getByRole("heading", { name: "Första aktiva uppdraget" }))
    .toBeVisible();
});

test("ett fel svar pausar tiden och döljer uppdraget tills spelaren försöker igen", async ({ page }) => {
  const quiz = challengeResponse("Quiz");
  quiz.challenge.options = [
    { id: "wrong", text: "Felaktigt alternativ" },
    { id: "correct", text: "Rätt svar" },
  ];
  await mockCurrentChallenge(page, quiz);
  await mockSubmission(page, "answers", {
    correct: false,
    expired: false,
    message: "Det var inte rätt svar. Tryck på Försök igen när du är redo.",
    retryRequired: true,
    challengeStartedAtUtc: quiz.challenge.challengeStartedAtUtc,
    timeLimitSeconds: 300,
    secondsRemaining: 241,
    progress: {
      score: 0,
      scoreAwarded: 0,
      livesRemaining: 4,
      lifeLost: true,
      gameOver: false,
      timedOut: false,
    },
  });
  await page.route(`**/api/sessions/${sessionId}/retry`, async (route) => {
    expect(route.request().postDataJSON()).toEqual({ challengeId: "challenge-Quiz" });
    await route.fulfill({
      json: {
        retryRequired: false,
        challengeStartedAtUtc: new Date().toISOString(),
        timeLimitSeconds: 300,
        currentChallengePenaltyMilliseconds: 0,
        secondsRemaining: 241,
      },
    });
  });

  await page.goto(`/play/${sessionId}`);
  await page.getByText("Felaktigt alternativ", { exact: true }).click();
  await page.getByRole("button", { name: "Bekräfta svar" }).click();

  // While paused only the pause panel is shown; the question is hidden.
  await expect(page.getByRole("heading", { name: "Fel svar" })).toBeVisible();
  await expect(page.getByRole("region", { name: "Fel svar" }).getByText("4 liv kvar")).toBeVisible();
  const retry = page.getByRole("button", { name: "Försök igen" });
  await expect(retry).toBeFocused();
  await expect(page.getByText("Uppgift för Quiz")).toBeHidden();
  await expect(page.getByText("Felaktigt alternativ")).toBeHidden();
  await expect(page.getByRole("button", { name: "Bekräfta svar" })).toBeHidden();

  await retry.click();
  await expect(page.getByRole("heading", { name: "Fel svar" })).toBeHidden();
  await expect(page.getByText("Uppgift för Quiz")).toBeVisible();
  await expect(page.getByText(/^\d+ SEK$/)).toBeVisible();
  // The wrong selection and its message are cleared for the next attempt.
  await expect(page.getByText("Det var inte rätt svar.", { exact: false })).toBeHidden();
  await expect(page.getByRole("button", { name: "Bekräfta svar" })).toBeDisabled();
});

test("en omladdad sida under pausen hämtar uppdraget först efter Försök igen", async ({ page }) => {
  const visible = challengeResponse("Quiz");
  const hidden = challengeResponse("Quiz");
  hidden.challenge.retryRequired = true;
  hidden.challenge.contentHidden = true;
  hidden.challenge.prompt = "";
  hidden.challenge.options = [];
  hidden.livesRemaining = 3;
  let current = hidden;
  await page.route(`**/api/sessions/${sessionId}/current-challenge`, (route) =>
    route.fulfill({ json: current }));
  await page.route(`**/api/sessions/${sessionId}/retry`, async (route) => {
    current = visible;
    await route.fulfill({
      json: {
        retryRequired: false,
        challengeStartedAtUtc: new Date().toISOString(),
        timeLimitSeconds: 300,
        currentChallengePenaltyMilliseconds: 0,
        secondsRemaining: 200,
      },
    });
  });

  await page.goto(`/play/${sessionId}`);
  await expect(page.getByRole("heading", { name: "Fel svar" })).toBeVisible();
  await expect(page.getByRole("region", { name: "Fel svar" }).getByText("3 liv kvar")).toBeVisible();

  await page.getByRole("button", { name: "Försök igen" }).click();
  await expect(page.getByText("Uppgift för Quiz")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Fel svar" })).toBeHidden();
});

test("timeout försöker igen när serverklockan fortfarande har tid kvar", async ({ page }) => {
  let current = challengeResponse("Quiz");
  current.challenge.timeLimitSeconds = 1;
  current.challenge.secondsRemaining = 0;
  current.challenge.challengeStartedAtUtc = new Date(Date.now() - 1_100).toISOString();
  current.challenge.options = [
    { id: "train", text: "Tåg" },
    { id: "car", text: "Bil" },
  ];

  await page.route(`**/api/sessions/${sessionId}/current-challenge`, (route) =>
    route.fulfill({ json: current }));

  let timeoutAttempts = 0;
  await page.route(`**/api/sessions/${sessionId}/timeout`, async (route) => {
    timeoutAttempts += 1;
    expect(route.request().postDataJSON()).toEqual({ challengeId: "challenge-Quiz" });

    if (timeoutAttempts === 1) {
      const serverStartedAt = new Date(Date.now() - 800).toISOString();
      current = {
        ...current,
        challenge: {
          ...current.challenge,
          challengeStartedAtUtc: serverStartedAt,
          secondsRemaining: 0.2,
        },
      };
      await route.fulfill({
        json: {
          expired: false,
          challengeStartedAtUtc: serverStartedAt,
          timeLimitSeconds: 1,
          secondsRemaining: 0.2,
        },
      });
      return;
    }

    await route.fulfill({
      json: {
        expired: true,
        message: "Game over – tiden tog slut. Alla liv är förlorade.",
        challengeStartedAtUtc: new Date().toISOString(),
        timeLimitSeconds: 1,
        secondsRemaining: 1,
        currentChallengePenaltyMilliseconds: 0,
        progress: {
          score: 0,
          scoreAwarded: 0,
          livesRemaining: 0,
          lifeLost: true,
          gameOver: true,
          timedOut: true,
        },
      },
    });
  });

  await page.goto(`/play/${sessionId}`);
  await expect(page.getByText("Game over", { exact: true })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Uppdraget misslyckades." }))
    .toBeVisible({ timeout: 5_000 });
  expect(timeoutAttempts).toBe(2);
});

for (const game of [
  { type: "Quiz", option: "Tåg", optionId: "train" },
  { type: "TrueFalse", option: "Sant", optionId: "true" },
  { type: "PixelHunt", option: "Vägmärke", optionId: "sign" },
] satisfies Array<{ type: "Quiz" | "TrueFalse" | "PixelHunt"; option: string; optionId: string }>) {
  test(`${game.type} skickar spelarens valda svar`, async ({ page }) => {
    const response = challengeResponse(game.type);
    response.challenge.options = [
      { id: game.optionId, text: game.option },
      { id: "other", text: game.type === "TrueFalse" ? "Falskt" : "Annat svar" },
    ];
    if (game.type === "PixelHunt") {
      response.challenge.imagePath = "data:image/svg+xml,<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20'><rect width='20' height='20' fill='red'/></svg>";
    }
    await mockCurrentChallenge(page, response);
    await mockSubmission(page, "answers", {
      correct: true,
      completed: false,
      successMessage: "Rätt svar!",
      elapsedMilliseconds: 2_000,
    });

    await page.goto(`/play/${sessionId}`);
    const answerRequest = page.waitForRequest(`**/api/sessions/${sessionId}/answers`);
    await page.getByText(game.option, { exact: true }).click();
    const submitAnswer = page.getByRole("button", { name: /bekräfta svar/i });
    await expect(submitAnswer).toBeEnabled();
    await submitAnswer.click();

    expect((await answerRequest).postDataJSON()).toEqual({
      challengeId: `challenge-${game.type}`,
      optionId: game.optionId,
    });
    await expect(page.getByRole("status")).toHaveText("Rätt svar!");
  });
}

test("Risk & Säkerhet kopplar en händelse till vald riskzon", async ({ page }) => {
  const response = challengeResponse("Matching");
  response.matching = {
    scenarios: [{
      id: "scenario-1",
      prompt: "Ett tåg närmar sig en korsning.",
      imagePath: null,
      options: [{
        id: "crossing-option",
        text: "Järnvägskorsning",
        iconKey: "train-front",
      }],
    }],
    destinations: [{ text: "Järnvägskorsning", iconKey: "train-front" }],
  };
  await mockCurrentChallenge(page, response);
  await mockSubmission(page, "matches", {
    correct: true,
    incorrectChallengeIds: [],
    successMessage: "Alla kopplingar är rätt!",
    elapsedMilliseconds: 2_000,
  });

  await page.goto(`/play/${sessionId}`);
  await page.getByRole("button", { name: /ett tåg närmar sig/i }).click();
  await page.getByRole("button", { name: /järnvägskorsning/i }).click();
  const request = page.waitForRequest(`**/api/sessions/${sessionId}/matches`);
  await page.getByRole("button", { name: /kontrollera kopplingar/i }).click();

  expect((await request).postDataJSON()).toEqual({
    challengeId: "challenge-Matching",
    selections: [{ challengeId: "scenario-1", optionId: "crossing-option" }],
  });
  await expect(page.getByRole("status")).toHaveText("Alla kopplingar är rätt!");
});

test("Sortera rätt placerar och skickar kortets målområde", async ({ page }) => {
  const response = challengeResponse("Sorting");
  response.sorting = {
    cards: [{ id: "card-1", text: "Tågtrafikledning" }],
    categories: ["Trafikledning"],
  };
  await mockCurrentChallenge(page, response);
  await mockSubmission(page, "sorting", {
    correct: true,
    incorrectOptionIds: [],
    currentChallengePenaltyMilliseconds: 0,
    successMessage: "Rätt sorterat!",
    elapsedMilliseconds: 2_000,
  });

  await page.goto(`/play/${sessionId}`);
  await page.getByRole("button", { name: "Tågtrafikledning" }).click();
  await page.getByRole("region", { name: "Sorteringsområde Trafikledning" })
    .getByRole("button", { name: /placera här/i }).click();
  const request = page.waitForRequest(`**/api/sessions/${sessionId}/sorting`);
  await page.getByRole("button", { name: /kontrollera sortering/i }).click();

  expect((await request).postDataJSON()).toEqual({
    challengeId: "challenge-Sorting",
    placements: [{ optionId: "card-1", category: "Trafikledning" }],
  });
  await expect(page.getByText("Rätt sorterat!", { exact: true })).toBeVisible();
});

test("Bilda ordet ändrar ordning och skickar orddelarna", async ({ page }) => {
  const response = challengeResponse("WordAssembly");
  response.wordAssembly = {
    parts: [
      { id: "system", text: "System" },
      { id: "traffic", text: "Trafik" },
    ],
  };
  await mockCurrentChallenge(page, response);
  await mockSubmission(page, "word-assembly", {
    correct: true,
    incorrectOptionIds: [],
    successMessage: "Ordet är rätt!",
    elapsedMilliseconds: 2_000,
  });

  await page.goto(`/play/${sessionId}`);
  await page.getByRole("button", { name: "Flytta System åt höger" }).click();
  const request = page.waitForRequest(`**/api/sessions/${sessionId}/word-assembly`);
  await page.getByRole("button", { name: /kontrollera ordning/i }).click();

  expect((await request).postDataJSON()).toEqual({
    challengeId: "challenge-WordAssembly",
    orderedOptionIds: ["traffic", "system"],
  });
  await expect(page.getByText("Ordet är rätt!", { exact: true })).toBeVisible();
});

test("Signalordet skickar en tangentbordsgissning och uppdaterar ordet", async ({ page }) => {
  const response = challengeResponse("Hangman");
  response.hangman = {
    pattern: [null, null],
    guessedLetters: [],
    mistakes: 0,
    maxMistakes: 6,
    solved: false,
  };
  await mockCurrentChallenge(page, response);
  await mockSubmission(page, "hangman-guesses", {
    correct: true,
    solved: false,
    roundReset: false,
    message: "Bokstaven finns i ordet.",
    elapsedMilliseconds: 2_000,
    hangman: {
      pattern: ["T", null],
      guessedLetters: ["T"],
      mistakes: 0,
      maxMistakes: 6,
      solved: false,
    },
  });

  await page.goto(`/play/${sessionId}`);
  const request = page.waitForRequest(`**/api/sessions/${sessionId}/hangman-guesses`);
  await page.getByRole("button", { name: "Gissa på T" }).click();

  expect((await request).postDataJSON()).toEqual({
    challengeId: "challenge-Hangman",
    letter: "T",
  });
  await expect(page.getByRole("status")).toHaveText("Bokstaven finns i ordet.");
  await expect(page.getByRole("button", { name: "T, redan gissad" })).toBeDisabled();
});

test("Signalordet kostar ett liv när ordet inte löses och startar om med nya bokstäver", async ({ page }) => {
  const response = challengeResponse("Hangman");
  response.hangman = {
    pattern: [null, null],
    guessedLetters: ["A", "B", "C", "D", "E"],
    mistakes: 5,
    maxMistakes: 6,
    solved: false,
  };
  await mockCurrentChallenge(page, response);
  await mockSubmission(page, "hangman-guesses", {
    correct: false,
    solved: false,
    expired: false,
    roundReset: true,
    retryRequired: true,
    message: "Signalen visar stopp och du förlorade ett liv.",
    challengeStartedAtUtc: new Date().toISOString(),
    timeLimitSeconds: 300,
    secondsRemaining: 300,
    elapsedMilliseconds: 2_000,
    hangman: {
      pattern: [null, null],
      guessedLetters: [],
      mistakes: 0,
      maxMistakes: 6,
      solved: false,
    },
    progress: {
      score: 0,
      scoreAwarded: 0,
      livesRemaining: 4,
      lifeLost: true,
      gameOver: false,
      timedOut: false,
    },
  });
  await page.route(`**/api/sessions/${sessionId}/retry`, async (route) => {
    await route.fulfill({
      json: {
        retryRequired: false,
        challengeStartedAtUtc: new Date().toISOString(),
        timeLimitSeconds: 300,
        currentChallengePenaltyMilliseconds: 0,
        secondsRemaining: 300,
      },
    });
  });

  await page.goto(`/play/${sessionId}`);
  await page.getByRole("button", { name: "Gissa på F" }).click();

  await expect(page.getByRole("heading", { name: "Fel svar" })).toBeVisible();
  await expect(page.getByRole("region", { name: "Fel svar" }).getByText("4 liv kvar")).toBeVisible();
  await expect(page.getByRole("button", { name: "Gissa på F" })).toBeHidden();

  await page.getByRole("button", { name: "Försök igen" }).click();
  await expect(page.getByRole("heading", { name: "Fel svar" })).toBeHidden();
  // The letters start over for the next attempt.
  await expect(page.getByRole("button", { name: "Gissa på A" })).toBeEnabled();
  await expect(page.getByRole("button", { name: "Gissa på F" })).toBeEnabled();
});
