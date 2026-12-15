import { WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { guideKeyPart, guideText, withText } from "@/modules/logic/function-app/utils/guide-text";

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

type StepWords = Pick<IGuideStep, "title" | "text" | "button">;

const STEP_DEFS: readonly Omit<IGuideStep, keyof StepWords>[] = [
  {
    id: "write",
    action: "newFunction",
  },
  {
    id: "starts",
    action: "openSettings",
  },
  {
    id: "config",
    action: "openSettings",
  },
  {
    id: "try",
    action: "playground",
  },
  {
    id: "deploy",
    action: "deploy",
  },
];

/** The steps; their texts follow the shown language (`GUIDE_STEP.<ID>_TITLE|TEXT|BUTTON`). */
export const GUIDE_STEPS: readonly IGuideStep[] = STEP_DEFS.map((step) =>
  withText<Omit<IGuideStep, keyof StepWords>, StepWords>(step, {
    title: () => guideText(`GUIDE_STEP.${guideKeyPart(step.id)}_TITLE`),
    text: () => guideText(`GUIDE_STEP.${guideKeyPart(step.id)}_TEXT`),
    button: () => guideText(`GUIDE_STEP.${guideKeyPart(step.id)}_BUTTON`),
  }),
);

/** Commands the steps run (the others need the router or the open tab, so the component handles them). */
export const STEP_COMMAND: Readonly<Partial<Record<StepAction, string>>> = {
  newFunction: WORKBENCH_COMMANDS.NEW_FUNCTION,
  deploy: WORKBENCH_COMMANDS.DEPLOY,
};
