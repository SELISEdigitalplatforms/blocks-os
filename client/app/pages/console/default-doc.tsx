import { consoleText } from "@/pages/console/console-text";
import type { ReactNode } from "react";
import {
  ArrowUpRight,
  BookOpenText,
  Sparkles,
  SquareTerminal,
  type LucideIcon,
} from "lucide-react";
import { cn } from "@/lib/utils";
import docsImage from "@/pages/console/assets/resource-docs.svg";
import cliImage from "@/pages/console/assets/resource-cli.svg";
import skillsImage from "@/pages/console/assets/resource-skills.svg";

type Resource = {
  eyebrow: string;
  label: string;
  image: string;
  description: string;
  url: string;
  icon: LucideIcon;
  actionLabel: string;
};

const resources: Resource[] = [
  {
    get eyebrow() {
      return consoleText("LEARN");
    },
    get label() {
      return consoleText("READ_DOCS");
    },
    get description() {
      return consoleText(
        "ESTABLISHED_STANDARDS_AND_GUIDES_THAT_HELP_TEAMS_MINIMIZE_PROJECT_RISK_AND_SHIP",
      );
    },
    image: docsImage,
    url: "https://docs.seliseblocks.com",
    icon: BookOpenText,
    get actionLabel() {
      return consoleText("START_READING");
    },
  },
  {
    get eyebrow() {
      return consoleText("BUILD");
    },
    get label() {
      return consoleText("INSTALL_CLI");
    },
    get description() {
      return consoleText("PUBLIC_NPM_PACKAGES_FOR_BUILDING_WITH_BLOCKS_A_CLI_FOR_PROJECT_SETUP");
    },
    image: cliImage,
    url: "https://github.com/SELISEdigitalplatforms/blocks-cli",
    icon: SquareTerminal,
    get actionLabel() {
      return consoleText("SEE_INSTALLATION_STEPS");
    },
  },
  {
    get eyebrow() {
      return consoleText("AUTOMATE");
    },
    get label() {
      return consoleText("BOOTSTRAP");
    },
    get description() {
      return consoleText("DESCRIBE_WHAT_YOU_WANT_IN_PLAIN_LANGUAGE_AND_AN_AGENT_MAPS_IT");
    },
    image: skillsImage,
    url: "https://github.com/SELISEdigitalplatforms/blocks-skills",
    icon: Sparkles,
    get actionLabel() {
      return consoleText("SET_UP_YOUR_AGENT");
    },
  },
];

const BentoGrid = ({ children, className }: { children: ReactNode; className?: string }) => (
  <div className={cn("grid w-full grid-cols-1 gap-4 lg:grid-cols-3", className)}>{children}</div>
);

const BentoCard = ({
  eyebrow,
  label,
  image,
  description,
  url,
  icon: Icon,
  actionLabel,
}: Resource) => (
  <a
    href={url}
    target="_blank"
    rel="noopener noreferrer"
    aria-label={`${label}: ${description}`}
    className={cn(
      "group relative flex min-w-0 flex-col overflow-hidden rounded-sm bg-card p-2 outline-none transform-gpu",
      "frost-hover-fill shadow-surface-ring transition-[box-shadow,transform,background-color] duration-300 hover:-translate-y-0.5 hover:shadow-raised",
      "focus-visible:ring-2 focus-visible:ring-primary focus-visible:ring-offset-2",
    )}
  >
    <div className="pointer-events-none relative flex h-36 shrink-0 items-center justify-center overflow-hidden rounded-sm bg-surface-warm">
      <div className="absolute inset-0 bg-[radial-gradient(hsl(var(--border-default))_1px,transparent_1px)] opacity-55 [background-size:18px_18px]" />
      <img
        src={image}
        alt=""
        className="relative h-28 w-40 select-none object-contain transition-transform duration-500 ease-out group-hover:scale-[1.04] group-focus-visible:scale-[1.04]"
      />
    </div>

    <div className="relative z-10 flex min-h-0 flex-1 flex-col px-3 pb-3 pt-4">
      <div className="flex h-11 shrink-0 items-center gap-3">
        <div className="flex h-10 w-10 items-center justify-center rounded-sm bg-primary/[0.08] text-primary">
          <Icon className="h-4 w-4" aria-hidden="true" />
        </div>
        <div className="flex min-w-0 flex-1 flex-col justify-center text-left">
          <span className="block text-[10px] font-bold uppercase leading-4 tracking-[0.16em] text-primary">
            {eyebrow}
          </span>
          <h3 className="truncate text-lg font-semibold leading-6 tracking-tight text-[hsl(var(--high-emphasis))]">
            {label}
          </h3>
        </div>
      </div>

      <p className="mt-3 line-clamp-3 h-[3.75rem] shrink-0 text-sm leading-5 text-muted-foreground">
        {description}
      </p>

      <div className="mt-auto pt-3">
        <span className="flex h-10 w-full items-center justify-between rounded-sm bg-surface-warm px-3.5 text-[13px] font-semibold text-primary transition-[background-color,color,box-shadow] duration-300 group-hover:bg-primary group-hover:text-primary-foreground group-hover:shadow-sm group-focus-visible:bg-primary group-focus-visible:text-primary-foreground">
          <span>{actionLabel}</span>
          <ArrowUpRight className="h-4 w-4 transition-transform duration-300 group-hover:-translate-y-0.5 group-hover:translate-x-0.5 group-focus-visible:-translate-y-0.5 group-focus-visible:translate-x-0.5" />
        </span>
      </div>
    </div>
  </a>
);

export const DefaultDoc = () => (
  <BentoGrid>
    {resources.map((resource) => (
      <BentoCard key={resource.url} {...resource} />
    ))}
  </BentoGrid>
);
