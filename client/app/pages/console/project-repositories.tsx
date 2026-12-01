import { consoleText } from "@/pages/console/console-text";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { ExternalLink } from "lucide-react";

type ProjectRepositoriesProps = {
  repositoryLinks?: string[];
};

type RepositoryDetails = {
  href: string;
  label: string;
};

const getRepositoryDetails = (link: string): RepositoryDetails | null => {
  try {
    const url = new URL(link);
    if (url.protocol !== "https:" && url.protocol !== "http:") return null;

    return {
      href: url.toString(),
      label: url.pathname.replace(/^\//, "").replace(/\/$/, "") || url.hostname,
    };
  } catch {
    return null;
  }
};

const RepositoryLink = ({ repository }: { repository: RepositoryDetails }) => (
  <a
    href={repository.href}
    target="_blank"
    rel="noopener noreferrer"
    className="flex min-w-0 items-center gap-1 rounded-sm text-[11px] leading-4 text-primary hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
    title={repository.href}
  >
    <span className="truncate">{repository.label}</span>
    <ExternalLink className="h-3 w-3 shrink-0" aria-hidden="true" />
  </a>
);

export const ProjectRepositories = ({ repositoryLinks }: ProjectRepositoriesProps) => {
  const sourceLinks = repositoryLinks ?? [];
  const seen = new Set<string>();
  const repositories = sourceLinks.reduce<RepositoryDetails[]>((items, link) => {
    const repository = getRepositoryDetails(link);
    const key = repository?.href.toLocaleLowerCase();
    if (!repository || !key || seen.has(key)) return items;

    seen.add(key);
    items.push(repository);
    return items;
  }, []);

  if (repositories.length === 0) {
    return (
      <span className="text-xs italic font-normal leading-relaxed text-muted-foreground">
        {consoleText("NOT_CONNECTED")}
      </span>
    );
  }

  const [primaryRepository, ...additionalRepositories] = repositories;

  return (
    <div className="flex min-w-0 items-center gap-1.5">
      <div className="min-w-0">
        <RepositoryLink repository={primaryRepository} />
      </div>
      {additionalRepositories.length > 0 && (
        <Popover>
          <PopoverTrigger asChild>
            <button
              type="button"
              className="shrink-0 rounded-full border border-border bg-surface-warm px-1.5 py-0.5 text-[10px] font-medium text-muted-foreground transition-colors hover:bg-muted hover:text-foreground"
              aria-label={consoleText("SHOW_MORE_REPOSITORIES", {
                count: additionalRepositories.length,
              })}
            >
              +{additionalRepositories.length}
            </button>
          </PopoverTrigger>
          <PopoverContent
            className="w-72 rounded-sm border-border bg-card p-1.5 text-[11px] shadow-raised"
            align="start"
          >
            <p className="px-2 pb-1.5 pt-1 text-[10px] font-semibold uppercase tracking-wider text-muted-foreground">
              {consoleText("ALL_REPOSITORIES")}
            </p>
            <div className="space-y-0.5">
              {repositories.map((repository) => (
                <div
                  key={repository.href}
                  className="rounded-sm px-2 py-1.5 transition-colors hover:bg-surface-warm"
                >
                  <RepositoryLink repository={repository} />
                </div>
              ))}
            </div>
          </PopoverContent>
        </Popover>
      )}
    </div>
  );
};
