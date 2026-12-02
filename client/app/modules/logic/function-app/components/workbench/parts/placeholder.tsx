import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

/** Stand-in content for a view, panel tab or editor that a feature has not filled in yet. */
export const Placeholder = ({ textKey }: Readonly<{ textKey: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return <p className="wb-placeholder">{t(textKey)}</p>;
};

/** Builds a placeholder component for a registry entry. */
export const placeholder = (textKey: string) => {
  const Component = () => <Placeholder textKey={textKey} />;
  Component.displayName = `Placeholder(${textKey})`;
  return Component;
};
