import type { IProject } from "@/pages/console/console-models";
import { cn } from "@/lib/utils";
import { motion } from "framer-motion";
import { toPoints, type CityFloor, type CityTower } from "./city-layout";

const EASE: [number, number, number, number] = [0.22, 0.61, 0.36, 1];
/** A lit window: the one warm note in an otherwise blue city. */
export const LIT_WINDOW = "hsl(44 100% 80%)";

/** When a floor starts rising: back of the city first, then up each tower. */
export const floorDelay = (tower: CityTower, floorIndex: number) =>
  Math.min(tower.depth, 9) * 0.08 + floorIndex * 0.1;

type TowerShapeProps = {
  tower: CityTower;
  reducedMotion: boolean;
  /** Rise floor by floor and light the windows, as the city does on arrival. */
  entrance?: boolean;
  /** Lifted, as the active tower is. */
  lifted?: boolean;
  /** Fade every floor but this environment's. */
  pickedEnvironment?: string | null;
  /** The floor under the pointer, outlined. */
  hoveredFloorId?: string | null;
  /** Makes floors pointer targets: hover reports, click enters the environment. */
  onFloorEnter?: (floor: CityFloor) => void;
  onFloorClick?: (environment: IProject) => void;
  /**
   * The city's sunset light: a long shadow cast away from the low sun, a warm wash on the faces
   * that catch it and a cool violet one on the faces turned away. Off for the cards' buildings.
   */
  goldenHour?: boolean;
};

/** Golden-hour grading laid over each face: warm where the low sun lands, violet in shade. */
const GOLDEN_WASH = {
  top: "fill-[hsl(38_100%_68%/0.16)] dark:fill-[hsl(28_90%_55%/0.12)]",
  left: "fill-[hsl(26_100%_60%/0.2)] dark:fill-[hsl(22_90%_50%/0.16)]",
  right: "fill-[hsl(268_55%_32%/0.17)] dark:fill-[hsl(268_50%_18%/0.3)]",
};

/**
 * One building, drawn the same wherever it appears — in the console's city and, small, on its
 * project's card: a plinth, a floor per environment (dev at the base, prod at the top) with a
 * lit window per domain, a roof ledge, a beacon for production and a flag for a shared project.
 */
export function TowerShape({
  tower,
  reducedMotion,
  entrance = false,
  lifted = false,
  pickedEnvironment = null,
  hoveredFloorId = null,
  onFloorEnter,
  onFloorClick,
  goldenHour = false,
}: TowerShapeProps) {
  const animateIn = entrance && !reducedMotion;
  const litAt = floorDelay(tower, tower.floors.length) + 0.15;

  return (
    <>
      {goldenHour ? (
        <polygon
          points={toPoints(tower.longShadow)}
          className="fill-[hsl(262_45%_28%/0.16)] dark:fill-black/35"
        />
      ) : (
        <polygon points={toPoints(tower.shadow)} className="fill-black/[0.07] dark:fill-black/30" />
      )}
      <motion.g
        animate={{ y: lifted && !reducedMotion ? -7 : 0 }}
        transition={{ duration: 0.25, ease: EASE }}
      >
        <g className="stroke-[hsl(218_78%_32%/0.16)]" strokeWidth={0.75} strokeLinejoin="round">
          <polygon points={toPoints(tower.plinth.left)} className="fill-border" />
          <polygon points={toPoints(tower.plinth.right)} className="fill-border-default" />
          <polygon points={toPoints(tower.plinth.top)} className="fill-card" />

          {tower.floors.map((floor, floorIndex) => {
            const dimmed =
              pickedEnvironment !== null && floor.environment.environment !== pickedEnvironment;
            const hovered = hoveredFloorId === floor.environment.itemId;
            const enterable = Boolean(onFloorClick) && !floor.disabled;
            return (
              <motion.g
                key={floor.environment.itemId}
                data-floor={floor.environment.environment}
                className={cn(enterable && "cursor-pointer")}
                initial={animateIn ? { opacity: 0, y: 20 } : false}
                animate={{ opacity: dimmed ? 0.22 : 1, y: 0 }}
                transition={{
                  y: {
                    duration: 0.5,
                    ease: EASE,
                    delay: animateIn ? floorDelay(tower, floorIndex) : 0,
                  },
                  opacity: { duration: 0.3, delay: animateIn ? floorDelay(tower, floorIndex) : 0 },
                }}
                onPointerEnter={onFloorEnter ? () => onFloorEnter(floor) : undefined}
                onClick={
                  enterable
                    ? (event) => {
                        event.stopPropagation();
                        onFloorClick?.(floor.environment);
                      }
                    : undefined
                }
              >
                <polygon points={toPoints(floor.left)} fill={floor.fill.left} />
                <polygon points={toPoints(floor.right)} fill={floor.fill.right} />
                <polygon points={toPoints(floor.top)} fill={floor.fill.top} />
                {goldenHour && (
                  <g stroke="none" className="pointer-events-none">
                    <polygon points={toPoints(floor.top)} className={GOLDEN_WASH.top} />
                    <polygon points={toPoints(floor.left)} className={GOLDEN_WASH.left} />
                    <polygon points={toPoints(floor.right)} className={GOLDEN_WASH.right} />
                  </g>
                )}
                <g stroke="none">
                  {floor.windows.map((window, windowIndex) => (
                    <motion.polygon
                      key={windowIndex}
                      points={toPoints(window.points)}
                      initial={animateIn && window.lit ? { fill: floor.fill.unlit } : false}
                      animate={{ fill: window.lit ? LIT_WINDOW : floor.fill.unlit }}
                      transition={{
                        duration: 0.2,
                        delay: animateIn ? litAt + windowIndex * 0.05 : 0,
                      }}
                    />
                  ))}
                </g>
                {/* The floor under the pointer: a pale wash and a primary outline round its faces. */}
                {hovered && (
                  <g
                    className="pointer-events-none fill-white/20 stroke-primary"
                    strokeWidth={1.25}
                  >
                    <polygon points={toPoints(floor.left)} />
                    <polygon points={toPoints(floor.right)} />
                    <polygon points={toPoints(floor.top)} />
                  </g>
                )}
              </motion.g>
            );
          })}

          <motion.g
            initial={animateIn ? { opacity: 0 } : false}
            animate={{ opacity: 1 }}
            transition={{ delay: animateIn ? floorDelay(tower, tower.floors.length) : 0 }}
          >
            <polygon points={toPoints(tower.roof.left)} className="fill-border-default" />
            <polygon points={toPoints(tower.roof.right)} className="fill-border-medium-emphasis" />
            <polygon points={toPoints(tower.roof.top)} className="fill-card" />
            {goldenHour && (
              <g stroke="none" className="pointer-events-none">
                <polygon points={toPoints(tower.roof.top)} className={GOLDEN_WASH.top} />
                <polygon points={toPoints(tower.roof.left)} className={GOLDEN_WASH.left} />
                <polygon points={toPoints(tower.roof.right)} className={GOLDEN_WASH.right} />
              </g>
            )}
          </motion.g>
        </g>

        <motion.g
          aria-hidden="true"
          initial={animateIn ? { opacity: 0 } : false}
          animate={{ opacity: 1 }}
          transition={{ delay: animateIn ? litAt + 0.2 : 0 }}
        >
          {tower.hasProduction && (
            <>
              <line
                x1={tower.roofCentre[0]}
                y1={tower.roofCentre[1]}
                x2={tower.roofCentre[0]}
                y2={tower.roofCentre[1] - 12}
                className="stroke-medium-emphasis"
                strokeWidth={1.25}
                strokeLinecap="round"
              />
              <circle
                cx={tower.roofCentre[0]}
                cy={tower.roofCentre[1] - 13}
                r={2.6}
                className="motion-breathe fill-primary"
              />
            </>
          )}
          {tower.isShared && (
            <>
              <line
                x1={tower.roofCorner[0]}
                y1={tower.roofCorner[1]}
                x2={tower.roofCorner[0]}
                y2={tower.roofCorner[1] - 14}
                className="stroke-medium-emphasis"
                strokeWidth={1.25}
                strokeLinecap="round"
              />
              <path
                d={`M${tower.roofCorner[0]} ${tower.roofCorner[1] - 14}l9 2.5-9 2.5Z`}
                className="fill-medium-emphasis"
              />
            </>
          )}
        </motion.g>
      </motion.g>
    </>
  );
}
