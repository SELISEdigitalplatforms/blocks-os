import { useId, type CSSProperties } from "react";
import { environmentOptions } from "@/constants/environment-options";
import { cn } from "@/lib/utils";

/**
 * Drawn in the console resource illustrations' flat "2.5D" style
 * (`assets/images/console/resource-*.svg`): hue 218 blues lit from the top-left, a darker
 * thickness band along the bottom edge, a soft ground shadow and a sparkle accent.
 */
const HUE = "218 78%";
/** The folder's own body: the same hue, calmer than the pages so the environments lead. */
const BACK_HUE = "218 52%";
const FRONT_HUE = "214 72%";

/**
 * Page lightness per environment: the light-to-deep ramp the app's environment cards use
 * (`app/constants/environment-options.ts` → `environmentBackgrounds`), on this icon's hue.
 */
const ENVIRONMENT_LIGHTNESS: Record<string, number> = {
  dev: 90,
  test: 86,
  stg: 76,
  iat: 66,
  uat: 58,
  "prod-shadow": 44,
  "pre-prod": 36,
  prod: 28,
};
const FALLBACK_LIGHTNESS = 86;

/**
 * An environment's shade on the folder's ramp, light (dev) to deep (prod), so anything that
 * marks an environment — the console's environment tags, for one — matches its page here.
 */
export const getEnvironmentShade = (environment: string) =>
  `hsl(${HUE} ${ENVIRONMENT_LIGHTNESS[environment] ?? FALLBACK_LIGHTNESS}%)`;

/**
 * An environment's dot, in the same light-to-deep shade as its page in the project's folder
 * icon, so every marker of an environment reads as one key. The inset ring keeps the lightest
 * shades (dev, test) visible on a white surface.
 */
export const EnvironmentDot = ({
  environment,
  className,
}: {
  environment: string;
  className?: string;
}) => (
  <span
    aria-hidden="true"
    className={cn(
      "h-1.5 w-1.5 shrink-0 rounded-full shadow-[inset_0_0_0_1px_hsl(218_78%_32%/0.25)]",
      className,
    )}
    style={{ backgroundColor: getEnvironmentShade(environment) }}
  />
);

const shadeLightness = (environment: string) => {
  const match = /(\d+(?:\.\d+)?)%\)$/.exec(getEnvironmentShade(environment));
  return match ? Number(match[1]) : 86;
};

/**
 * An environment's colours wherever it is drawn as a floor — the city's faces, the 2D plan's
 * rows and the cards' strip: its folder shade on top, the same hue stepped darker for the
 * sides, a pane colour for unlit windows, and a text colour that reads on the shade.
 */
export const environmentFill = (environment: string, disabled = false) => {
  if (disabled) {
    return {
      top: "hsl(218 12% 84%)",
      left: "hsl(218 10% 72%)",
      right: "hsl(218 10% 62%)",
      unlit: "hsl(218 10% 40% / 0.18)",
      text: "hsl(218 14% 36%)",
    };
  }
  const lightness = shadeLightness(environment);
  return {
    top: `hsl(218 78% ${lightness}%)`,
    // Deep prod stays navy on every face, never black.
    left: `hsl(218 70% ${Math.max(lightness - 9, 22)}%)`,
    right: `hsl(218 64% ${Math.max(lightness - 16, 17)}%)`,
    // A dark pane on a light floor, a faint pale one on a deep floor.
    unlit: lightness >= 70 ? "hsl(218 60% 36% / 0.22)" : "rgb(255 255 255 / 0.14)",
    text: lightness >= 62 ? "hsl(218 64% 18%)" : "#fff",
  };
};

/**
 * A small rounded square in an environment's shade — the compact stand-in for an environment
 * tag in lists and previews, the same shape as the tags themselves.
 */
export const EnvironmentSwatch = ({
  environment,
  disabled = false,
  className,
}: {
  environment: string;
  disabled?: boolean;
  className?: string;
}) => (
  <span
    aria-hidden="true"
    className={cn(
      "shrink-0 rounded-[3px] shadow-[inset_0_0_0_1px_hsl(218_60%_25%/0.18)]",
      className,
    )}
    style={{ backgroundColor: environmentFill(environment, disabled).top }}
  />
);

/** Ranks an environment dev → prod; unknown environments sort last. */
export const getEnvironmentRank = (environment: string) =>
  environmentOptions.find((option) => option.value === environment)?.index ?? Infinity;

/** More pages than this stop reading as separate pages at icon size. */
const MAX_SHEETS = 4;

const SIZES = {
  sm: "h-9 w-10",
  md: "h-11 w-12",
  lg: "h-[88px] w-24",
} as const;

const EASE = "transition-transform duration-500 ease-[cubic-bezier(0.16,1,0.3,1)]";
// At rest the pages already fan a little, so every environment's shade shows above the front
// panel. With the nearest `group` ancestor (the card or row) hovered or focused they lift and
// fan out fully. `motion-safe` keeps them at rest under reduced motion.
const SHEET_MOTION =
  "[transform-box:fill-box] origin-bottom [transform:translate(calc(var(--x)*0.55),0)_rotate(calc(var(--r)*0.5))] motion-safe:group-hover:[transform:translate(var(--x),var(--y))_rotate(var(--r))] motion-safe:group-focus-within:[transform:translate(var(--x),var(--y))_rotate(var(--r))]";
const FRONT_MOTION =
  "motion-safe:group-hover:[transform:translateY(2px)] motion-safe:group-focus-within:[transform:translateY(2px)]";

type SheetStyle = CSSProperties & Record<"--x" | "--y" | "--r", string>;

/** Orders environments dev → prod and, past `MAX_SHEETS`, keeps an even spread of them. */
const pickSheets = (environments: string[]) => {
  const sorted = [...environments].sort((a, b) => getEnvironmentRank(a) - getEnvironmentRank(b));
  if (sorted.length <= MAX_SHEETS) return sorted;
  return Array.from(
    { length: MAX_SHEETS },
    (_, i) => sorted[Math.round((i * (sorted.length - 1)) / (MAX_SHEETS - 1))],
  );
};

type Folder3DProps = {
  /** Environment values (`dev`, `prod`, …) inside the folder; one page each, dev → prod. */
  environments?: string[];
  /** An empty folder with a plus, for "create" affordances. */
  adding?: boolean;
  size?: keyof typeof SIZES;
  className?: string;
};

/**
 * A project's folder. Each page inside is one of its environments, shaded light (dev) to deep
 * (prod), so an empty project is visibly an empty folder. When its card is hovered or focused,
 * the pages lift and fan out and the front drops a little.
 *
 * Decorative (`aria-hidden`): the card around it already names the project and lists its
 * environments. Must sit inside a `group` element, which is what opens it.
 */
export function Folder3D({
  environments = [],
  adding = false,
  size = "md",
  className,
}: Folder3DProps) {
  // SVG ids are document-global, so each instance needs its own.
  const id = `folder-${useId().replace(/[^a-zA-Z0-9-]/g, "")}`;
  const sheets = adding ? [] : pickSheets(environments);
  const mid = (sheets.length - 1) / 2;

  const sheetStyle = (index: number): SheetStyle => {
    const spread = sheets.length > 1 ? (index - mid) / mid : 0;
    return {
      "--x": `${spread * 12}px`,
      "--r": `${spread * 12}deg`,
      "--y": `${-9 + Math.abs(spread) * 2}px`,
      transitionDelay: `${index * 40}ms`,
    };
  };

  return (
    <svg
      viewBox="0 0 96 88"
      fill="none"
      aria-hidden="true"
      className={cn("shrink-0 overflow-visible", SIZES[size], className)}
    >
      <defs>
        <linearGradient
          id={`${id}-back`}
          x1="48"
          y1="17"
          x2="48"
          y2="76"
          gradientUnits="userSpaceOnUse"
        >
          <stop stopColor={`hsl(${BACK_HUE} 56%)`} />
          <stop offset="1" stopColor={`hsl(${BACK_HUE} 46%)`} />
        </linearGradient>
        <linearGradient
          id={`${id}-front`}
          x1="48"
          y1="43"
          x2="48"
          y2="77"
          gradientUnits="userSpaceOnUse"
        >
          <stop stopColor={`hsl(${FRONT_HUE} 74%)`} />
          <stop offset="1" stopColor={`hsl(${FRONT_HUE} 62%)`} />
        </linearGradient>
      </defs>

      {/* A soft contact shadow; the folder itself carries no drop shadow at icon size. */}
      <ellipse cx="48" cy="81" rx="30" ry="3" fill={`hsl(${BACK_HUE} 30%)`} fillOpacity="0.08" />

      {/* Back panel with its tab. */}
      <path
        d="M12 22a5 5 0 0 1 5-5h15.5a5 5 0 0 1 4 2l3 4H79a5 5 0 0 1 5 5v42H12Z"
        fill={`url(#${id}-back)`}
      />

      {sheets.map((environment, index) => {
        const lightness = ENVIRONMENT_LIGHTNESS[environment] ?? FALLBACK_LIGHTNESS;
        const rule = lightness >= 70 ? `hsl(${HUE} 66%)` : "rgb(255 255 255 / 0.6)";
        return (
          <g
            key={environment}
            data-environment={environment}
            style={sheetStyle(index)}
            className={cn(EASE, SHEET_MOTION)}
          >
            <rect
              x="33"
              y="26"
              width="30"
              height="36"
              rx="3"
              fill={`hsl(${HUE} ${lightness}%)`}
              stroke={`hsl(${HUE} 30% / 0.18)`}
              strokeWidth="1"
            />
            <path
              d="M38.5 32.5h19M38.5 37.5h12"
              stroke={rule}
              strokeWidth="2.25"
              strokeLinecap="round"
            />
          </g>
        );
      })}

      {adding && (
        <g style={sheetStyle(0)} className={cn(EASE, SHEET_MOTION)}>
          <rect
            x="33"
            y="26"
            width="30"
            height="36"
            rx="3"
            fill="#fff"
            stroke={`hsl(${HUE} 58%)`}
            strokeWidth="1.5"
            strokeDasharray="3 2.5"
          />
        </g>
      )}

      {/* Front panel, lighter than the back so the pocket reads, with a lit top edge. */}
      <g className={cn(EASE, FRONT_MOTION)}>
        <path
          d="M10 48a5 5 0 0 1 5-5h66a5 5 0 0 1 5 5v23a6 6 0 0 1-6 6H16a6 6 0 0 1-6-6Z"
          fill={`url(#${id}-front)`}
        />
        <path
          d="M15 43.9h66"
          stroke="#fff"
          strokeOpacity="0.6"
          strokeWidth="1.5"
          strokeLinecap="round"
        />
        {adding && (
          <path d="M48 52v16M40 60h16" stroke="#fff" strokeWidth="3.5" strokeLinecap="round" />
        )}
      </g>
    </svg>
  );
}
