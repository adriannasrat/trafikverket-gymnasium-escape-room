import { DragOverlay } from "@dnd-kit/core";
import type { ReactNode } from "react";
import { createPortal } from "react-dom";

/**
 * Draws the dragged item in a fixed layer on top of the page instead of moving
 * the original element inside its board. A card dragged past the edge of the
 * screen therefore never makes its board or the page wider.
 */
export function BodyDragOverlay({ children }: { children: ReactNode }) {
  return createPortal(
    <DragOverlay dropAnimation={null} zIndex={200}>
      {children}
    </DragOverlay>,
    document.body,
  );
}

