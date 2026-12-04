import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { api, ApiError } from "../lib/api";
import { StartPage } from "./StartPage";

vi.mock("../lib/api", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../lib/api")>()),
  api: {
    games: vi.fn(),
    leaderboard: vi.fn(),
    privacy: vi.fn(),
    startSession: vi.fn(),
  },
}));

function renderStartPage() {
  return render(
    <MemoryRouter initialEntries={["/"]}>
      <Routes>
        <Route path="/" element={<StartPage />} />
        <Route path="/play/:sessionId" element={<h1>Spelsidan</h1>} />
      </Routes>
    </MemoryRouter>,
  );
}

describe("StartPage", () => {
  beforeEach(() => {
    vi.mocked(api.games).mockResolvedValue([{
      id: "game-1",
      slug: "uppdraget",
      title: "Uppdraget",
      summary: "Testa Trafikverkets uppdrag.",
      sortOrder: 1,
      type: "Quiz",
    }]);
    vi.mocked(api.leaderboard).mockResolvedValue([]);
    vi.mocked(api.privacy).mockResolvedValue({ mode: "Event", retentionDays: 30 });
    vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response(null, { status: 200 })));
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it("startar en session och navigerar till den skapade spelomgången", async () => {
    vi.mocked(api.startSession).mockResolvedValue({
      id: "session-123",
      playerName: "Ada",
      experienceMode: "Event",
      startedAtUtc: "2026-10-21T10:00:00Z",
      completedAtUtc: null,
      status: "InProgress",
      elapsedMilliseconds: 0,
      score: 0,
      livesRemaining: 5,
    });
    const user = userEvent.setup();
    renderStartPage();

    const startButton = screen.getByRole("button", { name: /starta uppdraget/i });
    expect(startButton).toBeDisabled();

    await user.type(screen.getByLabelText("DITT SMEKNAMN"), "Ada");
    await waitFor(() => expect(startButton).toBeEnabled());
    await user.click(startButton);

    await waitFor(() => expect(api.startSession).toHaveBeenCalledWith("Ada"));
    expect(await screen.findByRole("heading", { name: "Spelsidan" })).toBeVisible();
  });

  it("visar serverfelet och stannar kvar om sessionen inte kan startas", async () => {
    vi.mocked(api.startSession).mockRejectedValue(new Error("För många nya spelomgångar."));
    const user = userEvent.setup();
    renderStartPage();

    await user.type(screen.getByLabelText("DITT SMEKNAMN"), "Ada");
    const startButton = screen.getByRole("button", { name: /starta uppdraget/i });
    await waitFor(() => expect(startButton).toBeEnabled());
    await user.click(startButton);

    expect(await screen.findByRole("alert")).toHaveTextContent("För många nya spelomgångar.");
    expect(screen.queryByRole("heading", { name: "Spelsidan" })).not.toBeInTheDocument();
  });

  it("förklarar vilka speluppgifter som sparas och hur länge", async () => {
    renderStartPage();

    const notice = await screen.findByRole("complementary", {
      name: "Information om sparade speluppgifter",
    });
    expect(notice).toHaveTextContent("Använd ett smeknamn");
    expect(notice).toHaveTextContent("sparas i 30 dagar och raderas sedan automatiskt");
    expect(notice).toHaveTextContent("visas offentligt");
  });

  it("låser startknappen och räknar ner tills servern har vaknat", async () => {
    let wake: (response: Response) => void = () => undefined;
    vi.stubGlobal("fetch", vi.fn().mockReturnValue(
      new Promise<Response>((resolve) => { wake = resolve; }),
    ));
    const user = userEvent.setup();
    renderStartPage();
    await user.type(screen.getByLabelText("DITT SMEKNAMN"), "Ada");

    expect(await screen.findByRole("status", {}, { timeout: 4_000 }))
      .toHaveTextContent("Servern startar");
    expect(screen.getByText(/Klar om cirka \d+ s/)).toBeInTheDocument();
    const waitingButton = screen.getByRole("button", { name: /väntar på servern/i });
    expect(waitingButton).toBeDisabled();
    expect(api.leaderboard).toHaveBeenCalledTimes(1);

    wake(new Response(null, { status: 200 }));

    expect(await screen.findByRole("button", { name: /starta uppdraget/i })).toBeEnabled();
    expect(screen.queryByText(/Servern startar/)).not.toBeInTheDocument();
    expect(api.leaderboard).toHaveBeenCalledTimes(2);
  });

  it("försöker starta igen medan servern vaknar", async () => {
    vi.mocked(api.startSession)
      .mockRejectedValueOnce(new ApiError("Servern svarar inte.", 503))
      .mockResolvedValue({
        id: "session-456",
        playerName: "Ada",
        experienceMode: "Demo",
        startedAtUtc: "2026-10-21T10:00:00Z",
        completedAtUtc: null,
        status: "InProgress",
        elapsedMilliseconds: 0,
        score: 0,
        livesRemaining: 5,
      });
    const user = userEvent.setup();
    renderStartPage();

    await user.type(screen.getByLabelText("DITT SMEKNAMN"), "Ada");
    const startButton = screen.getByRole("button", { name: /starta uppdraget/i });
    await waitFor(() => expect(startButton).toBeEnabled());
    await user.click(startButton);

    expect(await screen.findByRole("heading", { name: "Spelsidan" }, { timeout: 5_000 }))
      .toBeVisible();
    expect(api.startSession).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });
});
