import {
  pointerWithin,
  rectIntersection,
  type CollisionDetection,
} from "@dnd-kit/core";

/**
 * Drop on the target under the pointer or finger. Only when the pointer is not
 * over any target does it fall back to the target the dragged item overlaps
 * most, which is what the player expects when grabbing a card by its edge.
 */
export const dropUnderPointer: CollisionDetection = (args) => {
  const underPointer = pointerWithin(args);
  return underPointer.length > 0 ? underPointer : rectIntersection(args);
};
