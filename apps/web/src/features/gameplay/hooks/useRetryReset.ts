import { useEffect, useRef } from "react";

export type RegisterRetryReset = (reset: (() => void) | null) => void;

/**
 * Lets the page reset a game's local state (selection, feedback) after the
 * player resumes a paused challenge from the pause panel, which sits outside
 * the game component.
 */
export function useRetryReset(register: RegisterRetryReset, reset: () => void) {
  const resetRef = useRef(reset);
  useEffect(() => {
    resetRef.current = reset;
  });
  useEffect(() => {
    register(() => resetRef.current());
    return () => register(null);
  }, [register]);
}
