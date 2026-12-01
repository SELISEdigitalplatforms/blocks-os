import { consoleText } from "@/pages/console/console-text";
import { Link } from "react-router";
import { motion, useReducedMotion } from "framer-motion";
import { Layers, BookOpenText } from "lucide-react";
import { useCreateProjectRedirect } from "./use-create-project-redirect";
import { Button } from "@/components/ui-kits/button/button";

export default function ConsoleCreateProject() {
  const { handleClick, isDisabled, isFetching } = useCreateProjectRedirect();
  const reducedMotion = useReducedMotion();

  return (
    <motion.div
      initial={reducedMotion ? false : { opacity: 0, y: 14 }}
      animate={{ opacity: 1, y: 0 }}
      transition={{ duration: 0.5, ease: [0.22, 1, 0.36, 1] }}
      data-console-welcome
      className="relative overflow-hidden rounded-sm bg-primary shadow-lg"
    >
      <div className="pointer-events-none absolute -right-16 -top-16 h-64 w-64 rounded-full bg-white/5" />
      <div className="pointer-events-none absolute -bottom-10 -right-4 h-40 w-40 rounded-full bg-white/5" />
      <div className="pointer-events-none absolute -left-10 bottom-0 h-32 w-32 rounded-full bg-white/[0.03]" />
      <div className="pointer-events-none absolute inset-0 bg-[radial-gradient(hsl(210_100%_100%/0.07)_1px,transparent_1px)] [background-size:22px_22px]" />
      <div className="relative flex min-h-[400px] flex-col items-center justify-center px-6 py-10 text-center sm:min-h-[460px] sm:px-10 sm:py-16">
        <div className="mb-6 flex items-center gap-3">
          <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-sm border border-white/15 bg-white/10">
            <Layers className="h-5 w-5 text-primary-foreground" aria-hidden="true" />
          </div>
          <p className="text-xs font-semibold uppercase tracking-[0.15em] text-primary-foreground/80">
            {consoleText("BLOCKS_CONSOLE")}
          </p>
        </div>
        <h1 className="max-w-2xl text-3xl font-semibold leading-tight tracking-tight text-primary-foreground sm:text-4xl">
          {consoleText("WELCOME_TO_SELISE_BLOCKS")}
        </h1>
        <p className="mt-3 max-w-2xl text-base leading-relaxed text-primary-foreground/80">
          {consoleText("BUILD_DEPLOY_AND_MANAGE_YOUR_APPLICATIONS_IN_ONE_PLACE")}
        </p>
        <p className="mt-2 text-sm leading-relaxed text-primary-foreground/70">
          {consoleText("CREATE_YOUR_FIRST_PROJECT_TO_GET_STARTED")}
        </p>
        <div className="mt-7 flex w-full flex-col gap-3 sm:w-auto sm:flex-row sm:items-center">
          <Button
            onClick={handleClick}
            disabled={isDisabled}
            className="inline-flex items-center rounded-sm bg-white px-5 py-2.5 text-sm font-semibold text-primary shadow-sm transition-colors hover:bg-white/90"
          >
            {isFetching ? "Redirecting..." : consoleText("CREATE_A_PROJECT")}
          </Button>
          <Link
            to="https://docs.seliseblocks.com/"
            target="_blank"
            rel="noopener noreferrer"
            className="inline-flex items-center justify-center gap-2 rounded-sm bg-white/15 px-4 py-2.5 text-sm font-semibold text-white backdrop-blur-sm transition-colors hover:bg-white/25"
          >
            <BookOpenText className="h-4 w-4" aria-hidden="true" />
            {consoleText("VIEW_DOCUMENTATION")}
          </Link>
        </div>
      </div>
    </motion.div>
  );
}
