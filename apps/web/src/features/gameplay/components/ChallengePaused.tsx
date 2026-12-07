import { Heart, PauseCircle, RotateCcw } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { barlow, cx, formError, primaryButton } from "../../../uiStyles";

type ChallengePausedProps = {
  livesRemaining: number;
  retrying: boolean;
  onRetry: () => Promise<void>;
};

/**
 * Shown instead of the challenge after a wrong answer. The clock is paused,
 * so the question stays hidden until the player starts the next attempt.
 */
export function ChallengePaused({ livesRemaining, retrying, onRetry }: ChallengePausedProps) {
  const [error, setError] = useState("");
  const retryButton = useRef<HTMLButtonElement>(null);

  // The answer button the player used is now hidden; keep keyboard focus here.
  useEffect(() => {
    retryButton.current?.focus();
  }, []);

  async function retry() {
    setError("");
    try {
      await onRetry();
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : "Uppdraget kunde inte startas om.");
    }
  }

  return (
    <section
      className="mx-auto mt-[clamp(24px,6vh,64px)] w-[min(560px,100%)] border border-[#e3e3e3] border-t-[3px] border-t-[#c7352d] bg-white px-[clamp(22px,4vw,40px)] py-[clamp(26px,4vw,40px)] text-center shadow-[0_18px_45px_rgba(40,40,40,0.07)]"
      aria-labelledby="challenge-paused-title"
    >
      <PauseCircle className="mx-auto text-[#c7352d]" size={34} strokeWidth={1.7} aria-hidden="true" />
      <h2
        className={`${barlow} mt-3 mb-0 text-[30px] leading-none font-bold text-[#202020] uppercase`}
        id="challenge-paused-title"
      >
        Fel svar
      </h2>
      <p className="mx-auto mt-3 mb-0 max-w-[400px] text-[14px] leading-[1.6] text-[#565656]">
        Klockan är pausad och uppdraget är dolt under tiden. Tryck på
        Försök igen när du är redo, då visas uppdraget och tiden fortsätter.
      </p>
      <p
        className="mt-4 mb-0 inline-flex items-center gap-[7px] text-[13px] font-bold text-[#9f302b]"
        role="status"
      >
        <Heart size={16} fill="currentColor" aria-hidden="true" />
        {livesRemaining === 1 ? "1 liv kvar" : `${livesRemaining} liv kvar`}
      </p>
      <div className="mt-6">
        <button
          ref={retryButton}
          className={cx(primaryButton, "mx-auto min-w-[200px] max-[420px]:w-full")}
          type="button"
          disabled={retrying}
          onClick={() => void retry()}
        >
          <RotateCcw size={17} aria-hidden="true" />
          {retrying ? "Startar om…" : "Försök igen"}
        </button>
      </div>
      {error && (
        <p className={`${formError} mt-3`} role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
