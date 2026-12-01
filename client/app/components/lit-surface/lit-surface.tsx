import type { PointerEvent, ReactNode } from "react";
import { motion, useMotionValue, useReducedMotion, useSpring, useTransform } from "framer-motion";
import { cn } from "@/lib/utils";

/** Degrees a corner tips toward the pointer. Kept low: these are working cards, not a showcase. */
const MAX_TILT = 6;
const TILT_SPRING = { stiffness: 400, damping: 35, mass: 0.8 };
const STAGGER = 0.06;

type LitSurfaceProps = {
  children: ReactNode;
  /** Position in its grid; staggers the entrance. Omit to skip the entrance. */
  index?: number;
  className?: string;
};

/**
 * Wraps a card in pointer-following motion: a 3D tilt toward the cursor and a staggered
 * entrance. Nothing is drawn over the card (no texture, sheen or gloss), so glass cards stay
 * clear. The card's own clicks and focus are untouched; only mouse pointers tilt (touch would
 * fight scrolling), and under reduced motion the card is static. The child should be `h-full`.
 */
export function LitSurface({ children, index, className }: LitSurfaceProps) {
  const reducedMotion = useReducedMotion();
  // Pointer position over the card, 0–1 on each axis; 0.5 is centred / at rest.
  const pointerX = useMotionValue(0.5);
  const pointerY = useMotionValue(0.5);
  const rotateY = useSpring(useTransform(pointerX, [0, 1], [-MAX_TILT, MAX_TILT]), TILT_SPRING);
  const rotateX = useSpring(useTransform(pointerY, [0, 1], [MAX_TILT, -MAX_TILT]), TILT_SPRING);

  const track = (event: PointerEvent<HTMLDivElement>) => {
    if (reducedMotion || event.pointerType !== "mouse") return;
    const rect = event.currentTarget.getBoundingClientRect();
    pointerX.set((event.clientX - rect.left) / rect.width);
    pointerY.set((event.clientY - rect.top) / rect.height);
  };
  const rest = () => {
    pointerX.set(0.5);
    pointerY.set(0.5);
  };

  const entrance = index !== undefined && !reducedMotion;

  return (
    <motion.div
      className={cn("h-full", className)}
      initial={entrance ? { opacity: 0, y: 24, rotateX: -10, scale: 0.97 } : false}
      animate={{ opacity: 1, y: 0, rotateX: 0, scale: 1 }}
      transition={{
        type: "spring",
        stiffness: 100,
        damping: 14,
        mass: 0.7,
        delay: (index ?? 0) * STAGGER,
      }}
      style={{ transformPerspective: 1200 }}
    >
      <motion.div
        className="group/lit relative h-full"
        style={reducedMotion ? undefined : { rotateX, rotateY, transformPerspective: 1200 }}
        onPointerMove={track}
        onPointerLeave={rest}
      >
        {children}
      </motion.div>
    </motion.div>
  );
}
