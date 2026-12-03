import { useEffect, useState } from "react";

export type ServerStatus = "checking" | "waking" | "ready";

/** Show the "waking" message only when the server is noticeably slow. */
const SLOW_RESPONSE_MS = 2_500;
const RETRY_DELAY_MS = 4_000;
const ATTEMPT_TIMEOUT_MS = 30_000;
/** A free hosting instance can need about a minute to start; stop after that. */
const GIVE_UP_AFTER_MS = 150_000;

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

/**
 * Wakes a sleeping backend as soon as the page opens, so the player can read
 * the instructions and choose a nickname while the server starts.
 */
export function useServerWake(onReady?: () => void) {
  const [status, setStatus] = useState<ServerStatus>("checking");

  useEffect(() => {
    const controller = new AbortController();
    const startedAt = Date.now();
    const slowTimer = window.setTimeout(
      () => setStatus((current) => (current === "checking" ? "waking" : current)),
      SLOW_RESPONSE_MS,
    );

    async function poll() {
      while (!controller.signal.aborted) {
        if (await isServerReady(controller.signal)) {
          window.clearTimeout(slowTimer);
          if (!controller.signal.aborted) {
            setStatus("ready");
            onReady?.();
          }
          return;
        }

        if (controller.signal.aborted) return;
        setStatus("waking");
        if (Date.now() - startedAt > GIVE_UP_AFTER_MS) return;
        await new Promise((resolve) => window.setTimeout(resolve, RETRY_DELAY_MS));
      }
    }

    void poll();
    return () => {
      controller.abort();
      window.clearTimeout(slowTimer);
    };
    // onReady is intentionally read once; the wake-up runs a single time per page.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  return status;
}

/**
 * Gateway errors mean the proxy reached us but the backend is still starting.
 * A lost connection on the player's side (status 0) is reported instead, so the
 * player can retry once their own network is back.
 */
export function isServerStartingError(status: number) {
  return status === 502 || status === 503 || status === 504;
}
