import { WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";

/** The five "Get started" steps. The guide shows them with a check each (kept per person) and one button each. */
export type StepAction = "newFunction" | "openSettings" | "playground" | "deploy";

export interface IGuideStep {
  id: string;
  title: string;
  /** One plain sentence under the title in the Get started page. */
  text: string;
  action: StepAction;
  /** Button text. */
  button: string;
}

export const GUIDE_STEPS: readonly IGuideStep[] = [
  {
    id: "write",
    title: "Write a function",
    text: "A function is one TypeScript file in the functions folder. It gets the request and answers with data.",
    action: "newFunction",
    button: "New function",
  },
  {
    id: "starts",
    title: "Set how it starts",
    text: "Choose what starts it: a web address, a schedule, a Blocks action or a live connection, and who may call it.",
    action: "openSettings",
    button: "Open settings",
  },
  {
    id: "config",
    title: "Use config & secrets",
    text: "Keep keys and settings out of the code. Read them with ctx.config and ctx.secrets.get.",
    action: "openSettings",
    button: "Open settings",
  },
  {
    id: "try",
    title: "Try it in Playground",
    text: "Call your function with a sample request and see the answer and its log lines.",
    action: "playground",
    button: "Open Playground",
  },
  {
    id: "deploy",
    title: "Save version and deploy",
    text: "Save your changes as a version, then deploy it to make it live. Your last live version keeps running until the new one is ready.",
    action: "deploy",
    button: "Deploy",
  },
];

/** Commands the steps run (the others need the router or the open tab, so the component handles them). */
export const STEP_COMMAND: Readonly<Partial<Record<StepAction, string>>> = {
  newFunction: WORKBENCH_COMMANDS.NEW_FUNCTION,
  deploy: WORKBENCH_COMMANDS.DEPLOY,
};
