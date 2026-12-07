import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import {
  MAX_RESOURCE_CHARS,
  resourceProblem,
} from "@/modules/logic/function-app/components/settings-editor/model/function-access";

interface IResourceFieldProps {
  value: string;
  onCommit: (resource: string) => void;
}

const PROBLEM_KEYS = {
  blank: "WHO_CAN_CALL.RESOURCE_BLANK",
  long: "WHO_CAN_CALL.RESOURCE_LONG",
  upper: "WHO_CAN_CALL.RESOURCE_LOWERCASE",
} as const;

/**
 * The IAM resource of the function. Written to the settings only when the field is left or Enter is pressed (not on each
 * key): every saved name becomes an IAM permission.
 */
export const ResourceField = ({ value, onCommit }: Readonly<IResourceFieldProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  // The parent gives a new key when the saved value changes, so the field starts again from it.
  const [text, setText] = useState(value);
  const problem = resourceProblem(text);

  const commit = () => {
    if (problem === null && text !== value) onCommit(text);
  };

  return (
    <div className="se-field">
      <label htmlFor="se-resource" className="se-label">
        {t("WHO_CAN_CALL.RESOURCE")}
      </label>
      <span className="se-hint">{t("WHO_CAN_CALL.RESOURCE_HINT")}</span>
      <input
        id="se-resource"
        className="se-input se-mono"
        value={text}
        maxLength={MAX_RESOURCE_CHARS + 1}
        aria-invalid={problem !== null}
        onChange={(event) => setText(event.target.value)}
        onBlur={commit}
        onKeyDown={(event) => {
          if (event.key === "Enter") commit();
        }}
      />
      {problem === null ? (
        <span className="se-hint">{t("WHO_CAN_CALL.RESOURCE_RENAME")}</span>
      ) : (
        <span className="se-hint se-err">{t(PROBLEM_KEYS[problem])}</span>
      )}
    </div>
  );
};
