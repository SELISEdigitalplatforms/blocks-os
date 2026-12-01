import { consoleText } from "@/pages/console/console-text";
import { cn } from "@/lib/utils";
import type { IProject } from "@/pages/console/console-models";
import { getEnvironmentLabel } from "../project-list-utils";
import { WINDOWS_PER_FACE, type CityFloor, type CityTower } from "./city-layout";
import { useId, useRef } from "react";
import { SCENE, type CityMood } from "./city-mood";
import { ProjectOverviewAction } from "./project-overview-action";
import { RoadScrollbar } from "./road-scrollbar";
import { LIT_WINDOW } from "./tower-shape";

const plural = (count: number, one: string, many = `${one}s`) =>
  `${count} ${count === 1 ? one : many}`;

const floorLabel = (tower: CityTower, floor: CityFloor) => {
  const label = getEnvironmentLabel(floor.environment.environment);
  if (floor.disabled) return `${label} in ${tower.name}, disabled`;
  return `Open ${label} in ${tower.name}, ${plural(floor.domains, "domain")}`;
};

/** A flat tree for the street, between buildings. */
const StreetTree = ({ tall, mood }: { tall: boolean; mood: CityMood }) => (
  <span aria-hidden="true" className="flex w-8 shrink-0 flex-col items-center self-end">
    <span className={cn("rounded-full", SCENE[mood].treeCss, tall ? "h-8 w-8" : "h-6 w-6")} />
    <span className="h-3 w-1 rounded-b-sm bg-[hsl(28_30%_40%)]" />
  </span>
);

type CityPlanProps = {
  towers: CityTower[];
  activeProjectId: string | null;
  onActiveProjectChange: (tenantGroupId: string | null) => void;
  pickedEnvironment: string | null;
  onFloorHover: (tower: CityTower, floor: CityFloor | null) => void;
  onOpenEnvironment: (environment: IProject) => void;
  mood: CityMood;
};

/**
 * The city in 2D: a street elevation under the same sunset sky — every building face-on on
 * one ground line, floors stacked development at the street to production at the top, in the
 * same shades with the same lit windows, a roof ledge, the production beacon and the shared
 * flag; flat trees between, names beneath the kerb.
 *
 * Built for clicking: every floor is a large, labelled button, so it also works from the
 * keyboard. Scrolls sideways when the street is longer than the view.
 */
export function CityPlan({
  towers,
  activeProjectId,
  onActiveProjectChange,
  pickedEnvironment,
  onFloorHover,
  onOpenEnvironment,
  mood,
}: CityPlanProps) {
  const scene = SCENE[mood];
  const sorted = [...towers].sort((a, b) => a.name.localeCompare(b.name));
  const scrollerRef = useRef<HTMLDivElement>(null);
  const scrollerId = `street-${useId().replace(/[^a-zA-Z0-9-]/g, "")}`;

  return (
    <div className="relative h-[clamp(260px,34vw,440px)]">
      {/* The sun, as in the 3D view: low at golden hour, high at midday. */}
      <span
        aria-hidden="true"
        className={cn(
          "pointer-events-none absolute left-[12%] h-10 w-10 rounded-full",
          mood === "day" ? "top-[8%]" : "top-[18%]",
          scene.sunCss,
        )}
      />

      <div className="absolute inset-0 flex flex-col">
        {/* Buildings, kerb and names scroll as one street; the native scrollbar gives way to the
            road with the car below. */}
        <div
          ref={scrollerRef}
          id={scrollerId}
          className="min-h-0 flex-1 overflow-x-auto overflow-y-hidden [scrollbar-width:none] [&::-webkit-scrollbar]:hidden"
        >
          <div className="flex h-full w-max min-w-full flex-col">
            <ul
              aria-label={consoleText("PROJECTS_AND_THEIR_ENVIRONMENTS")}
              className="flex min-h-0 flex-1 items-end justify-center gap-3 px-6 pt-6"
            >
              {sorted.map((tower, index) => {
                const id = tower.group.tenantGroupId;
                const isActive = activeProjectId === id;
                return (
                  <li key={id} className="flex shrink-0 items-end gap-3">
                    {index > 0 && <StreetTree tall={index % 2 === 0} mood={mood} />}
                    <ProjectOverviewAction group={tower.group}>
                      {(openProject) => (
                        <div
                          data-plot={id}
                          // The building — roof, frame, plinth — opens the project; its floors enter
                          // their environments.
                          onClick={openProject}
                          onPointerEnter={() => onActiveProjectChange(id)}
                          onPointerLeave={() => {
                            onActiveProjectChange(null);
                            onFloorHover(tower, null);
                          }}
                          className={cn(
                            "flex w-[136px] flex-col items-stretch transition-[opacity,transform] duration-200",
                            openProject && "cursor-pointer",
                            isActive && "-translate-y-1",
                            activeProjectId !== null && !isActive && "opacity-55",
                          )}
                        >
                          {/* Rooftop: beacon for production, flag for a shared project. */}
                          <div
                            aria-hidden="true"
                            className="flex h-4 items-end justify-center gap-6"
                          >
                            {tower.isShared && (
                              <span className="relative h-4 w-px bg-medium-emphasis">
                                <span className="absolute left-px top-0 h-0 w-0 border-y-[3px] border-l-[7px] border-y-transparent border-l-medium-emphasis" />
                              </span>
                            )}
                            {tower.hasProduction && (
                              <span className="flex h-4 flex-col items-center">
                                <span className="motion-breathe h-1.5 w-1.5 rounded-full bg-primary" />
                                <span className="w-px flex-1 bg-medium-emphasis" />
                              </span>
                            )}
                          </div>
                          {/* Roof ledge, a little wider than the floors. */}
                          <span
                            aria-hidden="true"
                            className={cn("-mx-1 h-2 rounded-t-[3px]", scene.roofLedge)}
                          />

                          <div
                            className={cn(
                              "flex flex-col-reverse gap-[2px] p-[2px]",
                              scene.facadeFrame,
                            )}
                          >
                            {tower.floors.map((floor) => {
                              const dimmed =
                                pickedEnvironment !== null &&
                                floor.environment.environment !== pickedEnvironment;
                              const lit = Math.min(floor.domains, WINDOWS_PER_FACE * 2);
                              return (
                                <button
                                  key={floor.environment.itemId}
                                  type="button"
                                  data-floor={floor.environment.environment}
                                  aria-label={floorLabel(tower, floor)}
                                  aria-disabled={floor.disabled || undefined}
                                  onPointerEnter={() => onFloorHover(tower, floor)}
                                  onFocus={() => {
                                    onActiveProjectChange(id);
                                    onFloorHover(tower, floor);
                                  }}
                                  onClick={(event) => {
                                    // The floor enters its environment; it must not also open the project.
                                    event.stopPropagation();
                                    if (!floor.disabled) onOpenEnvironment(floor.environment);
                                  }}
                                  style={{
                                    backgroundColor: floor.fill.top,
                                    color: floor.fill.text,
                                  }}
                                  className={cn(
                                    "group/floor flex h-9 w-full flex-col justify-center gap-1.5 px-2 text-left transition-[filter,opacity,box-shadow] duration-150 focus-visible:z-10 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
                                    floor.disabled
                                      ? "cursor-not-allowed"
                                      : "hover:shadow-[inset_0_0_0_2px_hsl(var(--primary))] hover:brightness-105",
                                    dimmed && "opacity-30",
                                  )}
                                >
                                  <span className="truncate text-[10px] font-semibold leading-none">
                                    {getEnvironmentLabel(floor.environment.environment)}
                                    {floor.disabled && (
                                      <span className="font-normal">
                                        {" "}
                                        {consoleText("DISABLED")}
                                      </span>
                                    )}
                                  </span>
                                  {/* A row of windows across the facade: one lit per domain. */}
                                  <span aria-hidden="true" className="flex w-full gap-[3px]">
                                    {Array.from({ length: WINDOWS_PER_FACE * 2 }, (_, window) => (
                                      <span
                                        key={window}
                                        className="h-2 flex-1 rounded-[1.5px] shadow-[inset_0_0_0_0.5px_hsl(218_60%_25%/0.3)]"
                                        style={{
                                          backgroundColor:
                                            window < lit ? LIT_WINDOW : floor.fill.unlit,
                                        }}
                                      />
                                    ))}
                                  </span>
                                </button>
                              );
                            })}
                          </div>
                          {/* Plinth on the kerb. */}
                          <span aria-hidden="true" className={cn("-mx-1 h-1.5", scene.plinth)} />
                        </div>
                      )}
                    </ProjectOverviewAction>
                  </li>
                );
              })}
            </ul>

            {/* The street: a golden lawn kerb, then the names along the pavement. */}
            <div aria-hidden="true" className={cn("h-2 shrink-0", scene.kerb)} />
            <div className={cn("flex shrink-0 justify-center gap-3 px-6 py-2", scene.walk)}>
              {sorted.map((tower, index) => (
                <span key={tower.group.tenantGroupId} className="flex shrink-0 items-center gap-3">
                  {index > 0 && <span className="w-8 shrink-0" aria-hidden="true" />}
                  {/* The name is the keyboard way to the project's overview. */}
                  <ProjectOverviewAction group={tower.group}>
                    {(openProject) => (
                      <button
                        type="button"
                        onClick={openProject}
                        disabled={!openProject}
                        aria-label={consoleText("OPEN_PROJECT", { name: tower.name })}
                        title={tower.name}
                        className={cn(
                          "w-[136px] truncate rounded-[4px] text-center text-[11px] font-semibold transition-colors duration-150 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring enabled:hover:text-primary disabled:cursor-default",
                          activeProjectId === tower.group.tenantGroupId
                            ? "text-high-emphasis"
                            : "text-muted-foreground",
                        )}
                      >
                        {tower.name}
                      </button>
                    )}
                  </ProjectOverviewAction>
                </span>
              ))}
            </div>
          </div>
        </div>
        <RoadScrollbar scrollerRef={scrollerRef} controls={scrollerId} />
      </div>
    </div>
  );
}
