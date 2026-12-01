import { consoleText } from "@/pages/console/console-text";
import { Suspense, useEffect, useMemo, useRef, useState } from "react";
import { useReducedMotion } from "framer-motion";
import { useLocation, useNavigate } from "react-router";
import { ArrowUpRight, ChevronLeft, ChevronRight, FolderOpen, Layers } from "lucide-react";
import {
  Command,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "./command";
import { Dialog, DialogClose, DialogContent, DialogTitle } from "./dialog";
import { environmentOptions } from "@/constants/environment-options";
import { cn } from "@/lib/utils";
import type { IProject, IProjectGroup } from "@/pages/console/console-models";
import { useCommandFrecency } from "./use-command-frecency";
import { layerHomePath, type CommandScope } from "./layer-home";
import { formatShortcut, matchesShortcut } from "./shortcuts";
import { scoreCommand } from "./rank";
import {
  LAYER_LABELS,
  type CommandIcon,
  type CommandLayer,
  type ShortcutChord,
  type PickerTarget,
  type ResolvedCommand,
} from "./types";
import {
  KBD_CLASS,
  PickerEmpty,
  PickerLoading,
  ROW_ARROW_CLASS,
  ROW_CLASS,
  ROW_ICON_CLASS,
} from "./flow-shell";
import { PaletteBackdrop } from "./palette-backdrop";
import { PaletteStyles } from "./palette-styles";
import { SelectionHighlight } from "./selection-highlight";
import { TypewriterPlaceholder } from "./typewriter-placeholder";
import { DEFAULT_TYPEWRITER_HINTS } from "./typewriter-hints";
import { paletteText } from "./palette-text";

/**
 * One sidebar destination the palette mirrors as a "View …" row. Typed structurally, so a host
 * app passes its own sidebar config straight in.
 */
export type PaletteNavItem = {
  id: string;
  name: string;
  path: string;
  desc?: string;
  icon?: CommandIcon;
  /** The name to use in the palette when the sidebar's name only reads right under its section. */
  paletteName?: string;
};

/** A labelled run of sidebar destinations. */
export type PaletteNavSection = {
  id: string;
  label?: string;
  items: PaletteNavItem[];
};

/**
 * A row the host adds that is neither a registry command nor a page: it runs a function of the
 * host's (e.g. toggling a console feature). An optional chord is bound globally while the
 * palette is mounted, like a registry command's shortcut.
 */
export type PaletteAction = {
  id: string;
  group: string;
  name: string;
  desc?: string;
  icon?: CommandIcon;
  keywords?: string[];
  shortcut?: ShortcutChord;
  run: (context: { layer: CommandLayer; navigate: (path: string) => void }) => void;
};

export type CommandPaletteProps = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** Which of the three shells the user is standing in (`useCommandLayer`). */
  layer: CommandLayer;
  /**
   * The host's registry resolved against `layer`: the commands that belong here, the ones from
   * other layers a search may suggest the trip to, and the scope they were resolved in.
   */
  commands: { all: ResolvedCommand[]; elsewhere: ResolvedCommand[]; scope: CommandScope };
  /** The current layer's sidebar destinations. Empty on the console, which has no sidebar. */
  sections?: PaletteNavSection[];
  /** Every project group, for the project and environment rows. Fetch it only while open. */
  projectGroups?: IProjectGroup[];
  /** The current project group's environments, for the environment-switch rows. */
  currentGroupEnvironments?: IProjectGroup[];
  selectedTenantGroup?: string | null;
  selectedProject?: IProject | null;
  /** Enters an environment, for the environment rows. */
  onEnterEnvironment: (environment: IProject) => unknown;
  /** Host rows that run a function rather than navigate, e.g. a feature toggle. */
  actions?: PaletteAction[];
  typewriterHints?: Record<CommandLayer, string[]>;
};

/** Where the palette currently is. Strictly linear, so a single value beats a stack. */
type View =
  | { kind: "root" }
  | { kind: "filter-environment" }
  | { kind: "pick"; command: ResolvedCommand }
  | { kind: "form"; command: ResolvedCommand }
  | { kind: "confirm"; command: ResolvedCommand; target: PickerTarget };

/** How many frecency-ranked commands the Recent group shows. */
const RECENT_LIMIT = 5;

/**
 * Groups about where you are and where you can go, held above the entity groups whatever
 * order their rows first appear in — Environments would otherwise sink to the bottom of the
 * dashboard, which has no Environments page to anchor it.
 */
const LEADING_GROUPS = ["Projects", "Switch Project", "Filter", "Go to", "Environments"];
const leadingRank = (heading: string) => {
  const index = LEADING_GROUPS.indexOf(heading);
  return index === -1 ? LEADING_GROUPS.length : index;
};

/** Groups while preserving first-seen order, which is already "current layer first". */
function groupBy<T>(items: T[], key: (item: T) => string): [string, T[]][] {
  const out: [string, T[]][] = [];
  for (const item of items) {
    const heading = key(item);
    const existing = out.find(([candidate]) => candidate === heading);
    if (existing) existing[1].push(item);
    else out.push([heading, [item]]);
  }
  return out;
}

const representativeProject = (group: IProjectGroup): IProject | undefined =>
  group.projects[0] ?? group.nonSharedProject[0];

/**
 * Whether the caller can open this group's project overview at all. A shared group whose owner
 * granted nothing is bounced straight back to the console by `ProjectOverviewRoute`, so a row
 * pointing there would be a dead end.
 */
const canOpenProject = (group: IProjectGroup) =>
  !group.isShared || !group.accessPolicies || group.accessPolicies.length > 0;

const environmentName = (environment: string) =>
  environmentOptions.find((option) => option.value === environment)?.label || environment;

const environmentLabel = (project: IProject) => environmentName(project.environment);

/** Position in the dev → prod lifecycle; names the options don't know sort after it. */
const environmentOrder = (environment: string) =>
  environmentOptions.find((option) => option.value === environment)?.index ?? 99;

const byEnvironment = (left: IProject, right: IProject) =>
  environmentOrder(left.environment) - environmentOrder(right.environment) ||
  left.environment.localeCompare(right.environment);

const byName = (left: IProject, right: IProject) =>
  left.name.localeCompare(right.name, undefined, { sensitivity: "base" });

/** "Development · Production" — what a project row has inside it, in lifecycle order. */
const environmentSummary = (group: IProjectGroup) =>
  [...group.projects].sort(byEnvironment).map(environmentLabel).join(" · ");

/**
 * The command palette: a ⌘K dialog that runs actions, mirrors the sidebar and switches project
 * or environment, from one list that browses grouped and searches ranked.
 *
 * Presentational by design: the host resolves its own command registry and fetches its own
 * projects, then passes them in, so the palette never imports app data. See this folder's
 * `AGENTS.md` for the model, the naming and arrow rules, and how to wire a host.
 */
export function CommandPalette({
  open,
  onOpenChange,
  layer,
  commands,
  sections = [],
  projectGroups,
  currentGroupEnvironments,
  selectedTenantGroup,
  selectedProject,
  onEnterEnvironment: enterEnvironment,
  actions = [],
  typewriterHints = DEFAULT_TYPEWRITER_HINTS,
}: CommandPaletteProps) {
  const navigate = useNavigate();
  const { search: locationSearch } = useLocation();
  const { all, elsewhere, scope } = commands;
  const frecency = useCommandFrecency();

  const [view, setView] = useState<View>({ kind: "root" });
  const [search, setSearch] = useState("");

  // Every opening starts at the root with an empty box. Without this, reopening the palette
  // would drop the user back into whichever picker they escaped from last time. Adjusted
  // during render rather than in an effect — this is the prop-changed case React documents,
  // and an effect here would render the stale view once before correcting it.
  const [wasOpen, setWasOpen] = useState(open);
  if (open !== wasOpen) {
    setWasOpen(open);
    if (open) {
      setView({ kind: "root" });
      setSearch("");
    }
  }

  const close = () => onOpenChange(false);
  /** Runs a host action: records it, closes the palette, then hands over to the host. */
  const runAction = (action: PaletteAction) => {
    frecency.record(action.id);
    onOpenChange(false);
    action.run({ layer, navigate });
  };

  // Direct chords for the handful of commands that carry one. Bound here rather than in the
  // provider because this component already resolves the commands, and it is mounted for the
  // whole session either way. Every chord carries a modifier, so typing is never intercepted.
  useEffect(() => {
    const shortcutCommands = all.filter((command) => command.def.shortcut);
    if (shortcutCommands.length === 0) return;

    const onKeyDown = (event: KeyboardEvent) => {
      const hit = shortcutCommands.find(
        (command) => command.def.shortcut && matchesShortcut(event, command.def.shortcut),
      );
      if (!hit) return;

      event.preventDefault();
      frecency.record(hit.def.id);

      // The same two in-palette steps a click would open.
      if (hit.def.kind === "pick" || hit.def.kind === "form") {
        setSearch("");
        setView({ kind: hit.def.kind === "pick" ? "pick" : "form", command: hit });
        onOpenChange(true);
        return;
      }

      onOpenChange(false);
      navigate(hit.def.path(hit.scopeId));
    };

    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [all, frecency, navigate, onOpenChange]);

  // Host actions' chords, bound globally like the registry shortcuts above. A ref keeps the
  // listener stable while still running the latest actions and layer.
  const runActionRef = useRef(runAction);
  const actionsRef = useRef(actions);
  useEffect(() => {
    runActionRef.current = runAction;
    actionsRef.current = actions;
  });
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      const hit = actionsRef.current.find(
        (action) => action.shortcut && matchesShortcut(event, action.shortcut),
      );
      if (!hit) return;
      event.preventDefault();
      runActionRef.current(hit);
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, []);

  const back = () => {
    setSearch("");
    setView((current) =>
      current.kind === "confirm" ? { kind: "pick", command: current.command } : { kind: "root" },
    );
  };

  const runCommand = (command: ResolvedCommand) => {
    frecency.record(command.def.id);

    if (command.def.kind === "pick") {
      setSearch("");
      setView({ kind: "pick", command });
      return;
    }

    if (command.def.kind === "form") {
      setSearch("");
      setView({ kind: "form", command });
      return;
    }

    close();
    navigate(command.def.path(command.scopeId));
  };

  const runDynamic = (id: string, action: () => unknown) => {
    frecency.record(id);
    close();
    // Mirrors EnvironmentCard's own handling of the same enterEnvironment call: log rather than
    // surface a toast, since a failed switch leaves the user exactly where they started.
    void Promise.resolve(action()).catch((error) => {
      console.error("Command palette action failed", error);
    });
  };

  /** Everything selectable in the root view, before grouping or ranking. */
  type Row = {
    key: string;
    group: string;
    name: string;
    desc?: string;
    icon?: CommandIcon;
    keywords: string[];
    shortcut?: string;
    destructive?: boolean;
    commandId?: string;
    /**
     * Selecting this row opens another list inside the palette — a target picker, or the
     * environment-name filter — that still needs a further choice. Everything else completes
     * in the one click, whether that click leaves for a page or fills in an inline form, so it
     * carries no arrow: with almost every row otherwise taking you *somewhere*, an arrow on all
     * of them said nothing.
     */
    opensStep?: boolean;
    onSelect: () => void;
  };

  const renderRow = (row: Row) => {
    const Icon = row.icon;
    return (
      <CommandItem key={row.key} value={row.key} onSelect={row.onSelect} className={ROW_CLASS}>
        {Icon ? (
          <Icon
            aria-hidden
            className={cn(
              ROW_ICON_CLASS,
              row.destructive && "text-destructive group-data-[selected=true]:text-destructive",
            )}
          />
        ) : null}
        <span className="flex min-w-0 flex-col gap-0.5">
          <span
            className={cn(
              "truncate text-sm text-high-emphasis",
              row.destructive && "text-destructive",
            )}
          >
            {row.name}
          </span>
          {row.desc ? (
            <span className="truncate text-xs text-muted-foreground">{row.desc}</span>
          ) : null}
        </span>
        {row.shortcut || row.opensStep ? (
          <span className="ml-auto flex shrink-0 items-center gap-2 pl-2">
            {row.shortcut ? <kbd className={KBD_CLASS}>{row.shortcut}</kbd> : null}
            {row.opensStep ? (
              <ChevronRight aria-hidden data-slot="row-arrow" className={ROW_ARROW_CLASS} />
            ) : null}
          </span>
        ) : null}
      </CommandItem>
    );
  };

  // The console has no current project — `selectedTenantGroup` there is just whichever one was
  // visited last — so every project is offered. Elsewhere the one you're in is left out.
  const currentProjectGroup = layer === "console" ? undefined : selectedTenantGroup;
  const projectOverviewCommands = (projectGroups ?? [])
    .filter((group) => group.tenantGroupId !== currentProjectGroup && canOpenProject(group))
    .flatMap((group) => {
      const project = representativeProject(group);
      return project ? [{ group, project }] : [];
    })
    .sort((left, right) => byName(left.project, right.project));

  // Only the dashboard has an environment you are actually *in*, so only there is there one to
  // leave out. On the project layer `selectedProject` still holds whichever environment
  // `ProjectOverviewRoute` seeded from the group's first project — excluding it would silently
  // drop a real option from a list whose whole job is to offer all of them.
  const switchEnvironmentCommands = selectedTenantGroup
    ? (currentGroupEnvironments?.[0]?.projects ?? [])
        .filter((project) => layer !== "dashboard" || project.itemId !== selectedProject?.itemId)
        .sort(byEnvironment)
    : [];
  // Clustered by project, then dev → prod inside each, so one project's environments read as
  // a run rather than being scattered through the list in whatever order the API returned.
  const consoleEnvironmentCommands =
    layer === "console"
      ? (projectGroups ?? [])
          .filter(canOpenProject)
          .flatMap((group) => group.projects)
          .filter((project) => !project.isDisabled)
          .sort((left, right) => byName(left, right) || byEnvironment(left, right))
      : [];
  const environmentValues = new Set(
    (projectGroups ?? [])
      .flatMap((group) => group.projects.map((project) => project.environment))
      .filter(Boolean),
  );
  const environmentChoices = [...environmentValues].sort(
    (left, right) => environmentOrder(left) - environmentOrder(right) || left.localeCompare(right),
  );

  const filterByEnvironment = (environment: string) => {
    const params = new URLSearchParams(locationSearch);
    params.set("environment", environment);
    close();
    navigate(`/app/console?${params.toString()}`);
  };

  const commandRow = (command: ResolvedCommand): Row => ({
    key: `${command.def.group}:${command.def.id}`,
    group: command.def.group,
    name: command.def.name,
    desc: command.def.desc,
    icon: command.def.icon,
    // The group is the entity, so "people remove" finds Remove Access under People.
    keywords: [command.def.desc, command.def.group, ...(command.def.keywords ?? [])].filter(
      (term): term is string => Boolean(term),
    ),
    shortcut: command.def.shortcut ? formatShortcut(command.def.shortcut) : undefined,
    destructive: command.def.destructive,
    commandId: command.def.id,
    // Pick and form commands both swap the palette's body for another screen inside it — a
    // target picker (then a confirm step), or an inline form. A navigate command leaves
    // entirely, with nothing further to show here, so it carries no arrow.
    opensStep: command.def.kind === "pick" || command.def.kind === "form",
    onSelect: () => runCommand(command),
  });

  // A registry page visit that lands on the same page as a sidebar item ("View MFA") is the
  // same row twice. The sidebar's copy wins — it holds the sidebar's position and respects
  // its visibility filters — and takes the command's keywords and frecency id with it.
  const commandsByViewPath = new Map(
    all.flatMap((command) =>
      command.def.kind === "navigate" && command.def.view
        ? [[command.def.path(command.scopeId), command] as const]
        : [],
    ),
  );
  const navEntries = sections.flatMap((section) =>
    section.items.map((item) => ({ section, item, twin: commandsByViewPath.get(item.path) })),
  );
  const mergedCommandIds = new Set(navEntries.flatMap(({ twin }) => (twin ? [twin.def.id] : [])));
  const entityCommands = all.filter(
    (command) => !command.def.crossLayerOnly && !mergedCommandIds.has(command.def.id),
  );
  const commandGroupNames = new Set(entityCommands.map((command) => command.def.group));

  // Each sidebar page reads as "View <page>" and joins the group of the same name when there
  // are commands for it — View People with Invite People and Remove Access. A page nothing
  // else acts on stays under its sidebar heading, so Usage, Tracing and Logs don't each
  // become a one-row group. Environments and its rows read as themselves, with no "View ".
  const navRows: Row[] = navEntries.map(({ section, item, twin }) => {
    const entity = item.paletteName ?? item.name;
    return {
      key: `${section.id}:${item.id}`,
      group: commandGroupNames.has(entity) ? entity : (section.label ?? "Overview"),
      name: entity === "Environments" ? entity : `View ${entity}`,
      desc: item.desc,
      icon: item.icon,
      keywords: [
        item.name,
        item.desc,
        section.label,
        ...(twin ? [twin.def.desc, ...(twin.def.keywords ?? [])] : []),
      ].filter((term): term is string => Boolean(term)),
      commandId: twin?.def.id,
      onSelect: () => {
        if (twin) frecency.record(twin.def.id);
        close();
        navigate(item.path);
      },
    };
  });

  // Entering an environment lands on its dashboard, so these read as page visits like any
  // other. They join the Environments entity group, after its page and its commands.
  const environmentRows: Row[] = [
    ...switchEnvironmentCommands.map((project) => ({
      key: `switch-environment:${project.itemId}`,
      group: "Environments",
      name: environmentLabel(project),
      // Outside the dashboard no environment has been entered yet, so these rows are the way
      // in rather than a way between.
      desc:
        layer === "dashboard"
          ? consoleText("PALETTE_SWITCH_TO_THIS_ENVIRONMENT")
          : consoleText("PALETTE_ENTER_THIS_ENVIRONMENT"),
      icon: Layers,
      keywords: [
        environmentLabel(project),
        "environment",
        "switch",
        consoleText("PALETTE_OPEN"),
        "enter",
        project.name,
      ],
      commandId: `switch-environment:${project.itemId}`,
      onSelect: () =>
        runDynamic(`switch-environment:${project.itemId}`, () => enterEnvironment(project)),
    })),
    ...consoleEnvironmentCommands.map((project) => ({
      key: `open-environment:${project.itemId}`,
      group: "Environments",
      name: environmentLabel(project),
      desc: project.name,
      icon: Layers,
      keywords: [
        environmentLabel(project),
        "environment",
        consoleText("PALETTE_OPEN"),
        "enter",
        project.name,
        project.environment,
      ],
      commandId: `open-environment:${project.itemId}`,
      onSelect: () =>
        runDynamic(`open-environment:${project.itemId}`, () => enterEnvironment(project)),
    })),
  ];

  // Each project reads as its own name — the row opens its overview, which every project row
  // does, so repeating "Overview" on each one only pushed the name's distinguishing part
  // further from the start. The description says what is inside it instead. Its environment
  // names stay out of the keywords: "prod" should find environments, not every project.
  const projectRows: Row[] = projectOverviewCommands.map(({ group, project }) => ({
    key: `switch-project:${project.tenantGroupId}`,
    // On the console you are in no project, so this is the project list itself, with Create
    // Project. Anywhere else you are in one, and picking another is a switch.
    group: layer === "console" ? "Projects" : "Switch Project",
    name: project.name,
    desc:
      [group.isShared ? "Shared" : undefined, environmentSummary(group) || undefined]
        .filter(Boolean)
        .join(" · ") || consoleText("PALETTE_OPEN_PROJECT_OVERVIEW"),
    icon: FolderOpen,
    keywords: [project.name, "project", "overview", "switch", consoleText("PALETTE_OPEN")],
    commandId: `switch-project:${project.tenantGroupId}`,
    onSelect: () =>
      runDynamic(`switch-project:${project.tenantGroupId}`, () =>
        navigate(`/app/project/${project.tenantGroupId}`),
      ),
  }));

  // One flat list of everything selectable, built once so the grouped view and the ranked
  // search view are guaranteed to offer exactly the same rows. Within a group rows keep this
  // order, so each entity's "View …" page leads, then its commands, then any instances of it —
  // Create Project before the projects, New Environment before the environments. Groups then
  // follow first appearance, apart from the handful pinned by `LEADING_GROUPS`.
  const rows: Row[] = [
    ...(layer === "console" && environmentChoices.length > 0
      ? [
          {
            key: "filter-by-environment",
            group: "Filter",
            get name() {
              return consoleText("PALETTE_FILTER_BY_ENVIRONMENT");
            },
            get desc() {
              return consoleText("PALETTE_SHOW_PROJECTS_WITH_AN_ENVIRONMENT_NAME");
            },
            icon: Layers,
            keywords: ["filter", "environment", "project"],
            commandId: "filter-by-environment",
            opensStep: true,
            onSelect: () => {
              setSearch("");
              setView({ kind: "filter-environment" });
            },
          },
        ]
      : []),
    // Host actions, in the order given — each runs a function of the host's.
    ...actions.map((action) => ({
      key: `action:${action.id}`,
      group: action.group,
      name: action.name,
      desc: action.desc,
      icon: action.icon,
      keywords: [action.desc, action.group, ...(action.keywords ?? [])].filter(
        (term): term is string => Boolean(term),
      ),
      shortcut: action.shortcut ? formatShortcut(action.shortcut) : undefined,
      commandId: action.id,
      onSelect: () => runAction(action),
    })),
    ...all.filter((command) => command.def.crossLayerOnly).map(commandRow),
    ...navRows,
    ...entityCommands.map(commandRow),
    ...projectRows,
    ...environmentRows,
  ];

  // Recents are only pulled out while the box is empty. Once someone is searching, a command
  // appearing both under Recent and under its own group would just be the same row twice.
  // Project and environment switches count too — jumping back to the one you just left is
  // the commonest switch there is.
  const recentIds = search
    ? []
    : frecency.rank(
        rows.flatMap((row) => (row.commandId ? [row.commandId] : [])),
        RECENT_LIMIT,
      );
  const recentIdSet = new Set(recentIds);
  const recentRows = recentIds
    .map((id) => rows.find((row) => row.commandId === id))
    .filter((row): row is Row => Boolean(row));

  // Commands from another layer are never in the main list. When a search matches one, the
  // palette offers the trip to the layer that owns it instead — running it from here would
  // either fail on the wrong token or quietly act on a scope the user is not looking at.
  const suggestionRows: Row[] = search
    ? elsewhere
        .map((command) => ({ command, home: layerHomePath(command.def.layer, scope) }))
        .filter(
          (entry): entry is { command: ResolvedCommand; home: { path: string; label: string } } =>
            Boolean(entry.home),
        )
        .map(({ command, home }) => ({
          key: `elsewhere:${command.def.id}`,
          group: "Elsewhere",
          name: command.def.name,
          desc: `Go to ${home.label} to run this`,
          icon: ArrowUpRight,
          keywords: [command.def.desc, command.def.group, ...(command.def.keywords ?? [])].filter(
            (term): term is string => Boolean(term),
          ),
          onSelect: () => {
            close();
            navigate(home.path);
          },
        }))
    : [];

  // While searching, group boundaries are what kept the best match off the top row, so the
  // list collapses to a single relevance-ordered one. Ties keep their registry order, which
  // is already "current layer first".
  const rankedRows = search
    ? rows
        .map((row, index) => ({ row, index, score: scoreCommand(row.name, row.keywords, search) }))
        .filter((entry) => entry.score > 0)
        .sort((a, b) => b.score - a.score || a.index - b.index)
        .map((entry) => entry.row)
    : [];

  const rankedSuggestions = search
    ? suggestionRows
        .map((row, index) => ({ row, index, score: scoreCommand(row.name, row.keywords, search) }))
        .filter((entry) => entry.score > 0)
        .sort((a, b) => b.score - a.score || a.index - b.index)
        .map((entry) => entry.row)
    : [];

  const groupedRows = groupBy(
    rows.filter((row) => !recentIdSet.has(row.commandId ?? "")),
    (row) => row.group,
  ).sort(([left], [right]) => leadingRank(left) - leadingRank(right));
  const primaryGroup =
    layer === "console" ? groupedRows.find(([heading]) => heading === "Projects") : undefined;

  // Reads outward-in — the project, then the environment inside it — rather than leading with
  // the layer's own name, which told you the least of the three.
  const contextCrumbs =
    scope.layer === "console"
      ? [LAYER_LABELS.console]
      : [scope.projectName, scope.environmentName].filter((crumb): crumb is string =>
          Boolean(crumb),
        );

  const isConfirm = view.kind === "confirm";
  const isForm = view.kind === "form";
  // Both steps own their whole body, including their own action row.
  const hidesList = isConfirm || isForm;
  const searchPlaceholder =
    view.kind === "filter-environment"
      ? consoleText("PALETTE_FILTER_BY_ENVIRONMENT_NAME")
      : view.kind === "pick" && view.command.def.kind === "pick"
        ? view.command.def.pickTitle
        : layer === "console"
          ? consoleText("PALETTE_SEARCH_PROJECTS_ENVIRONMENTS_AND_COMMANDS")
          : consoleText("PALETTE_SEARCH_FOR_A_COMMAND");

  // The root search types its hint out, then cycles through example queries — each one a real
  // command in the current layer, so following the suggestion always finds something. Pickers
  // and the environment filter keep their static instruction.
  const typewriterPhrases = useMemo(
    () => [
      layer === "console"
        ? consoleText("PALETTE_SEARCH_PROJECTS_ENVIRONMENTS_AND_COMMANDS")
        : consoleText("PALETTE_SEARCH_FOR_A_COMMAND"),
      ...typewriterHints[layer].map((hint) => `Try “${hint}”`),
    ],
    [layer, typewriterHints],
  );
  const reducedMotion = useReducedMotion();
  const showTypewriter = view.kind === "root" && !search && !reducedMotion;

  // The scope reads as plain path text, never bordered pills — it is context, not a control.
  // The line's only controls, Back and esc, get a hover fill rather than an outline. A few
  // A primary checker pattern fades above the search input (`PaletteBackdrop`).
  const header = (
    <div className="relative border-b border-primary/15">
      <PaletteBackdrop />
      <div className="relative flex min-w-0 items-center gap-1.5 px-5 pb-2 pt-4 text-xs text-muted-foreground">
        {view.kind !== "root" && (
          <button
            type="button"
            onClick={back}
            aria-label={consoleText("PALETTE_BACK")}
            className="-ml-1.5 inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-[6px] transition-colors duration-150 hover:bg-muted hover:text-high-emphasis focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
          >
            <ChevronLeft className="h-4 w-4" aria-hidden />
          </button>
        )}
        <span
          aria-label={consoleText("PALETTE_CURRENT_SCOPE")}
          className="flex min-w-0 items-center gap-1.5"
        >
          <span
            aria-hidden
            className="command-palette-breathe mr-0.5 h-1.5 w-1.5 shrink-0 rounded-full bg-primary"
          />
          {contextCrumbs.map((crumb, index) => (
            <span key={crumb} className="flex min-w-0 items-center gap-1.5">
              {index > 0 && <span className="text-muted-foreground/50">/</span>}
              <span
                className={cn(
                  "truncate",
                  view.kind === "root" &&
                    index === contextCrumbs.length - 1 &&
                    "font-medium text-primary",
                )}
              >
                {scope.layer === "console" ? paletteText(crumb) : crumb}
              </span>
            </span>
          ))}
        </span>
        {view.kind !== "root" && (
          <>
            <span className="text-muted-foreground/50">/</span>
            <span className="truncate font-medium text-primary">
              {view.kind === "filter-environment"
                ? consoleText("PALETTE_FILTER_BY_ENVIRONMENT")
                : view.command.def.name}
            </span>
          </>
        )}
        <DialogClose asChild>
          <button
            type="button"
            aria-label={consoleText("PALETTE_CLOSE_COMMAND_MENU")}
            className="-mr-1 ml-auto inline-flex h-6 shrink-0 items-center justify-center rounded-[6px] px-1 transition-colors duration-150 hover:bg-muted focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
          >
            <kbd className={KBD_CLASS}>{consoleText("PALETTE_ESC")}</kbd>
          </button>
        </DialogClose>
      </div>

      {/* A terminal prompt rather than a search icon — the one cue taken from the website
          hero's install box. */}
      {!hidesList ? (
        <div className="relative flex items-center gap-3 px-5 pb-3 pt-1 [&_[cmdk-input-wrapper]>svg]:hidden [&_[cmdk-input-wrapper]]:min-w-0 [&_[cmdk-input-wrapper]]:flex-1 [&_[cmdk-input-wrapper]]:border-0 [&_[cmdk-input-wrapper]]:px-0">
          <span aria-hidden className="select-none font-mono text-sm text-primary">
            {">"}
          </span>
          <div className="relative flex min-w-0 flex-1">
            <CommandInput
              // The esc button above comes first in the DOM, and the dialog focuses its first
              // tabbable on open; focusing the input here first means the user can type at once.
              autoFocus
              value={search}
              onValueChange={setSearch}
              placeholder={searchPlaceholder}
              className={cn(
                "h-10 border-0 px-0 py-0 text-[15px] text-high-emphasis placeholder:text-muted-foreground/70 focus:ring-0",
                // The real placeholder stays for assistive tech; the overlay draws it instead.
                showTypewriter && "placeholder:text-transparent",
              )}
            />
            {showTypewriter && <TypewriterPlaceholder phrases={typewriterPhrases} />}
          </div>
        </div>
      ) : (
        <div className="pb-2" />
      )}
    </div>
  );

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent
        hideCloseButton
        // Neutral hairlines draw in across the lightly dimmed page as it opens (`PaletteStyles`);
        // dimmed less than a dialog so the page's colour comes through the glass.
        overlayClassName="command-palette-overlay bg-[#1d2939]/20 dark:bg-black/35"
        // Overrides the base dialog's centred placement: 620px wide, 12vh down. Frosted glass
        // (`.command-palette-glass`, `PaletteStyles`) instead of the dialog's solid popover.
        className="command-palette-glass top-[12vh] max-w-[620px] translate-y-0 gap-0 overflow-hidden rounded-md border-0 p-0 sm:rounded-md"
        // Esc pops one level rather than closing outright, so escaping a picker does not throw
        // away the trip through the palette that got you there.
        onEscapeKeyDown={(event) => {
          if (view.kind === "root") return;
          event.preventDefault();
          back();
        }}
      >
        <PaletteStyles />
        <DialogTitle className="sr-only">
          {view.kind === "root"
            ? consoleText("PALETTE_RUN_A_COMMAND")
            : view.kind === "filter-environment"
              ? consoleText("PALETTE_FILTER_BY_ENVIRONMENT")
              : view.command.def.name}
        </DialogTitle>

        <Command
          // Root-view filtering and ordering are done above, in `rankedRows` — cmdk reorders
          // within a group but leaves the groups themselves put, which is what kept the best
          // match off the first row. Pickers keep cmdk's filtering: they are one flat list,
          // so group ordering never comes into it.
          shouldFilter={view.kind === "pick" || view.kind === "filter-environment"}
          className="rounded-none bg-transparent [&_[cmdk-group-heading]]:px-3 [&_[cmdk-group-heading]]:pb-1.5 [&_[cmdk-group-heading]]:pt-3 [&_[cmdk-group-heading]]:text-[11px] [&_[cmdk-group-heading]]:font-semibold [&_[cmdk-group-heading]]:uppercase [&_[cmdk-group-heading]]:tracking-wider [&_[cmdk-group-heading]]:text-muted-foreground [&_[cmdk-group]]:p-0"
          // cmdk owns arrow keys, Home/End and Enter; do not re-implement them.
        >
          {header}

          {isConfirm ? (
            <ConfirmHost view={view} onDone={close} onCancel={back} />
          ) : isForm ? (
            <FormHost view={view} onDone={close} onCancel={back} />
          ) : (
            <>
              {/* `relative` so the gliding highlight positions against the list's own scroll. */}
              <CommandList className="relative max-h-[400px] scroll-py-2 px-2 pb-2">
                <SelectionHighlight />
                <CommandEmpty className="py-10 text-center text-sm text-muted-foreground">
                  {consoleText("PALETTE_NOTHING_MATCHES_THAT")}
                </CommandEmpty>

                {view.kind === "filter-environment" ? (
                  <CommandGroup heading={consoleText("PALETTE_ENVIRONMENT_NAMES")}>
                    {environmentChoices.map((environment) => {
                      const label = environmentName(environment);
                      return (
                        <CommandItem
                          key={environment}
                          value={`${label} ${environment}`}
                          onSelect={() => filterByEnvironment(environment)}
                          className={ROW_CLASS}
                        >
                          <Layers aria-hidden className={ROW_ICON_CLASS} />
                          <span className="text-sm text-high-emphasis">{label}</span>
                        </CommandItem>
                      );
                    })}
                  </CommandGroup>
                ) : view.kind === "pick" ? (
                  <PickerHost
                    view={view}
                    onPick={(target) => setView({ kind: "confirm", command: view.command, target })}
                  />
                ) : (
                  <>
                    {search ? (
                      <>
                        {rankedRows.length > 0 && (
                          <CommandGroup heading={consoleText("PALETTE_RESULTS")}>
                            {rankedRows.map(renderRow)}
                          </CommandGroup>
                        )}
                        {rankedSuggestions.length > 0 && (
                          <CommandGroup heading={consoleText("PALETTE_ELSEWHERE")}>
                            {rankedSuggestions.map(renderRow)}
                          </CommandGroup>
                        )}
                      </>
                    ) : (
                      <>
                        {primaryGroup && (
                          <CommandGroup heading={paletteText(primaryGroup[0])}>
                            {primaryGroup[1].map(renderRow)}
                          </CommandGroup>
                        )}
                        {recentRows.length > 0 && (
                          <CommandGroup heading={consoleText("PALETTE_RECENT")}>
                            {recentRows.map(renderRow)}
                          </CommandGroup>
                        )}
                        {groupedRows
                          .filter(([heading]) => heading !== primaryGroup?.[0])
                          .map(([heading, groupRows]) => (
                            <CommandGroup key={heading} heading={paletteText(heading)}>
                              {groupRows.map(renderRow)}
                            </CommandGroup>
                          ))}
                      </>
                    )}
                  </>
                )}
              </CommandList>

              <div className="flex items-center justify-end gap-4 border-t border-border px-5 py-2.5 text-xs text-muted-foreground">
                <span className="flex items-center gap-1.5">
                  <kbd className={KBD_CLASS}>&#8593;</kbd>
                  <kbd className={KBD_CLASS}>&#8595;</kbd>
                  {consoleText("PALETTE_TO_NAVIGATE")}
                </span>
                <span className="flex items-center gap-1.5">
                  <kbd className={KBD_CLASS}>&#8629;</kbd>
                  {consoleText("PALETTE_TO")}{" "}
                  {view.kind === "pick" || view.kind === "filter-environment"
                    ? consoleText("PALETTE_CHOOSE")
                    : consoleText("PALETTE_OPEN")}
                </span>
                <span className="flex items-center gap-1.5">
                  <kbd className={KBD_CLASS}>{consoleText("PALETTE_ESC")}</kbd>
                  {consoleText("PALETTE_TO")}{" "}
                  {view.kind === "pick" || view.kind === "filter-environment"
                    ? consoleText("PALETTE_GO_BACK")
                    : consoleText("PALETTE_CLOSE_FOOTER")}
                </span>
              </div>
            </>
          )}
        </Command>
      </DialogContent>
    </Dialog>
  );
}

/**
 * Renders a flow's picker component inside its own group.
 *
 * Split out for the same reason as {@link ConfirmHost}, and because narrowing the command to
 * the pick variant is what gives the picker its types back.
 */
function PickerHost({
  view,
  onPick,
}: {
  view: Extract<View, { kind: "pick" }>;
  onPick: (target: PickerTarget) => void;
}) {
  const { command } = view;
  if (command.def.kind !== "pick") return null;

  return (
    <CommandGroup heading={command.def.pickTitle}>
      <command.def.Picker
        scopeId={command.scopeId}
        onPick={onPick}
        renderEmpty={(message) => <PickerEmpty message={message} />}
        renderLoading={() => <PickerLoading />}
      />
    </CommandGroup>
  );
}

/**
 * Renders a command's inline form.
 *
 * Split out for the same reason as {@link ConfirmHost}: the form's own hooks — a mutation, a
 * couple of lookups — mount and unmount with the step rather than living for the palette's
 * whole session, and narrowing the command to the form variant is what gives it its types.
 */
function FormHost({
  view,
  onDone,
  onCancel,
}: {
  view: Extract<View, { kind: "form" }>;
  onDone: () => void;
  onCancel: () => void;
}) {
  const { command } = view;
  if (command.def.kind !== "form") return null;

  return (
    <Suspense fallback={<PickerLoading />}>
      <div data-slot="command-form" className="px-5 pb-5 pt-4">
        <command.def.Form scopeId={command.scopeId} onDone={onDone} onCancel={onCancel} />
      </div>
    </Suspense>
  );
}

/**
 * Renders a flow's confirm component.
 *
 * Split out so the confirm's own hooks — a mutation, usually — mount and unmount with the
 * step rather than living for the palette's whole session.
 */
function ConfirmHost({
  view,
  onDone,
  onCancel,
}: {
  view: Extract<View, { kind: "confirm" }>;
  onDone: () => void;
  onCancel: () => void;
}) {
  const { command, target } = view;
  if (command.def.kind !== "pick") return null;

  return (
    <command.def.Confirm
      scopeId={command.scopeId}
      target={target}
      onDone={onDone}
      onCancel={onCancel}
    />
  );
}
