import type { RegisterRetryReset } from "./hooks/useRetryReset";
import type {
  Challenge,
  ChallengeOf,
  ChallengeProgress,
  GameType,
  SessionProgress,
} from "../../types";

export type GameFeedbackMessage = {
  correct: boolean;
  text: string;
};

export type ChallengeRestart = {
  challengeStartedAtUtc?: string;
  timeLimitSeconds?: number;
  currentChallengePenaltyMilliseconds?: number;
  secondsRemaining?: number;
};

type SharedGameRuntimeProps = {
  sessionId: string;
  remaining: number;
  awaitingNext: boolean;
  timingOut: boolean;
  externalFeedback: GameFeedbackMessage | null;
  nextActionLabel: string;
  navigating: boolean;
  onClearExternalFeedback: () => void;
  onElapsedChange: (elapsedMilliseconds: number) => void;
  onProgressChange: (progress?: SessionProgress) => void;
  onChallengeComplete: () => void;
  onSessionComplete: () => void;
  onRestartChallenge: (restart: ChallengeRestart) => void;
  onPauseChallenge: (restart: ChallengeRestart) => void;
  onRetryChallenge: () => Promise<void>;
  /** Registers the reset the page runs after resuming from the pause panel. */
  onRegisterRetryReset: RegisterRetryReset;
  retryingChallenge: boolean;
  onUpdateProgress: (update: Partial<ChallengeProgress>) => void;
  onReplaceData: (data: Challenge) => void;
  onReloadChallenge: (feedback?: GameFeedbackMessage) => Promise<void>;
  onNextChallenge: () => Promise<void>;
};

export type GameRuntimeProps<TType extends GameType = GameType> =
  SharedGameRuntimeProps & {
    data: ChallengeOf<TType>;
  };
