import { consoleText } from "@/pages/console/console-text";
import { useEffect, useState } from "react";
import { useSearchParams } from "react-router";
import { Moon, Sun, Sunrise } from "lucide-react";
import { useUserStore, useAuthStore } from "@seliseblocks/genesis-os/store";
import { createStorage } from "@seliseblocks/genesis-os/utils";
import { useT } from "@seliseblocks/genesis-os";
import { ConsolePage } from "./index";
import { ConsoleCommands } from "./console-commands";
import "./console.css";

const cityStorage = createStorage("local", { prefix: "console" });

function GreetingLine() {
  const userDetails = useUserStore((state) => state.userDetails);
  const user = useAuthStore((state) => state.user);
  const name = (userDetails?.firstName || user?.name?.trim().split(/\s+/)[0] || "").trim();
  const hour = new Date().getHours();
  const Icon = hour < 12 ? Sunrise : hour < 18 ? Sun : Moon;
  const greeting =
    hour < 12
      ? consoleText("GOOD_MORNING")
      : hour < 18
        ? consoleText("GOOD_AFTERNOON")
        : consoleText("GOOD_EVENING");
  return (
    <span className="inline-flex items-center gap-2 text-[15px] leading-6">
      <Icon className="h-4 w-4 shrink-0 text-primary" strokeWidth={1.8} aria-hidden="true" />
      <span className="text-muted-foreground">
        {greeting}
        {name ? "," : ""}
      </span>
      {name && <span className="font-semibold text-high-emphasis">{name}</span>}
    </span>
  );
}

export function ConsoleRoute() {
  useT("os.console");
  const [commandsOpen, setCommandsOpen] = useState(false);
  const [showCity, setShowCity] = useState(
    () => cityStorage.get<boolean>("workspaceCity") === true,
  );
  const [searchParams, setSearchParams] = useSearchParams();
  const environmentFilter = searchParams.get("environment") ?? undefined;
  const setEnvironmentFilter = (environment?: string) => {
    const next = new URLSearchParams(searchParams);
    if (environment) next.set("environment", environment);
    else next.delete("environment");
    setSearchParams(next);
  };

  useEffect(() => cityStorage.set("workspaceCity", showCity), [showCity]);
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (!event.metaKey && !event.ctrlKey) return;
      if (event.key.toLowerCase() === "k") {
        event.preventDefault();
        setCommandsOpen((open) => !open);
      }
      if (event.shiftKey && event.key.toLowerCase() === "l") {
        event.preventDefault();
        setShowCity((visible) => !visible);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, []);

  return (
    <>
      <ConsolePage
        canCreateProject
        greeting={<GreetingLine />}
        environmentFilter={environmentFilter}
        onClearEnvironmentFilter={() => setEnvironmentFilter()}
        onEnvironmentFilterChange={setEnvironmentFilter}
        showCity={showCity}
        onHideCity={() => setShowCity(false)}
        onOpenCommands={() => setCommandsOpen(true)}
      />
      <ConsoleCommands
        open={commandsOpen}
        onOpenChange={setCommandsOpen}
        showCity={showCity}
        onToggleCity={() => setShowCity((visible) => !visible)}
        onEnvironmentFilterChange={setEnvironmentFilter}
      />
    </>
  );
}
