import { useCallback, useEffect, useRef, useState } from "react";

export type ServerStatus = "checking" | "waking" | "ready" | "unavailable";

/** Show the "waking" message only when the server is noticeably slow. */
const SLOW_RESPONSE_MS = 2_500;
const RETRY_DELAY_MS = 4_000;
const ATTEMPT_TIMEOUT_MS = 30_000;
/** A free hosting instance can need about a minute to start; stop after that. */
const GIVE_UP_AFTER_MS = 150_000;

/** Used for the countdown until this browser has measured a real start. */
const DEFAULT_WAKE_ESTIMATE_MS = 50_000;
const MIN_WAKE_ESTIMATE_MS = 15_000;
const MAX_WAKE_ESTIMATE_MS = 120_000;
const WAKE_ESTIMATE_KEY = "trv-server-wake-ms";

function readWakeEstimate() {
  try {
    const stored = Number(window.localStorage.getItem(WAKE_ESTIMATE_KEY));
    return Number.isFinite(stored) && stored > 0
      ? clampEstimate(stored)
      : DEFAULT_WAKE_ESTIMATE_MS;
  } catch {
    return DEFAULT_WAKE_ESTIMATE_MS;
  }
}

function storeWakeDuration(durationMs: number) {
  try {
    window.localStorage.setItem(
      WAKE_ESTIMATE_KEY,
      String(Math.round(clampEstimate(durationMs))),
    );
  } catch {
    // Private browsing can block storage; the default estimate is used instead.
  }
}

function clampEstimate(milliseconds: number) {
  return Math.min(MAX_WAKE_ESTIMATE_MS, Math.max(MIN_WAKE_ESTIMATE_MS, milliseconds));
}

async function isServerReady(signal: AbortSignal) {
  const attempt = new AbortController();
  const abortAttempt = () => attempt.abort();
  signal.addEventListener("abort", abortAttempt);
  const timeout = window.setTimeout(abortAttempt, ATTEMPT_TIMEOUT_MS);
  try {
    const response = await fetch("/health/ready", {
      cache: "no-store",
      signal: attempt.signal,
    });
    return response.ok;
  } catch {
    return false;
  } finally {
    window.clearTimeout(timeout);
    signal.removeEventListener("abort", abortAttempt);
  }
}

export type ServerWake = {
  status: ServerStatus;
  /**
   * Estimated seconds until the server is ready while it is waking. The
   * server cannot report its own start time, so this is based on how long the
   * last start took in this browser. Zero means "any moment now".
   */
  secondsRemaining: number;
  /** Start checking again after the server was reported unavailable. */
  retry: () => void;
};

/**
 * Wakes a sleeping backend as soon as the page opens, so the player can read
 * the instructions and choose a nickname while the server starts.
 */
export function useServerWake(onReady?: () => void): ServerWake {
  const [status, setStatus] = useState<ServerStatus>("checking");
  const [secondsRemaining, setSecondsRemaining] = useState(0);
  const [attempt, setAttempt] = useState(0);
  const onReadyRef = useRef(onReady);
  useEffect(() => {
    onReadyRef.current = onReady;
  });

  useEffect(() => {
    const controller = new AbortController();
    const startedAt = Date.now();
    const estimateMs = readWakeEstimate();
    let wasWaking = false;

    const updateCountdown = () => {
      const remaining = estimateMs - (Date.now() - startedAt);
      setSecondsRemaining(Math.max(0, Math.ceil(remaining / 1000)));
    };
    const markWaking = () => {
      if (controller.signal.aborted) return;
      wasWaking = true;
      updateCountdown();
      setStatus((current) => (current === "checking" ? "waking" : current));
    };
    const slowTimer = window.setTimeout(markWaking, SLOW_RESPONSE_MS);
    const countdown = window.setInterval(() => {
      if (wasWaking) updateCountdown();
    }, 1_000);
    const stopTimers = () => {
      window.clearTimeout(slowTimer);
      window.clearInterval(countdown);
    };

    async function poll() {
      while (!controller.signal.aborted) {
        if (await isServerReady(controller.signal)) {
          stopTimers();
          if (controller.signal.aborted) return;
          if (wasWaking) storeWakeDuration(Date.now() - startedAt);
          setStatus("ready");
          onReadyRef.current?.();
          return;
        }

        if (controller.signal.aborted) return;
        markWaking();
        if (Date.now() - startedAt > GIVE_UP_AFTER_MS) {
          stopTimers();
          setStatus("unavailable");
          return;
        }
        await new Promise((resolve) => window.setTimeout(resolve, RETRY_DELAY_MS));
      }
    }

    void poll();
    return () => {
      controller.abort();
      stopTimers();
    };
  }, [attempt]);

  const retry = useCallback(() => {
    setStatus("checking");
    setAttempt((current) => current + 1);
  }, []);

  return { status, secondsRemaining, retry };
}

/**
 * Gateway errors mean the proxy reached us but the backend is still starting.
 * A lost connection on the player's side (status 0) is reported instead, so the
 * player can retry once their own network is back.
 */
export function isServerStartingError(status: number) {
  return status === 502 || status === 503 || status === 504;
}
